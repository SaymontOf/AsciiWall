using AsciiWall.Audio;
using AsciiWall.Rendering;

namespace AsciiWall.Effects;

/// <summary>Converte uma foto em arte ASCII e a anima (chuva, onda de luz ou decodificação).</summary>
internal sealed class PhotoAscii : IEffect, IAudioReactive
{
    // Do mais "vazio" ao mais "denso": a densidade de tinta do caractere representa o brilho.
    private const string Ramp = " .'`^\",:;Il!i><~+_-?][}{1)(|\\/tfjrxnuvczXYUJCLQ0OZmwqpdbkhao*#MW&8%B@$";
    private const string Noise = "01!@#$%&*+=?/\\|<>~^:;ABCDEFXYZ";
    private const float RedecodeEverySeconds = 60f;

    public enum Animation { Rain, Wave, Decode }
    public enum Style { Ascii, Contours, Sketch, Braille }

    private const float TransitionSeconds = 2.6f;
    private const float FrontWidth = 0.07f;

    /// <summary>Grade pronta de uma imagem (caractere e cor por célula).</summary>
    private sealed record Grid(char[] Chars, uint[] Colors);

    /// <summary>O GDI+ não aceita duas leituras do mesmo Bitmap ao mesmo tempo, e o cache de imagens é compartilhado.</summary>
    private static readonly object BuildLock = new();

    private readonly Playlist _playlist;
    private readonly int _monitor;
    private readonly bool _fit;
    private readonly Rectangle _safe;
    private readonly Animation _animation;
    private readonly Style _style;
    private readonly bool _useColors;
    private readonly uint _accent;
    private readonly uint _head;
    private uint _seed = 0x9E3779B9;

    private int _cols, _rows;
    private Size _cell;
    private bool _hasImage;

    // Slideshow
    private string? _currentPath, _pendingPath;
    private int _seenVersion, _generation, _pendingGeneration;
    private Task<Grid?>? _pending;
    private Grid? _next;
    private bool _transitioning;
    private float _transStart;
    private float[] _threshold = [];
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

    private AudioFrame _audio = AudioFrame.Silent;

    public uint Background => 0x000000;

    /// <summary>Graves aceleram a chuva; a foto pulsa de brilho nas batidas.</summary>
    public void React(AudioFrame audio) => _audio = audio;

    public PhotoAscii(Playlist playlist, int monitor, string animation, string style, bool useColors, uint accent, bool fit, Rectangle safeCells)
    {
        _playlist = playlist;
        _monitor = monitor;
        _fit = fit;
        _safe = safeCells;
        _style = style switch
        {
            "ascii" => Style.Ascii,
            "sketch" => Style.Sketch,
            "braille" => Style.Braille,
            _ => Style.Contours,
        };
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
        _cell = cell;
        _t = 0;
        int n = cols * rows;

        // Grade nova invalida conversões em andamento e transições do tamanho antigo.
        _generation++;
        _pending = null;
        _transitioning = false;
        _next = null;
        _threshold = new float[n];

        _seenVersion = _playlist.Version;
        _currentPath = _playlist.Current(_monitor);
        var grid = BuildGrid(_currentPath, cols, rows, cell);
        _hasImage = grid is not null;
        _chars = grid?.Chars ?? new char[n];
        _colors = grid?.Colors ?? new uint[n];
        if (grid is null) Array.Fill(_chars, ' ');

        _light = new float[n];
        _dropY = new float[cols];
        _dropSpeed = new float[cols];
        _dropLen = new int[cols];
        for (int x = 0; x < cols; x++) RespawnDrop(x, initial: true);

        _resolveAt = new float[n];
        RestartDecode();
    }

    /// <summary>
    /// Converte uma imagem na grade de caracteres do estilo atual. Pode rodar fora do thread de
    /// render (troca do slideshow): só lê campos imutáveis. Retorna null se a imagem não abrir.
    /// </summary>
    private Grid? BuildGrid(string? path, int cols, int rows, Size cell)
    {
        lock (BuildLock)
        {
            var bitmap = ImageSampler.Load(path);
            if (bitmap is null) return null;
            if (!_fit) return BuildArea(bitmap, cols, rows, cell);

            // Ajustar: a imagem inteira, centralizada na área visível (acima da barra de tarefas),
            // sem cortar; o resto da tela fica vazio e a animação continua nele.
            var area = Rectangle.Intersect(_safe, new Rectangle(0, 0, cols, rows));
            if (area.Width < 4 || area.Height < 4) area = new Rectangle(0, 0, cols, rows);
            float scale = Math.Min(area.Width * cell.Width / (float)bitmap.Width, area.Height * cell.Height / (float)bitmap.Height);
            int iw = Math.Clamp((int)MathF.Round(bitmap.Width * scale / cell.Width), 1, area.Width);
            int ih = Math.Clamp((int)MathF.Round(bitmap.Height * scale / cell.Height), 1, area.Height);
            var inner = BuildArea(bitmap, iw, ih, cell);
            if (iw == cols && ih == rows) return inner;

            int ox = area.X + (area.Width - iw) / 2, oy = area.Y + (area.Height - ih) / 2;
            var chars = new char[cols * rows];
            var colors = new uint[cols * rows];
            Array.Fill(chars, ' ');
            for (int y = 0; y < ih; y++)
            {
                Array.Copy(inner.Chars, y * iw, chars, (oy + y) * cols + ox, iw);
                Array.Copy(inner.Colors, y * iw, colors, (oy + y) * cols + ox, iw);
            }
            return new Grid(chars, colors);
        }
    }

