using AsciiWall.Rendering;

namespace AsciiWall.Effects;

/// <summary>Converte uma foto em arte ASCII e a anima (chuva, onda de luz ou decodificação).</summary>
internal sealed class PhotoAscii : IEffect
{
    // Do mais "vazio" ao mais "denso": a densidade de tinta do caractere representa o brilho.
    private const string Ramp = " .'`^\",:;Il!i><~+_-?][}{1)(|\\/tfjrxnuvczXYUJCLQ0OZmwqpdbkhao*#MW&8%B@$";
    private const string Noise = "01!@#$%&*+=?/\\|<>~^:;ABCDEFXYZ";
    private const float RedecodeEverySeconds = 60f;

    public enum Animation { Rain, Wave, Decode }

    private readonly string? _path;
    private readonly Animation _animation;
    private readonly bool _useColors;
    private readonly uint _accent;
    private readonly uint _head;
    private uint _seed = 0x9E3779B9;

    private int _cols, _rows;
    private bool _hasImage;
    private char[] _chars = [];
    private uint[] _colors = [];
    private float _t;

    // Chuva
    private float[] _light = [];
    private float[] _dropY = [];
    private float[] _dropSpeed = [];
    private int[] _dropLen = [];

    // Decodificação
    private float[] _resolveAt = [];
    private float _decodeStart;
    private float _glitchUntil, _nextGlitch;
    private int _glitchRow, _glitchRows, _glitchShift;

    public uint Background => 0x000000;

    public PhotoAscii(string? path, string animation, bool useColors, uint accent)
    {
        _path = path;
        _animation = animation switch
        {
            "wave" => Animation.Wave,
            "decode" => Animation.Decode,
            _ => Animation.Rain,
        };
        _useColors = useColors;
        _accent = accent;
        _head = ColorUtil.Lerp(accent, 0xFFFFFF, 0.85f);
    }

    public void Resize(int cols, int rows, Size cell)
    {
        _cols = cols;
        _rows = rows;
        _t = 0;
        int n = cols * rows;
        _chars = new char[n];
        _colors = new uint[n];

        var bitmap = ImageSampler.Load(_path);
        _hasImage = bitmap is not null;
        if (bitmap is not null)
        {
            var sample = ImageSampler.ToGrid(bitmap, cols, rows, cell);
            for (int i = 0; i < n; i++)
            {
                // Gama < 1 clareia os meios-tons: em ASCII a "tinta" já é rala, então fotos tendem a escurecer.
                float l = MathF.Pow(sample.Luma[i], 0.8f);
                _chars[i] = l < 0.03f ? ' ' : Ramp[Math.Clamp((int)(l * (Ramp.Length - 1)), 1, Ramp.Length - 1)];
                _colors[i] = _useColors ? Vivid(sample.Rgb[i], l) : ColorUtil.Scale(_accent, 0.45f + 0.55f * l);
            }
        }

        _light = new float[n];
        _dropY = new float[cols];
        _dropSpeed = new float[cols];
        _dropLen = new int[cols];
        for (int x = 0; x < cols; x++) RespawnDrop(x, initial: true);

        _resolveAt = new float[n];
        RestartDecode();
    }

    /// <summary>
    /// Mantém matiz e saturação da foto, mas leva o valor ao máximo e o reescala pelo brilho:
    /// como o caractere só cobre parte da célula, a cor "crua" ficaria escura demais.
    /// </summary>
    private static uint Vivid(uint rgb, float luma)
    {
        int max = Math.Max(ColorUtil.R(rgb), Math.Max(ColorUtil.G(rgb), ColorUtil.B(rgb)));
        if (max < 8) return ColorUtil.Rgb(40, 40, 40);
        float f = 255f / max * (0.55f + 0.45f * luma);
        return ColorUtil.Scale(rgb, f);
    }

    private void RespawnDrop(int x, bool initial)
    {
        _dropY[x] = initial ? -Rand() * _rows * 2 : -Rand() * _rows * 0.5f;
        _dropSpeed[x] = 8f + Rand() * 22f;
        _dropLen[x] = 6 + (int)(Rand() * Math.Max(8, _rows / 2));
    }

    private void RestartDecode()
    {
        _decodeStart = _t;
        // De cima para baixo, com bastante variação para parecer orgânico.
        for (int i = 0; i < _resolveAt.Length; i++)
            _resolveAt[i] = (i / _cols) / (float)Math.Max(1, _rows) * 2.2f + Rand() * 1.2f;
        _nextGlitch = _t + 4f;
        _glitchUntil = 0;
    }

    public void Update(double dt)
    {
        float fdt = (float)dt;
        _t += fdt;

        switch (_animation)
        {
            case Animation.Rain:
                UpdateRain(fdt);
                break;
            case Animation.Decode:
                if (_t - _decodeStart > RedecodeEverySeconds) RestartDecode();
                if (_t >= _nextGlitch)
                {
                    _glitchRow = (int)(Rand() * _rows);
                    _glitchRows = 1 + (int)(Rand() * 5);
                    _glitchShift = (int)(Rand() * 17) - 8;
                    _glitchUntil = _t + 0.2f + Rand() * 0.4f;
                    _nextGlitch = _t + 3f + Rand() * 6f;
                }
                break;
        }
    }

    private void UpdateRain(float dt)
    {
        for (int x = 0; x < _cols; x++)
        {
            float fade = dt * _dropSpeed[x] / _dropLen[x];
            for (int y = 0; y < _rows; y++)
            {
                int i = y * _cols + x;
                if (_light[i] > 0) _light[i] = Math.Max(0, _light[i] - fade);
            }

            int prev = (int)MathF.Floor(_dropY[x]);
            _dropY[x] += _dropSpeed[x] * dt;
            int now = (int)MathF.Floor(_dropY[x]);
            for (int r = Math.Max(0, prev + 1); r <= now && r < _rows; r++)
                _light[r * _cols + x] = 1f;

            if (_dropY[x] - _dropLen[x] > _rows) RespawnDrop(x, initial: false);
        }
    }

