using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace AsciiWall.Audio;

/// <summary>Estado do áudio num quadro. Valores normalizados em 0..1.</summary>
internal sealed class AudioFrame
{
    public const int BandCount = 48;

    /// <summary>Espectro em bandas logarítmicas (30 Hz a 16 kHz), com ganho automático.</summary>
    public readonly float[] Bands = new float[BandCount];
    public float Bass, Mid, Treble, Level;

    /// <summary>1 no instante de uma batida, decaindo até 0.</summary>
    public float Beat;

    /// <summary>Há som tocando agora.</summary>
    public bool Active;

    /// <summary>Multiplicador escolhido pelo usuário (Suave/Normal/Intensa), para os efeitos dosarem a reação.</summary>
    public float Intensity = 1f;

    public float BassI => MathF.Min(1f, Bass * Intensity);
    public float LevelI => MathF.Min(1f, Level * Intensity);
    public float BeatI => MathF.Min(1f, Beat * Intensity);

    public static readonly AudioFrame Silent = new();
}

/// <summary>
/// Captura o que está tocando no PC (WASAPI loopback: o mesmo som que vai para os alto-falantes,
/// nunca o microfone) e o transforma em bandas de frequência e batidas. Nada é gravado em disco.
/// <see cref="Analyze"/> é chamado pelo thread de render; a captura roda no thread do NAudio.
/// </summary>
internal sealed class AudioAnalyzer : IDisposable
{
    private const int FftSize = 2048;
    private const int RingSize = 16384;
    private const float MinFreq = 30f, MaxFreq = 16000f;
    private const float DynamicRangeDb = 48f;

    private readonly object _lock = new();
    private readonly float[] _ring = new float[RingSize];
    private int _ringPos;
    private long _lastDataTicks;

    private readonly float[] _window = new float[FftSize];
    private readonly float[] _re = new float[FftSize];
    private readonly float[] _im = new float[FftSize];
    private readonly float[] _mag = new float[FftSize / 2];
    private readonly float[] _target = new float[AudioFrame.BandCount];
    private readonly float[] _bandLo = new float[AudioFrame.BandCount];
    private readonly float[] _bandHi = new float[AudioFrame.BandCount];

    private WasapiLoopbackCapture? _capture;
    private string? _deviceId;
    private int _sampleRate = 48000;
    private volatile bool _captureFailed;
    private double _nextDeviceCheck;

    private float _refDb = -30f;
    private float _bassAvg;
    private double _lastBeat;
    private double _time;

    public AudioFrame Frame { get; } = new();

    public AudioAnalyzer()
    {
        for (int i = 0; i < FftSize; i++)
            _window[i] = 0.5f * (1 - MathF.Cos(2 * MathF.PI * i / (FftSize - 1))); // Hann

        float ratio = MathF.Pow(MaxFreq / MinFreq, 1f / AudioFrame.BandCount);
        for (int b = 0; b < AudioFrame.BandCount; b++)
        {
            _bandLo[b] = MinFreq * MathF.Pow(ratio, b);
            _bandHi[b] = _bandLo[b] * ratio;
        }
    }

