using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace AsciiWall.Rendering;

/// <summary>
/// Renderiza cada caractere uma única vez (sob demanda) numa máscara de alfa do tamanho da célula.
/// Usado exclusivamente pelo thread de render.
/// </summary>
internal sealed class GlyphAtlas : IDisposable
{
    private const TextFormatFlags Flags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;

    private readonly Font _font;
    private readonly Bitmap _scratch;
    private readonly Graphics _graphics;
    private readonly byte[]?[] _masks = new byte[]?[char.MaxValue + 1];
    private readonly bool[] _rendered = new bool[char.MaxValue + 1];

    public int CellW { get; }
    public int CellH { get; }

    public GlyphAtlas(string fontName, float pixelSize)
    {
        _font = new Font(fontName, Math.Max(4f, pixelSize), FontStyle.Regular, GraphicsUnit.Pixel);
        var size = TextRenderer.MeasureText("M", _font, Size.Empty, Flags);
        CellW = Math.Max(1, size.Width);
        CellH = Math.Max(1, size.Height);
        _scratch = new Bitmap(CellW, CellH, PixelFormat.Format32bppRgb);
        _graphics = Graphics.FromImage(_scratch);
    }

    public byte[]? Get(char c)
    {
        if (_rendered[c]) return _masks[c];
        _rendered[c] = true;
        return _masks[c] = Render(c);
    }

