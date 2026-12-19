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

    public void Dispose()
    {
        _graphics.Dispose();
        _scratch.Dispose();
        _font.Dispose();
    }
}