    /// <summary>Atualiza <see cref="Frame"/>. Também (re)inicia a captura e segue a troca do dispositivo padrão.</summary>
    public void Analyze(double dt)
    {
        _time += dt;
        if (_time >= _nextDeviceCheck)
        {
            _nextDeviceCheck = _time + 2.0;
            EnsureCapture();
        }

        var f = Frame;
        float fdt = (float)dt;

        bool fresh;
        lock (_lock)
        {
            fresh = Environment.TickCount64 - _lastDataTicks < 250;
            if (fresh)
            {
                int start = _ringPos - FftSize;
                for (int i = 0; i < FftSize; i++)
                    _re[i] = _ring[(start + i + RingSize) % RingSize] * _window[i];
            }
        }

        // O loopback não entrega nada quando o sistema está em silêncio: tudo decai até zero.
        float rms = 0;
        if (fresh)
        {
            for (int i = 0; i < FftSize; i++) rms += _re[i] * _re[i];
            rms = MathF.Sqrt(rms / FftSize) * 1.63f; // compensa a janela de Hann
        }
        f.Active = fresh && rms > 1e-4f;

        if (f.Active)
        {
            Array.Clear(_im);
            Fft(_re, _im);
            float scale = 2f / FftSize;
            for (int i = 0; i < _mag.Length; i++)
                _mag[i] = MathF.Sqrt(_re[i] * _re[i] + _im[i] * _im[i]) * scale;

            // Ganho automático: a referência acompanha o pico e desce devagar quando a música fica baixa.
            float peakDb = -120f;
            for (int b = 0; b < AudioFrame.BandCount; b++)
            {
                float db = 20f * MathF.Log10(BandMagnitude(b) + 1e-9f);
                _target[b] = db;
                if (db > peakDb) peakDb = db;
            }
            _refDb = peakDb > _refDb ? peakDb : MathF.Max(-70f, _refDb - 4f * fdt);
            for (int b = 0; b < AudioFrame.BandCount; b++)
                _target[b] = Math.Clamp((_target[b] - (_refDb - DynamicRangeDb)) / DynamicRangeDb, 0f, 1f);
        }
        else
        {
            Array.Clear(_target);
        }

        // Sobe rápido, desce suave (como os VU meters).
        float attack = 1f - MathF.Exp(-fdt * 30f);
        float release = 1f - MathF.Exp(-fdt * 7f);
        for (int b = 0; b < AudioFrame.BandCount; b++)
        {
            float cur = f.Bands[b], t = _target[b];
            f.Bands[b] = cur + (t - cur) * (t > cur ? attack : release);
        }

        f.Bass = Average(f.Bands, 30, 150);
        f.Mid = Average(f.Bands, 150, 2000);
        f.Treble = Average(f.Bands, 2000, 16000);
        float level = f.Active ? Math.Clamp((20f * MathF.Log10(rms + 1e-9f) + 50f) / 44f, 0f, 1f) : 0f;
        f.Level += (level - f.Level) * (level > f.Level ? attack : release);

        DetectBeat(f, fdt);
    }

    private void DetectBeat(AudioFrame f, float dt)
    {
        // Batida = energia dos graves bem acima da média recente.
        float bass = 0f;
        if (f.Active)
        {
            int n = BandIndex(150);
            for (int b = 0; b < n; b++) bass += _target[b];
            bass /= n;
        }
        bool beat = f.Active && bass > 0.35f && bass > _bassAvg * 1.25f + 0.06f && _time - _lastBeat > 0.25;
        _bassAvg += (bass - _bassAvg) * (1f - MathF.Exp(-dt * 2.5f));
        if (beat) { _lastBeat = _time; f.Beat = 1f; }
        else f.Beat *= MathF.Exp(-dt * 6f);
    }

    private float BandMagnitude(int b)
    {
        float binHz = (float)_sampleRate / FftSize;
        int lo = (int)(_bandLo[b] / binHz), hi = (int)MathF.Ceiling(_bandHi[b] / binHz);
        lo = Math.Clamp(lo, 1, _mag.Length - 1);
        hi = Math.Clamp(hi, lo, _mag.Length - 1);
        if (hi - lo <= 1)
        {
            // Banda mais estreita que a resolução da FFT (graves): interpola no centro.
            float pos = MathF.Sqrt(_bandLo[b] * _bandHi[b]) / binHz;
            int i = Math.Clamp((int)pos, 1, _mag.Length - 2);
            float frac = Math.Clamp(pos - i, 0f, 1f);
            return _mag[i] + (_mag[i + 1] - _mag[i]) * frac;
        }
        float max = 0;
        for (int i = lo; i < hi; i++) if (_mag[i] > max) max = _mag[i];
        return max;
    }

    private int BandIndex(float hz)
    {
        for (int b = 0; b < AudioFrame.BandCount; b++)
            if (_bandHi[b] >= hz) return Math.Max(1, b + 1);
        return AudioFrame.BandCount;
    }

    private float Average(float[] bands, float fromHz, float toHz)
    {
        float sum = 0; int n = 0;
        for (int b = 0; b < AudioFrame.BandCount; b++)
        {
            if (_bandHi[b] < fromHz || _bandLo[b] > toHz) continue;
            sum += bands[b]; n++;
        }
        return n == 0 ? 0 : sum / n;
    }