    public void Draw(AsciiCanvas canvas)
    {
        if (!_hasImage)
        {
            DrawHelp(canvas);
            return;
        }

        switch (_animation)
        {
            case Animation.Rain: DrawRain(canvas); break;
            case Animation.Wave: DrawWave(canvas); break;
            case Animation.Decode: DrawDecode(canvas); break;
        }
    }

    private void DrawRain(AsciiCanvas canvas)
    {
        int tick = (int)(_t * 10);
        for (int x = 0; x < _cols; x++)
        {
            int headRow = (int)MathF.Floor(_dropY[x]);
            for (int y = 0; y < _rows; y++)
            {
                int i = y * _cols + x;
                float light = _light[i];
                char c = _chars[i];

                if (y == headRow && light > 0)
                    canvas.Set(x, y, RandomNoise(), _head);
                else if (c != ' ')
                    canvas.Set(x, y, c, ColorUtil.Lerp(ColorUtil.Scale(_colors[i], 0.6f + 0.4f * light), 0xFFFFFF, light * 0.3f));
                else if (light > 0.08f) // nas áreas escuras a chuva continua visível, discreta
                    canvas.Set(x, y, Noise[(i * 7 + tick) % Noise.Length], ColorUtil.Scale(_accent, light * 0.45f));
            }
        }
    }

    private void DrawWave(AsciiCanvas canvas)
    {
        float invCols = 1f / Math.Max(1, _cols), invRows = 1f / Math.Max(1, _rows);
        for (int y = 0; y < _rows; y++)
        {
            for (int x = 0; x < _cols; x++)
            {
                int i = y * _cols + x;
                // Faixa diagonal que atravessa a tela a cada ~8 s.
                float u = x * invCols * 0.6f + y * invRows * 0.4f;
                float phase = u - _t * 0.12f;
                phase -= MathF.Floor(phase);
                float d = (phase - 0.5f) * 12f;
                float band = MathF.Exp(-d * d);

                char c = _chars[i];
                if (band > 0.6f && Rand() < band * 0.35f)
                {
                    uint baseColor = c == ' ' ? _accent : _colors[i];
                    canvas.Set(x, y, RandomNoise(), ColorUtil.Lerp(baseColor, 0xFFFFFF, band * 0.6f));
                }
                else if (c != ' ')
                {
                    uint color = ColorUtil.Scale(_colors[i], 0.7f + 0.3f * band);
                    canvas.Set(x, y, c, ColorUtil.Lerp(color, 0xFFFFFF, band * 0.25f));
                }
                else if (band > 0.5f)
                {
                    canvas.Set(x, y, '.', ColorUtil.Scale(_accent, band * 0.5f));
                }
            }
        }
    }

    private void DrawDecode(AsciiCanvas canvas)
    {
        float local = _t - _decodeStart;
        bool glitching = _t < _glitchUntil;

        for (int y = 0; y < _rows; y++)
        {
            bool glitchRow = glitching && y >= _glitchRow && y < _glitchRow + _glitchRows;
            for (int x = 0; x < _cols; x++)
            {
                int i = y * _cols + x;
                float since = local - _resolveAt[i];

                if (since < 0)
                {
                    // Ainda embaralhado.
                    if (Rand() < 0.55f)
                        canvas.Set(x, y, RandomNoise(), ColorUtil.Scale(_accent, 0.2f + 0.35f * Rand()));
                    continue;
                }

                int src = i;
                if (glitchRow)
                {
                    int sx = ((x - _glitchShift) % _cols + _cols) % _cols;
                    src = y * _cols + sx;
                }

                char c = _chars[src];
                if (c == ' ') continue;

                uint color = _colors[src];
                if (since < 0.15f)
                    color = ColorUtil.Lerp(color, 0xFFFFFF, 1f - since / 0.15f); // flash ao "travar" no lugar
                if (glitchRow)
                {
                    color = ColorUtil.Lerp(color, _accent, 0.5f);
                    if (Rand() < 0.3f) c = RandomNoise();
                }
                else if (Rand() < 0.0008f)
                {
                    c = RandomNoise(); // cintilação esparsa: a imagem nunca fica totalmente parada
                }

                canvas.Set(x, y, c, color);
            }
        }
    }

    private void DrawHelp(AsciiCanvas canvas)
    {
        string[] lines =
        [
            "F O T O   A S C I I",
            "",
            "Nenhuma imagem selecionada.",
            "",
            "Clique com o botão direito no ícone >_ da bandeja",
            "e escolha: Foto ASCII > Escolher imagem...",
        ];
        int top = _rows / 2 - lines.Length / 2;
        for (int l = 0; l < lines.Length; l++)
        {
            int left = (_cols - lines[l].Length) / 2;
            uint color = l == 0 ? _head : ColorUtil.Scale(_accent, 0.8f);
            for (int k = 0; k < lines[l].Length; k++)
                canvas.Set(left + k, top + l, lines[l][k], color);
        }
    }

    private char RandomNoise() => Noise[(int)(Rand() * Noise.Length)];

    /// <summary>xorshift32: bem mais barato que System.Random para dezenas de milhares de chamadas por quadro.</summary>
    private float Rand()
    {
        uint s = _seed;
        s ^= s << 13;
        s ^= s >> 17;
        s ^= s << 5;
        _seed = s;
        return (s >> 8) * (1f / 16777216f);
    }
}
