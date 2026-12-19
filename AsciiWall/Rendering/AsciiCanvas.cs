namespace AsciiWall.Rendering;

/// <summary>Grade de células (caractere + cor) que os efeitos preenchem a cada quadro.</summary>
internal sealed class AsciiCanvas
{
    public int Cols { get; }
    public int Rows { get; }
    public uint Background { get; set; }

    private readonly char[] _chars;
    private readonly uint[] _colors;
    private uint[]? _backgrounds; // só a camada de widgets usa (capa do "Tocando agora")
    private bool _anyBackground;
    private const uint HasBackground = 0x01000000;

    public AsciiCanvas(int cols, int rows)
    {
        Cols = cols;
        Rows = rows;
        _chars = new char[cols * rows];
        _colors = new uint[cols * rows];
        Clear();
    }

    public void Clear()
    {
        Array.Fill(_chars, ' ');
        if (_anyBackground) { Array.Clear(_backgrounds!); _anyBackground = false; }
    }

    /// <summary>Cor de fundo própria de uma célula (só na camada de widgets).</summary>
    public void SetBackground(int x, int y, uint color)
    {
        if ((uint)x >= (uint)Cols || (uint)y >= (uint)Rows) return;
        _backgrounds ??= new uint[Cols * Rows];
        _backgrounds[y * Cols + x] = (color & 0xFFFFFF) | HasBackground;
        _anyBackground = true;
    }

    /// <summary>Acesso direto às células, para camadas de pós-processamento (ex.: reação ao mouse).</summary>
    public char[] Chars => _chars;
    public uint[] Colors => _colors;

    public void Set(int x, int y, char c, uint color)
    {
        if ((uint)x >= (uint)Cols || (uint)y >= (uint)Rows) return;
        int i = y * Cols + x;
        _chars[i] = c;
        _colors[i] = color;
    }

    /// <summary>
    /// Desenha a grade num buffer 32bpp de largura x altura pixels.
    /// Todo pixel sai com alfa 0xFF: no desktop do 24H2 a janela é composta pelo DWM
    /// e alfa 0 significa "totalmente transparente".
    /// </summary>
    /// <param name="overlay">
    /// Camada por cima (widgets): não pinta o fundo e mistura cada glifo com o pixel que já está lá.
    /// </param>
    public unsafe void Rasterize(uint* pixels, int width, int height, GlyphAtlas atlas, bool overlay = false)
    {
        const uint Opaque = 0xFF000000;
        uint bg = Background | Opaque;
        if (!overlay) new Span<uint>(pixels, width * height).Fill(bg);

        int cw = atlas.CellW, ch = atlas.CellH;
        int br = (int)(bg >> 16) & 0xFF, bgG = (int)(bg >> 8) & 0xFF, bb = (int)bg & 0xFF;

        for (int y = 0; y < Rows; y++)
        {
            int py0 = y * ch;
            if (py0 >= height) break;
            int hMax = Math.Min(ch, height - py0);
            int rowBase = y * Cols;

            for (int x = 0; x < Cols; x++)
            {
                char c = _chars[rowBase + x];
                if (_anyBackground && _backgrounds![rowBase + x] is var cellBg && cellBg != 0)
                {
                    int bx = x * cw;
                    if (bx < width)
                    {
                        uint fill = (cellBg & 0xFFFFFF) | Opaque;
                        int bw = Math.Min(cw, width - bx);
                        for (int gy = 0; gy < hMax; gy++)
                            new Span<uint>(pixels + (long)(py0 + gy) * width + bx, bw).Fill(fill);
                    }
                }
                if (c == ' ') continue;
                byte[]? mask = atlas.Get(c);
                if (mask is null) continue;

                int px0 = x * cw;
                if (px0 >= width) break;
                int wMax = Math.Min(cw, width - px0);

                uint fg = _colors[rowBase + x] | Opaque;
                int fr = (int)(fg >> 16) & 0xFF, fgG = (int)(fg >> 8) & 0xFF, fb = (int)fg & 0xFF;

                fixed (byte* m = mask)
                {
                    for (int gy = 0; gy < hMax; gy++)
                    {
                        uint* dst = pixels + (long)(py0 + gy) * width + px0;
                        byte* mr = m + gy * cw;
                        for (int gx = 0; gx < wMax; gx++)
                        {
                            int a = mr[gx];
                            if (a == 0) continue;
                            if (a >= 250) { dst[gx] = fg; continue; }
                            int ur = br, ug = bgG, ub = bb;
                            if (overlay)
                            {
                                uint d = dst[gx];
                                ur = (int)(d >> 16) & 0xFF; ug = (int)(d >> 8) & 0xFF; ub = (int)d & 0xFF;
                            }
                            int r = ur + (((fr - ur) * a) >> 8);
                            int g = ug + (((fgG - ug) * a) >> 8);
                            int b = ub + (((fb - ub) * a) >> 8);
                            dst[gx] = Opaque | (uint)((r << 16) | (g << 8) | b);
                        }
                    }
                }
            }
        }
    }
}
