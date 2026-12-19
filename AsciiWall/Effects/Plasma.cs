using AsciiWall.Rendering;

namespace AsciiWall.Effects;

/// <summary>Plasma demoscene: soma de senóides mapeada para caracteres e tons da cor de destaque.</summary>
internal sealed class Plasma : IEffect
{
    private const string Ramp = " .,:;ox%#@";

    private readonly float _hue;
    private int _cols, _rows;
    private float _t;

    public uint Background => 0x000000;

    public Plasma(uint accent)
    {
        _hue = ColorUtil.Hue(accent);
    }

    public void Resize(int cols, int rows, Size cell)
    {
        _cols = cols;
        _rows = rows;
    }

    public void Update(double dt) => _t += (float)dt;

    public void Draw(AsciiCanvas canvas)
    {
        float t = _t;
        float cx = _cols / 2f, cy = _rows / 2f;
        for (int y = 0; y < _rows; y++)
        {
            // Células são ~2x mais altas que largas, então Y anda mais rápido.
            float fy = y * 0.12f;
            float dy = (y - cy) * 0.12f;
            for (int x = 0; x < _cols; x++)
            {
                float fx = x * 0.06f;
                float dx = (x - cx) * 0.06f;
                float v = MathF.Sin(fx + t)
                        + MathF.Sin(fy * 1.3f - t * 0.8f)
                        + MathF.Sin((fx + fy) * 0.7f + t * 0.6f)
                        + MathF.Sin(MathF.Sqrt(dx * dx + dy * dy) * 1.5f - t * 1.2f);
                float n = (v + 4f) / 8f;
                char c = Ramp[Math.Clamp((int)(n * Ramp.Length), 0, Ramp.Length - 1)];
                if (c == ' ') continue;
                canvas.Set(x, y, c, ColorUtil.FromHsv(_hue + (n - 0.5f) * 0.3f, 0.75f, 0.2f + 0.8f * n));
            }
        }
    }
}
