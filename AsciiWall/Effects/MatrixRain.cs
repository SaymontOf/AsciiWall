using AsciiWall.Rendering;

namespace AsciiWall.Effects;

internal sealed class MatrixRain : IEffect
{
    private const string Glyphs = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ@#$%&*+=-<>?/\\|:;";

    private struct Drop
    {
        public float Y;
        public float Speed;
        public int Length;
    }

    private readonly uint _accent;
    private readonly uint _head;
    private readonly Random _rng = new();
    private int _cols, _rows;
    private float[] _light = [];
    private char[] _glyph = [];
    private Drop[] _drops = [];

    public uint Background => 0x000000;

    public MatrixRain(uint accent)
    {
        _accent = accent;
        _head = ColorUtil.Lerp(accent, 0xFFFFFF, 0.85f);
    }

    public void Resize(int cols, int rows, Size cell)
    {
        _cols = cols;
        _rows = rows;
        _light = new float[cols * rows];
        _glyph = new char[cols * rows];
        for (int i = 0; i < _glyph.Length; i++) _glyph[i] = RandomGlyph();
        _drops = new Drop[cols];
        for (int x = 0; x < cols; x++) _drops[x] = NewDrop(initial: true);
    }

    private Drop NewDrop(bool initial) => new()
    {
        Y = initial ? -_rng.Next(0, _rows * 2 + 1) : -_rng.Next(0, _rows / 2 + 1),
        Speed = 6f + (float)_rng.NextDouble() * 22f,
        Length = 6 + _rng.Next(0, Math.Max(8, _rows * 2 / 3)),
    };

    private char RandomGlyph() => Glyphs[_rng.Next(Glyphs.Length)];

    public void Update(double dt)
    {
        float fdt = (float)dt;
        for (int x = 0; x < _cols; x++)
        {
            ref Drop d = ref _drops[x];

            // O rastro some na mesma velocidade em que a gota desce.
            float fade = fdt * d.Speed / d.Length;
            for (int y = 0; y < _rows; y++)
            {
                int i = y * _cols + x;
                if (_light[i] <= 0) continue;
                _light[i] -= fade;
                if (_light[i] < 0) _light[i] = 0;
                else if (_rng.NextDouble() < dt * 0.6) _glyph[i] = RandomGlyph();
            }

            int prev = (int)MathF.Floor(d.Y);
            d.Y += d.Speed * fdt;
            int now = (int)MathF.Floor(d.Y);
            for (int r = prev + 1; r <= now; r++)
            {
                if (r < 0 || r >= _rows) continue;
                int i = r * _cols + x;
                _light[i] = 1f;
                _glyph[i] = RandomGlyph();
            }

            if (d.Y - d.Length > _rows) d = NewDrop(initial: false);
        }
    }

    public void Draw(AsciiCanvas canvas)
    {
        for (int x = 0; x < _cols; x++)
        {
            int headRow = (int)MathF.Floor(_drops[x].Y);
            for (int y = 0; y < _rows; y++)
            {
                int i = y * _cols + x;
                float l = _light[i];
                if (l <= 0.02f) continue;
                uint color = y == headRow ? _head : ColorUtil.Scale(_accent, 0.15f + 0.85f * l * l);
                canvas.Set(x, y, _glyph[i], color);
            }
        }
    }
}
