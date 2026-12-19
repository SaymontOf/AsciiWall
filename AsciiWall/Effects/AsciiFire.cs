using AsciiWall.Audio;
using AsciiWall.Rendering;

namespace AsciiWall.Effects;

/// <summary>Fogo no estilo clássico "Doom fire": o calor sobe, esfria e é soprado para os lados.</summary>
internal sealed class AsciiFire : IEffect, IAudioReactive
{
    private const string Ramp = " .,:;-=+*#%@";
    private const double StepSeconds = 1.0 / 30.0;
    private static readonly uint[] Palette = BuildPalette();

    private readonly Random _rng = new();
    private int _cols, _rows;
    private float[] _heat = [];
    private double _accumulator;
    private AudioFrame _audio = AudioFrame.Silent;

    /// <summary>O volume deixa as chamas mais altas; as batidas dão uma labareda.</summary>
    public void React(AudioFrame audio) => _audio = audio;

    public uint Background => 0x000000;

    public void Resize(int cols, int rows, Size cell)
    {
        _cols = cols;
        _rows = rows;
        _heat = new float[cols * (rows + 1)];
        // Aquece um pouco antes do primeiro quadro para não começar vazio.
        for (int i = 0; i < rows; i++) Step();
    }

    public void Update(double dt)
    {
        _accumulator += dt;
        int steps = 0;
        while (_accumulator >= StepSeconds && steps++ < 4)
        {
            Step();
            _accumulator -= StepSeconds;
        }
        if (_accumulator > StepSeconds) _accumulator = 0;
    }

    private void Step()
    {
        int source = _rows * _cols;
        for (int x = 0; x < _cols; x++)
            _heat[source + x] = (_rng.NextDouble() < 0.85 ? 0.75f + (float)_rng.NextDouble() * 0.25f : (float)_rng.NextDouble() * 0.3f)
                + 0.35f * _audio.BeatI;

        // Calibrado para as chamas chegarem a cerca de 45% da altura da tela.
        float decay = 4.5f / Math.Max(10, _rows) * (1f - 0.5f * _audio.LevelI - 0.2f * _audio.BeatI);
        for (int y = 0; y < _rows; y++)
        {
            int below = (y + 1) * _cols;
            int row = y * _cols;
            for (int x = 0; x < _cols; x++)
            {
                int dx = Math.Clamp(x + _rng.Next(-1, 2), 0, _cols - 1);
                float h = _heat[below + x] - (float)_rng.NextDouble() * decay;
                _heat[row + dx] = h < 0 ? 0 : h;
            }
        }
    }

    public void Draw(AsciiCanvas canvas)
    {
        for (int y = 0; y < _rows; y++)
        {
            int row = y * _cols;
            for (int x = 0; x < _cols; x++)
            {
                float h = _heat[row + x];
                if (h < 0.03f) continue;
                if (h > 1f) h = 1f;
                char c = Ramp[(int)(h * (Ramp.Length - 1))];
                canvas.Set(x, y, c, Palette[(int)(h * 255)]);
            }
        }
    }

    private static uint[] BuildPalette()
    {
        (float t, uint c)[] stops =
        [
            (0.00f, 0x000000), (0.25f, 0x5A0A00), (0.45f, 0xC41E00),
            (0.65f, 0xFF6A00), (0.82f, 0xFFC000), (1.00f, 0xFFF8E0),
        ];
        var palette = new uint[256];
        for (int i = 0; i < 256; i++)
        {
            float t = i / 255f;
            int s = 0;
            while (s < stops.Length - 2 && t > stops[s + 1].t) s++;
            float local = (t - stops[s].t) / (stops[s + 1].t - stops[s].t);
            palette[i] = ColorUtil.Lerp(stops[s].c, stops[s + 1].c, Math.Clamp(local, 0f, 1f));
        }
        return palette;
    }
}