    private byte[]? Render(char c)
    {
        if (char.IsWhiteSpace(c)) return null;
        if (c is >= BrailleBase and <= (char)(BrailleBase + 0xFF)) return RenderBraille(c - BrailleBase);
        if (c is >= BarBase and <= (char)(BarBase + 8)) return RenderBar(c - BarBase);
        if (RenderBlock(c) is { } block) return block;
        if (RenderBox(c) is { } box) return box;

        _graphics.Clear(Color.Black);
        TextRenderer.DrawText(_graphics, c.ToString(), _font, Point.Empty, Color.White, Color.Black, Flags);

        var data = _scratch.LockBits(new Rectangle(0, 0, CellW, CellH), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
        try
        {
            var mask = new byte[CellW * CellH];
            var row = new int[CellW];
            bool any = false;
            for (int y = 0; y < CellH; y++)
            {
                Marshal.Copy(data.Scan0 + y * data.Stride, row, 0, CellW);
                for (int x = 0; x < CellW; x++)
                {
                    int p = row[x];
                    // ClearType pode colorir as bordas; o maior canal vira a cobertura.
                    int a = Math.Max((p >> 16) & 0xFF, Math.Max((p >> 8) & 0xFF, p & 0xFF));
                    mask[y * CellW + x] = (byte)a;
                    any |= a != 0;
                }
            }
            return any ? mask : null;
        }
        finally
        {
            _scratch.UnlockBits(data);
        }
    }

    public const char BrailleBase = '\u2800';

    /// <summary>Bit de cada ponto Braille, indexado por [coluna, linha] (padrão Unicode).</summary>
    public static readonly int[,] BrailleBits =
    {
        { 0x01, 0x02, 0x04, 0x40 },
        { 0x08, 0x10, 0x20, 0x80 },
    };

    /// <summary>
    /// Desenha os pontos Braille por código, encaixados exatamente na célula. A Consolas não tem
    /// esses caracteres e as fontes de reserva os desenham desalinhados com a grade.
    /// </summary>
    private byte[]? RenderBraille(int bits)
    {
        if (bits == 0) return null;
        var mask = new byte[CellW * CellH];
        float radius = Math.Max(0.6f, Math.Min(CellW / 4f, CellH / 8f) * 0.8f);

        for (int dx = 0; dx < 2; dx++)
        {
            for (int dy = 0; dy < 4; dy++)
            {
                if ((bits & BrailleBits[dx, dy]) == 0) continue;
                float cx = CellW * (dx == 0 ? 0.25f : 0.75f);
                float cy = CellH * (dy * 2 + 1) / 8f;
                int x0 = Math.Max(0, (int)(cx - radius - 1)), x1 = Math.Min(CellW - 1, (int)(cx + radius + 1));
                int y0 = Math.Max(0, (int)(cy - radius - 1)), y1 = Math.Min(CellH - 1, (int)(cy + radius + 1));
                for (int py = y0; py <= y1; py++)
                {
                    for (int px = x0; px <= x1; px++)
                    {
                        float ddx = px + 0.5f - cx, ddy = py + 0.5f - cy;
                        // Cobertura antisserrilhada: 1 dentro do disco, rampa de 1 px na borda.
                        float coverage = Math.Clamp(radius + 0.5f - MathF.Sqrt(ddx * ddx + ddy * ddy), 0f, 1f);
                        byte a = (byte)(coverage * 255);
                        int i = py * CellW + px;
                        if (a > mask[i]) mask[i] = a;
                    }
                }
            }
        }
        return mask;
    }

    /// <summary>
    /// Blocos (U+2580–U+2595): ▀ ▁..▇ █ ▉..▏ ▐ ░ ▒ ▓ ▔ ▕. Preenchem a célula exatamente, então
    /// "▀"/"▄" viram pixels quadrados (meia célula) e barras/gráficos encostam sem frestas.
    /// </summary>
    private byte[]? RenderBlock(char c)
    {
        if (c is < '\u2580' or > '\u2595') return null;
        int w = CellW, h = CellH;
        (float x0, float y0, float x1, float y1, byte a) = c switch
        {
            '\u2580' => (0f, 0f, 1f, 0.5f, (byte)255),
            >= '\u2581' and <= '\u2588' => (0f, 1f - (c - '\u2580') / 8f, 1f, 1f, (byte)255),
            >= '\u2589' and <= '\u258F' => (0f, 0f, ('\u2590' - c) / 8f, 1f, (byte)255),
            '\u2590' => (0.5f, 0f, 1f, 1f, (byte)255),
            '\u2591' => (0f, 0f, 1f, 1f, (byte)64),
            '\u2592' => (0f, 0f, 1f, 1f, (byte)128),
            '\u2593' => (0f, 0f, 1f, 1f, (byte)192),
            '\u2594' => (0f, 0f, 1f, 0.125f, (byte)255),
            _ => (0.875f, 0f, 1f, 1f, (byte)255), // ▕
        };
        var mask = new byte[w * h];
        int px0 = (int)MathF.Round(x0 * w), px1 = Math.Max(px0 + 1, (int)MathF.Round(x1 * w));
        int py0 = (int)MathF.Round(y0 * h), py1 = Math.Max(py0 + 1, (int)MathF.Round(y1 * h));
        for (int y = py0; y < Math.Min(py1, h); y++)
            for (int x = px0; x < Math.Min(px1, w); x++)
                mask[y * w + x] = a;
        return mask;
    }

    /// <summary>
    /// Glifos próprios (área de uso privado do Unicode) para as barras dos widgets: uma faixa
    /// horizontal com folga em cima e embaixo, preenchida em oitavos (<see cref="BarBase"/> + 0..8),
    /// para barras de linhas vizinhas não se fundirem.
    /// </summary>
    public const char BarBase = '\uE000';

    private byte[]? RenderBar(int eighths)
    {
        if (eighths <= 0) return null;
        int w = CellW, h = CellH;
        var mask = new byte[w * h];
        int y0 = (int)MathF.Round(h * 0.30f), y1 = Math.Max(y0 + 1, (int)MathF.Round(h * 0.72f));
        int x1 = Math.Max(1, (int)MathF.Round(w * eighths / 8f));
        for (int y = y0; y < y1; y++)
            for (int x = 0; x < x1; x++)
                mask[y * w + x] = 255;
        return mask;
    }

    /// <summary>
    /// Molduras finas (─ │ ┌ ┐ └ ┘ ├ ┤ ┬ ┴ ┼ e os cantos arredondados ╭ ╮ ╯ ╰): linhas que vão até
    /// a borda da célula, para emendarem com as vizinhas.
    /// </summary>
    private byte[]? RenderBox(char c)
    {
        // Braços: cima, baixo, esquerda, direita.
        (bool up, bool down, bool left, bool right)? arms = c switch
        {
            '─' => (false, false, true, true),
            '│' => (true, true, false, false),
            '┌' or '╭' => (false, true, false, true),
            '┐' or '╮' => (false, true, true, false),
            '└' or '╰' => (true, false, false, true),
            '┘' or '╯' => (true, false, true, false),
            '├' => (true, true, false, true),
            '┤' => (true, true, true, false),
            '┬' => (false, true, true, true),
            '┴' => (true, false, true, true),
            '┼' => (true, true, true, true),
            _ => null,
        };
        if (arms is not var (up, down, left, right)) return null;

        int w = CellW, h = CellH;
        int t = Math.Max(1, (int)MathF.Round(w / 9f));
        int cx = (w - t) / 2, cy = (h - t) / 2;
        var mask = new byte[w * h];
        void Fill(int x0, int y0, int x1, int y1)
        {
            for (int y = Math.Max(0, y0); y < Math.Min(h, y1); y++)
                for (int x = Math.Max(0, x0); x < Math.Min(w, x1); x++)
                    mask[y * w + x] = 255;
        }
        if (up) Fill(cx, 0, cx + t, cy + t);
        if (down) Fill(cx, cy, cx + t, h);
        if (left) Fill(0, cy, cx + t, cy + t);
        if (right) Fill(cx, cy, w, cy + t);
        return mask;
    }

    public void Dispose()
    {
        _graphics.Dispose();
        _scratch.Dispose();
        _font.Dispose();
    }
}
