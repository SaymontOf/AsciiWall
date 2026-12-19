using AsciiWall.Audio;
using AsciiWall.Rendering;

namespace AsciiWall.Effects;

/// <summary>Viagem pelo espaço: estrelas vêm do centro em direção à câmera.</summary>
internal sealed class Starfield : IEffect, IAudioReactive
{
    private struct Star
    {
        public float X, Y, Z;
    }

    private const float Speed = 0.22f;

    private readonly uint _dim;
    private readonly Random _rng = new();
    private int _cols, _rows;
    private Star[] _stars = [];
    private AudioFrame _audio = AudioFrame.Silent;

    /// <summary>Graves aceleram a viagem; cada batida é um salto para frente.</summary>
    public void React(AudioFrame audio) => _audio = audio;

    public uint Background => 0x000000;

    public Starfield(uint accent)
    {
        _dim = ColorUtil.Scale(accent, 0.3f);
    }

    public void Resize(int cols, int rows, Size cell)
    {
        _cols = cols;
        _rows = rows;
        _stars = new Star[Math.Clamp(cols * rows / 25, 50, 4000)];
        for (int i = 0; i < _stars.Length; i++) _stars[i] = Spawn((float)_rng.NextDouble() * 0.98f + 0.02f);
    }

    private Star Spawn(float z) => new()
    {
        X = (float)_rng.NextDouble() * 2 - 1,
        Y = (float)_rng.NextDouble() * 2 - 1,
        Z = z,
    };

    public void Update(double dt)
    {
        float cx = _cols / 2f, cy = _rows / 2f;
        for (int i = 0; i < _stars.Length; i++)
        {
            ref Star s = ref _stars[i];
            s.Z -= (float)dt * Speed * (1f + 2.5f * _audio.BassI + 5f * _audio.BeatI);
            if (s.Z <= 0.02f) { s = Spawn(1f); continue; }
            float sx = cx + s.X / s.Z * cx;
            float sy = cy + s.Y / s.Z * cy;
            if (sx < 0 || sx >= _cols || sy < 0 || sy >= _rows) s = Spawn(1f);
        }
    }

    public void Draw(AsciiCanvas canvas)
    {
        float cx = _cols / 2f, cy = _rows / 2f;
        foreach (var s in _stars)
        {
            int x = (int)(cx + s.X / s.Z * cx);
            int y = (int)(cy + s.Y / s.Z * cy);
            char c = s.Z < 0.2f ? '@' : s.Z < 0.4f ? '*' : s.Z < 0.65f ? '+' : '.';
            float bright = 1f - s.Z;
            canvas.Set(x, y, c, ColorUtil.Lerp(_dim, 0xFFFFFF, bright * bright));
        }
    }
}
