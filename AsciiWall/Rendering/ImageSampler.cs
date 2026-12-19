using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace AsciiWall.Rendering;

/// <summary>Carrega fotos (com cache) e as reduz para uma grade de células.</summary>
internal static class ImageSampler
{
    private const int MaxSourceSide = 2048;
    private const int ExifOrientation = 0x0112;

    private static readonly object Gate = new();
    private static string? _cachedPath;
    private static DateTime _cachedStamp;
    private static Bitmap? _cached;

    /// <summary>Resultado por célula: luminância normalizada (0..1) e cor média (0x00RRGGBB).</summary>
    public sealed record Sample(float[] Luma, uint[] Rgb);

    /// <summary>Carrega a imagem (reutilizando a última se o arquivo não mudou). Retorna null se falhar.</summary>
    public static Bitmap? Load(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
        lock (Gate)
        {
            var stamp = File.GetLastWriteTimeUtc(path);
            if (_cached is not null && _cachedPath == path && _cachedStamp == stamp) return _cached;

            try
            {
                using var stream = File.OpenRead(path);
                using var original = Image.FromStream(stream, useEmbeddedColorManagement: true, validateImageData: true);
                ApplyExifOrientation(original);

                // Reduz fotos enormes uma única vez: amostrar uma foto de 48 MP a cada troca de fonte seria lento.
                float scale = Math.Min(1f, (float)MaxSourceSide / Math.Max(original.Width, original.Height));
                int w = Math.Max(1, (int)(original.Width * scale));
                int h = Math.Max(1, (int)(original.Height * scale));
                var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
                using (var g = Graphics.FromImage(bmp))
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.Clear(Color.Black); // PNGs transparentes ficam sobre preto
                    g.DrawImage(original, 0, 0, w, h);
                }

                _cached?.Dispose();
                _cached = bmp;
                _cachedPath = path;
                _cachedStamp = stamp;
                Log.Info($"Imagem carregada: {path} ({original.Width}x{original.Height}).");
                return bmp;
            }
            catch (Exception ex)
            {
                Log.Error($"Não foi possível abrir a imagem {path}", ex);
                return null;
            }
        }
    }

    /// <summary>
    /// Reduz a imagem para cols x rows, recortando o centro para cobrir a tela inteira
    /// (como um wallpaper "preencher"), e estica o contraste.
    /// </summary>
    public static Sample ToGrid(Bitmap source, int cols, int rows, Size cell) =>
        ToGrid(source, cols, rows, new SizeF(cols * cell.Width, rows * cell.Height));

    /// <summary>
    /// Amostra a imagem numa grade cols x rows que representa uma área de <paramref name="area"/> pixels na tela.
    /// Permite amostrar em resolução maior que a das células (ex.: 2x4 por célula no Braille).
    /// </summary>
    public static Sample ToGrid(Bitmap source, int cols, int rows, SizeF area)
    {
        // Proporção real da área da tela em pixels (células não são quadradas).
        float targetW = area.Width, targetH = area.Height;
        float scale = Math.Max(targetW / source.Width, targetH / source.Height);
        float cropW = targetW / scale, cropH = targetH / scale;
        var crop = new RectangleF((source.Width - cropW) / 2f, (source.Height - cropH) / 2f, cropW, cropH);

        using var small = new Bitmap(cols, rows, PixelFormat.Format32bppArgb);
        lock (Gate)
        {
            using var g = Graphics.FromImage(small);
            g.InterpolationMode = InterpolationMode.HighQualityBilinear; // filtra a área de cada célula
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            using var attrs = new ImageAttributes();
            attrs.SetWrapMode(WrapMode.TileFlipXY); // evita bordas escuras no recorte
            g.DrawImage(source, new Rectangle(0, 0, cols, rows), crop.X, crop.Y, crop.Width, crop.Height, GraphicsUnit.Pixel, attrs);
        }

        var data = small.LockBits(new Rectangle(0, 0, cols, rows), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        var pixels = new int[cols * rows];
        try
        {
            for (int y = 0; y < rows; y++)
                Marshal.Copy(data.Scan0 + y * data.Stride, pixels, y * cols, cols);
        }
        finally
        {
            small.UnlockBits(data);
        }

        var luma = new float[pixels.Length];
        var rgb = new uint[pixels.Length];
        for (int i = 0; i < pixels.Length; i++)
        {
            uint p = (uint)pixels[i] & 0xFFFFFF;
            rgb[i] = p;
            luma[i] = (0.2126f * ColorUtil.R(p) + 0.7152f * ColorUtil.G(p) + 0.0722f * ColorUtil.B(p)) / 255f;
        }

        StretchContrast(luma);
        return new Sample(luma, rgb);
    }

    /// <summary>Mapeia os percentis 1% e 99% para 0 e 1: fotos "lavadas" ganham definição.</summary>
    private static void StretchContrast(float[] luma)
    {
        if (luma.Length == 0) return;
        var histogram = new int[256];
        foreach (float l in luma) histogram[Math.Clamp((int)(l * 255), 0, 255)]++;

        int lowCut = luma.Length / 100, highCut = luma.Length - luma.Length / 100;
        int acc = 0, lo = 0, hi = 255;
        for (int i = 0; i < 256; i++) { acc += histogram[i]; if (acc > lowCut) { lo = i; break; } }
        acc = 0;
        for (int i = 0; i < 256; i++) { acc += histogram[i]; if (acc >= highCut) { hi = i; break; } }
        if (hi - lo < 16) return; // imagem quase uniforme: não amplificar ruído

        float min = lo / 255f, range = (hi - lo) / 255f;
        for (int i = 0; i < luma.Length; i++)
            luma[i] = Math.Clamp((luma[i] - min) / range, 0f, 1f);
    }

    private static void ApplyExifOrientation(Image image)
    {
        if (!image.PropertyIdList.Contains(ExifOrientation)) return;
        var prop = image.GetPropertyItem(ExifOrientation);
        if (prop?.Value is not { Length: >= 2 } value) return;
        var flip = BitConverter.ToUInt16(value, 0) switch
        {
            2 => RotateFlipType.RotateNoneFlipX,
            3 => RotateFlipType.Rotate180FlipNone,
            4 => RotateFlipType.Rotate180FlipX,
            5 => RotateFlipType.Rotate90FlipX,
            6 => RotateFlipType.Rotate90FlipNone,
            7 => RotateFlipType.Rotate270FlipX,
            8 => RotateFlipType.Rotate270FlipNone,
            _ => RotateFlipType.RotateNoneFlipNone,
        };
        if (flip != RotateFlipType.RotateNoneFlipNone) image.RotateFlip(flip);
    }
}
