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

    public void Dispose()
    {
        _graphics.Dispose();
        _scratch.Dispose();
        _font.Dispose();
    }
}