    private void EnsureCapture()
    {
        string? current = null;
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            if (enumerator.HasDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia))
                current = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia).ID;
        }
        catch (Exception ex)
        {
            Log.Error("Não foi possível consultar o dispositivo de áudio", ex);
        }

        if (_capture is not null && current == _deviceId && !_captureFailed) return;
        StopCapture();
        if (current is null) return;

        try
        {
            _capture = new WasapiLoopbackCapture();
            _sampleRate = _capture.WaveFormat.SampleRate;
            _capture.DataAvailable += OnData;
            _capture.RecordingStopped += (_, e) =>
            {
                // Dispositivo removido ou trocado: recria na próxima verificação.
                if (e.Exception is not null) Log.Error("Captura de áudio interrompida", e.Exception);
                _captureFailed = true;
            };
            _captureFailed = false;
            _capture.StartRecording();
            _deviceId = current;
            Log.Info($"Captura de áudio ativa ({_capture.WaveFormat.SampleRate} Hz, {_capture.WaveFormat.Channels} canais).");
        }
        catch (Exception ex)
        {
            Log.Error("Não foi possível iniciar a captura de áudio", ex);
            StopCapture();
        }
    }

    private void OnData(object? sender, WaveInEventArgs e)
    {
        var format = ((WasapiLoopbackCapture)sender!).WaveFormat;
        int channels = Math.Max(1, format.Channels);
        bool isFloat = format.Encoding == WaveFormatEncoding.IeeeFloat
            || (format.Encoding == WaveFormatEncoding.Extensible && format.BitsPerSample == 32);
        int bytesPerSample = format.BitsPerSample / 8;
        int frameBytes = bytesPerSample * channels;
        int frames = e.BytesRecorded / frameBytes;
        if (frames == 0) return;

        lock (_lock)
        {
            for (int fr = 0; fr < frames; fr++)
            {
                float sum = 0;
                int offset = fr * frameBytes;
                for (int c = 0; c < channels; c++)
                {
                    int o = offset + c * bytesPerSample;
                    sum += isFloat ? BitConverter.ToSingle(e.Buffer, o)
                        : bytesPerSample == 2 ? BitConverter.ToInt16(e.Buffer, o) / 32768f
                        : 0f;
                }
                _ring[_ringPos] = sum / channels;
                _ringPos = (_ringPos + 1) % RingSize;
            }
            _lastDataTicks = Environment.TickCount64;
        }
    }

    private void StopCapture()
    {
        if (_capture is null) return;
        try
        {
            _capture.DataAvailable -= OnData;
            _capture.StopRecording();
        }
        catch { /* o dispositivo pode já ter sumido */ }
        _capture.Dispose();
        _capture = null;
        _deviceId = null;
    }

    public void Dispose() => StopCapture();

    /// <summary>FFT radix-2 iterativa, in-place.</summary>
    private static void Fft(float[] re, float[] im)
    {
        int n = re.Length;
        for (int i = 1, j = 0; i < n; i++)
        {
            int bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1) j ^= bit;
            j ^= bit;
            if (i < j)
            {
                (re[i], re[j]) = (re[j], re[i]);
                (im[i], im[j]) = (im[j], im[i]);
            }
        }
        for (int len = 2; len <= n; len <<= 1)
        {
            double ang = -2 * Math.PI / len;
            float wr = (float)Math.Cos(ang), wi = (float)Math.Sin(ang);
            int half = len >> 1;
            for (int i = 0; i < n; i += len)
            {
                float cr = 1, ci = 0;
                for (int k = 0; k < half; k++)
                {
                    int a = i + k, b = a + half;
                    float tr = re[b] * cr - im[b] * ci;
                    float ti = re[b] * ci + im[b] * cr;
                    re[b] = re[a] - tr; im[b] = im[a] - ti;
                    re[a] += tr; im[a] += ti;
                    float ncr = cr * wr - ci * wi;
                    ci = cr * wi + ci * wr;
                    cr = ncr;
                }
            }
        }
    }
}