    /// <summary>Converte a imagem numa grade cols x rows que ela cobre inteira (recortando o centro se a proporção diferir).</summary>
    private Grid BuildArea(Bitmap bitmap, int cols, int rows, Size cell)
    {
        {
            int n = cols * rows;
            var chars = new char[n];
            var colors = new uint[n];
            var sample = ImageSampler.ToGrid(bitmap, cols, rows, cell);
            for (int i = 0; i < n; i++)
            {
                // Gama < 1 clareia os meios-tons: em ASCII a "tinta" já é rala, então fotos tendem a escurecer.
                float l = MathF.Pow(sample.Luma[i], 0.8f);
                colors[i] = _useColors ? Vivid(sample.Rgb[i], l) : ColorUtil.Scale(_accent, 0.45f + 0.55f * l);
                if (_style is Style.Ascii or Style.Contours)
                    chars[i] = l < 0.03f ? ' ' : Ramp[Math.Clamp((int)(l * (Ramp.Length - 1)), 1, Ramp.Length - 1)];
                else
                    chars[i] = ' ';
            }

            if (_style == Style.Braille)
                BuildBraille(bitmap, cols, rows, cell, chars);
            else if (_style is Style.Contours or Style.Sketch)
                ApplyContours(bitmap, cols, rows, cell, chars, colors);
            return new Grid(chars, colors);
        }
    }

    /// <summary>Sobrepõe caracteres de contorno (<c>- | / \</c>) onde a foto tem bordas fortes.</summary>
    private void ApplyContours(Bitmap bitmap, int cols, int rows, Size cell, char[] chars, uint[] colors)
    {
        var edges = EdgeDetector.Detect(bitmap, cols, rows, cell);
        for (int i = 0; i < edges.Length; i++)
        {
            if (edges[i] == '\0') continue;
            chars[i] = edges[i];
            // Contorno sempre legível, mesmo em regiões escuras da foto.
            uint baseColor = _style == Style.Sketch && !_useColors ? _accent : colors[i];
            colors[i] = ColorUtil.Lerp(baseColor, 0xFFFFFF, 0.35f);
        }
    }

    // ───────────────────────── Slideshow ─────────────────────────

    /// <summary>Segue a playlist: converte a próxima imagem em segundo plano e, quando pronta, faz a transição.</summary>
    private void UpdateSlideshow()
    {
        if (_pending is null && !_transitioning && _playlist.Version != _seenVersion)
        {
            _seenVersion = _playlist.Version;
            string? path = _playlist.Current(_monitor);
            if (path != _currentPath)
            {
                int cols = _cols, rows = _rows;
                Size cell = _cell;
                _pendingPath = path;
                _pendingGeneration = _generation;
                _pending = Task.Run(() => BuildGrid(path, cols, rows, cell));
            }
        }

        if (_pending is { IsCompleted: true } task)
        {
            _pending = null;
            Grid? grid = task.IsCompletedSuccessfully ? task.Result : null;
            if (_pendingGeneration != _generation) return; // a grade mudou de tamanho no meio do caminho
            _currentPath = _pendingPath;
            if (grid is null) return; // imagem que não abre: fica a atual

            if (!_hasImage)
            {
                _chars = grid.Chars;
                _colors = grid.Colors;
                _hasImage = true;
                RestartDecode();
            }
            else
            {
                StartTransition(grid);
            }
        }

        if (_transitioning && _next is not null)
        {
            float p = Progress();
            for (int i = 0; i < _threshold.Length; i++)
            {
                if (_threshold[i] > p) continue;
                _chars[i] = _next.Chars[i];
                _colors[i] = _next.Colors[i];
            }
            if (p >= 1f + FrontWidth)
            {
                _transitioning = false;
                _chars = _next.Chars;
                _colors = _next.Colors;
                _next = null;
            }
        }
    }

    private float Progress() => (_t - _transStart) / TransitionSeconds * (1f + FrontWidth);

