using AsciiWall.Audio;
using AsciiWall.Rendering;

namespace AsciiWall.Effects;

/// <summary>
/// Analisador de espectro: barras com resolução de meia célula, marcadores de pico que caem
/// devagar e um reflexo esmaecido abaixo da linha de base, que pisca nas batidas.
/// </summary>
internal sealed class Spectrum : IEffect, IAudioReactive
{
    private const int BarWidth = 2, Gap = 1;

    private readonly uint _accent;
    private readonly uint _top;
    private int _cols, _rows, _bars, _left, _baseline, _maxUnits;
    private float[] _height = [];  // em meias células
    private float[] _peak = [];
    private float[] _peakHold = [];
    private AudioFrame _audio = AudioFrame.Silent;
    private float _t;

    public uint Background => 0x000000;

    public Spectrum(uint accent)
    {
        _accent = accent;
        _top = ColorUtil.Lerp(accent, 0xFFFFFF, 0.75f);
    }

    public void Resize(int cols, int rows, Size cell)
    {
        _cols = cols;
        _rows = rows;
        _bars = Math.Clamp(cols / (BarWidth + Gap), 8, 128);
        _left = (cols - (_bars * (BarWidth + Gap) - Gap)) / 2;
        _baseline = (int)(rows * 0.64f);
        _maxUnits = Math.Max(4, (int)(rows * 0.50f) * 2);
        _height = new float[_bars];
        _peak = new float[_bars];
        _peakHold = new float[_bars];
    }

    public void React(AudioFrame audio) => _audio = audio;

    public void Update(double dt)
    {
        float fdt = (float)dt;
        _t += fdt;
        var bands = _audio.Bands;
        for (int i = 0; i < _bars; i++)
        {
            float v;
            if (_audio.Active)
            {
                float pos = i * (AudioFrame.BandCount - 1f) / Math.Max(1, _bars - 1);
                int b = (int)pos;
                float frac = pos - b;
                v = bands[b] + (bands[Math.Min(b + 1, AudioFrame.BandCount - 1)] - bands[b]) * frac;
                v = MathF.Pow(v, 1.4f); // realça o contraste entre as barras
            }
            else
            {
                // Sem som: uma ondulação discreta, para não parecer travado.
                v = 0.025f + 0.02f * MathF.Sin(_t * 1.6f + i * 0.35f);
            }
            _height[i] = v * _maxUnits;

            if (_height[i] >= _peak[i]) { _peak[i] = _height[i]; _peakHold[i] = 0.25f; }
            else if ((_peakHold[i] -= fdt) < 0) _peak[i] = MathF.Max(_height[i], _peak[i] - fdt * _maxUnits * 1.1f);
        }
    }

    public void Draw(AsciiCanvas canvas)
    {
        float beat = _audio.Beat;
        for (int i = 0; i < _bars; i++)
        {
            int x0 = _left + i * (BarWidth + Gap);
            int units = (int)MathF.Round(_height[i]);
            int fullCells = units / 2;
            bool half = (units & 1) == 1;

            for (int k = 0; k <= fullCells; k++)
            {
                if (k == fullCells && !half) break;
                int y = _baseline - 1 - k;
                if (y < 0) break;
                float h = (k + 1f) / (_maxUnits / 2f);
                uint color = h < 0.5f
                    ? ColorUtil.Lerp(ColorUtil.Scale(_accent, 0.45f), _accent, h * 2f)
                    : ColorUtil.Lerp(_accent, _top, (h - 0.5f) * 2f);
                char c = k == fullCells ? '▄' : '█';
                for (int dx = 0; dx < BarWidth; dx++) canvas.Set(x0 + dx, y, c, color);
            }

            // Marcador de pico.
            int peakUnits = (int)MathF.Round(_peak[i]);
            if (peakUnits > units + 1)
            {
                int py = _baseline - 1 - peakUnits / 2;
                char pc = (peakUnits & 1) == 1 ? '▄' : '▀';
                if ((peakUnits & 1) == 0) py++;
                if (py >= 0) for (int dx = 0; dx < BarWidth; dx++) canvas.Set(x0 + dx, py, pc, _top);
            }

            // Reflexo: metade da altura, cada vez mais fraco.
            int reflCells = (int)(fullCells * 0.45f);
            for (int k = 0; k < reflCells; k++)
            {
                int y = _baseline + 1 + k;
                if (y >= _rows) break;
                float fade = 1f - (float)k / Math.Max(1, reflCells);
                char c = fade > 0.66f ? '▒' : '░';
                uint color = ColorUtil.Scale(_accent, (0.18f + 0.3f * beat) * fade);
                for (int dx = 0; dx < BarWidth; dx++) canvas.Set(x0 + dx, y, c, color);
            }
        }

        // Linha de base, que acende nas batidas.
        uint line = ColorUtil.Lerp(ColorUtil.Scale(_accent, 0.3f), _top, beat * 0.8f);
        int lineFrom = Math.Max(0, _left - 2), lineTo = Math.Min(_cols, _left + _bars * (BarWidth + Gap) + 1);
        for (int x = lineFrom; x < lineTo; x++) canvas.Set(x, _baseline, '─', line);

        if (!_audio.Active)
        {
            const string msg = "aguardando áudio...";
            int mx = (_cols - msg.Length) / 2, my = Math.Min(_rows - 1, _baseline + 3);
            uint color = ColorUtil.Scale(_accent, 0.35f + 0.15f * MathF.Sin(_t * 2f));
            for (int k = 0; k < msg.Length; k++) canvas.Set(mx + k, my, msg[k], color);
        }
    }
}