    /// <summary>Escolhe um desenho de transição: varredura, do centro para fora, diagonal ou dissolução.</summary>
    private void StartTransition(Grid next)
    {
        // As grades de destino não podem ser as mesmas arrays exibidas: copia a atual antes de misturar.
        _chars = (char[])_chars.Clone();
        _colors = (uint[])_colors.Clone();
        _next = next;
        _transStart = _t;
        _transitioning = true;

        int mode = (int)(Rand() * 4);
        float cx = _cols / 2f, cy = _rows / 2f;
        float aspect = _cell.Height / (float)Math.Max(1, _cell.Width);
        float maxR = MathF.Sqrt(cx * cx + cy * aspect * (cy * aspect));
        for (int y = 0; y < _rows; y++)
        {
            for (int x = 0; x < _cols; x++)
            {
                float shape = mode switch
                {
                    0 => y / (float)_rows,                                                       // de cima para baixo
                    1 => MathF.Sqrt((x - cx) * (x - cx) + (y - cy) * aspect * ((y - cy) * aspect)) / maxR, // do centro
                    2 => x / (float)_cols * 0.7f + y / (float)_rows * 0.3f,                      // diagonal
                    _ => Rand(),                                                                 // dissolução
                };
                _threshold[y * _cols + x] = Math.Clamp(shape * 0.85f + Rand() * 0.15f, 0f, 1f);
            }
        }
    }

    /// <summary>A "frente" da transição: caracteres embaralhados e brilhantes onde a imagem está sendo trocada.</summary>
    private void DrawTransitionFront(AsciiCanvas canvas)
    {
        float p = Progress();
        for (int i = 0; i < _threshold.Length; i++)
        {
            float d = p - _threshold[i];
            if (d < -FrontWidth * 0.4f || d > FrontWidth) continue;
            float k = 1f - MathF.Abs(d) / FrontWidth; // 1 no centro da frente
            if (Rand() > 0.35f + 0.6f * k) continue;
            canvas.Set(i % _cols, i / _cols, RandomNoise(), ColorUtil.Lerp(_accent, 0xFFFFFF, 0.3f + 0.6f * k));
        }
    }

    /// <summary>
    /// Braille: cada célula tem 2x4 pontos. A foto é amostrada nessa resolução (8x a do ASCII) e
    /// binarizada com pontilhado Floyd–Steinberg, que preserva os tons espalhando o erro de arredondamento.
    /// </summary>
    private static void BuildBraille(Bitmap bitmap, int cols, int rows, Size cell, char[] chars)
    {
        int w = cols * 2, h = rows * 4;
        var luma = ImageSampler.ToGrid(bitmap, w, h, new SizeF(cols * cell.Width, rows * cell.Height)).Luma;
        for (int i = 0; i < luma.Length; i++) luma[i] = MathF.Pow(luma[i], 0.8f);

        var on = new bool[luma.Length];
        for (int y = 0; y < h; y++)
        {
            // Varredura em serpentina: evita "riscos" diagonais típicos do Floyd–Steinberg.
            bool ltr = (y & 1) == 0;
            int dir = ltr ? 1 : -1;
            for (int k = 0; k < w; k++)
            {
                int x = ltr ? k : w - 1 - k;
                int i = y * w + x;
                float old = luma[i];
                bool lit = old >= 0.5f;
                on[i] = lit;
                float err = old - (lit ? 1f : 0f);

                int xn = x + dir, xb = x - dir;
                if ((uint)xn < (uint)w) luma[i + dir] += err * 7 / 16f;
                if (y + 1 < h)
                {
                    int below = i + w;
                    if ((uint)xb < (uint)w) luma[below - dir] += err * 3 / 16f;
                    luma[below] += err * 5 / 16f;
                    if ((uint)xn < (uint)w) luma[below + dir] += err * 1 / 16f;
                }
            }
        }

        for (int cy = 0; cy < rows; cy++)
        {
            for (int cx = 0; cx < cols; cx++)
            {
                int bits = 0;
                for (int dx = 0; dx < 2; dx++)
                    for (int dy = 0; dy < 4; dy++)
                        if (on[(cy * 4 + dy) * w + cx * 2 + dx]) bits |= GlyphAtlas.BrailleBits[dx, dy];
                chars[cy * cols + cx] = bits == 0 ? ' ' : (char)(GlyphAtlas.BrailleBase + bits);
            }
        }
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
        UpdateSlideshow();

        switch (_animation)
        {
            case Animation.Rain:
                UpdateRain(fdt * (1f + 1.3f * _audio.BassI));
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

        float pulse = 0.3f * _audio.BeatI + 0.1f * _audio.LevelI;
        if (pulse > 0.01f)
        {
            var chars = canvas.Chars;
            var colors = canvas.Colors;
            for (int i = 0; i < chars.Length; i++)
                if (chars[i] != ' ') colors[i] = ColorUtil.Lerp(colors[i], 0xFFFFFF, pulse);
        }

        if (_transitioning) DrawTransitionFront(canvas);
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
                    canvas.Set(x, y, NoiseAt(i * 7 + tick), ColorUtil.Scale(_accent, light * 0.45f));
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
            "e escolha: Foto ASCII > Escolher imagens...",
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

    private char RandomNoise() => NoiseAt((int)(Rand() * 1024));

    /// <summary>Caractere de "ruído" coerente com o estilo: pontos Braille aleatórios no modo Braille.</summary>
    private char NoiseAt(int k) => _style == Style.Braille
        ? (char)(GlyphAtlas.BrailleBase + 1 + (int)((uint)(k * 37) % 255))
        : Noise[(int)((uint)k % Noise.Length)];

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
