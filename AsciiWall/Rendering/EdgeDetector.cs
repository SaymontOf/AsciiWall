namespace AsciiWall.Rendering;

/// <summary>
/// Detecta contornos da imagem e escolhe, para cada célula, um caractere alinhado com a borda
/// (<c>- | / \</c>). Baseado em Sobel sobre uma amostragem de 4x4 pontos por célula.
/// </summary>
internal static class EdgeDetector
{
    private const int Sub = 4;              // pontos amostrados por célula em cada eixo
    private const int MinEdgePoints = 4;    // de 16: abaixo disso a célula não é contorno
    private const float StrongestFraction = 0.08f; // só as ~8% bordas mais fortes da imagem contam

    // Índices de direção da LINHA (perpendicular ao gradiente).
    private static readonly char[] DirectionChars = ['-', '\\', '|', '/'];

    /// <summary>Retorna um caractere de contorno por célula, ou '\0' onde não há contorno.</summary>
    public static char[] Detect(Bitmap source, int cols, int rows, Size cell)
    {
        int w = cols * Sub, h = rows * Sub;
        var luma = ImageSampler.ToGrid(source, w, h, new SizeF(cols * cell.Width, rows * cell.Height)).Luma;
        var blurred = Blur3x3(luma, w, h);

        // Os pontos amostrados não são quadrados (a célula é ~2x mais alta que larga):
        // o gradiente precisa ser medido em pixels reais para a direção sair certa.
        float pxW = cell.Width / (float)Sub, pxH = cell.Height / (float)Sub;

        var magnitude = new float[w * h];
        var lineAngle = new byte[w * h];
        float max = 0;
        for (int y = 1; y < h - 1; y++)
        {
            for (int x = 1; x < w - 1; x++)
            {
                int i = y * w + x;
                float tl = blurred[i - w - 1], t = blurred[i - w], tr = blurred[i - w + 1];
                float l = blurred[i - 1], r = blurred[i + 1];
                float bl = blurred[i + w - 1], b = blurred[i + w], br = blurred[i + w + 1];
                float gx = (tr + 2 * r + br - tl - 2 * l - bl) / pxW;
                float gy = (bl + 2 * b + br - tl - 2 * t - tr) / pxH;
                float m = MathF.Sqrt(gx * gx + gy * gy);
                magnitude[i] = m;
                if (m > max) max = m;

                // Direção da linha = gradiente + 90°, dobrada em [0°, 180°).
                float deg = MathF.Atan2(gy, gx) * (180f / MathF.PI) + 90f;
                deg = ((deg % 180f) + 180f) % 180f;
                lineAngle[i] = (byte)(((int)((deg + 22.5f) / 45f)) & 3);
            }
        }

        var result = new char[cols * rows];
        if (max <= 0) return result;

        float threshold = Math.Max(Percentile(magnitude, max, 1f - StrongestFraction), max * 0.08f);
        Span<float> votes = stackalloc float[4];
        for (int cy = 0; cy < rows; cy++)
        {
            for (int cx = 0; cx < cols; cx++)
            {
                votes.Clear();
                int count = 0;
                for (int sy = 0; sy < Sub; sy++)
                {
                    int row = (cy * Sub + sy) * w + cx * Sub;
                    for (int sx = 0; sx < Sub; sx++)
                    {
                        float m = magnitude[row + sx];
                        if (m < threshold) continue;
                        votes[lineAngle[row + sx]] += m;
                        count++;
                    }
                }
                if (count < MinEdgePoints) continue;

                int best = 0;
                for (int k = 1; k < 4; k++) if (votes[k] > votes[best]) best = k;
                result[cy * cols + cx] = DirectionChars[best];
            }
        }
        return result;
    }

    private static float[] Blur3x3(float[] src, int w, int h)
    {
        var dst = new float[src.Length];
        for (int y = 0; y < h; y++)
        {
            int y0 = Math.Max(0, y - 1), y1 = Math.Min(h - 1, y + 1);
            for (int x = 0; x < w; x++)
            {
                int x0 = Math.Max(0, x - 1), x1 = Math.Min(w - 1, x + 1);
                // Kernel gaussiano 1-2-1.
                float sum =
                    src[y0 * w + x0] + 2 * src[y0 * w + x] + src[y0 * w + x1] +
                    2 * src[y * w + x0] + 4 * src[y * w + x] + 2 * src[y * w + x1] +
                    src[y1 * w + x0] + 2 * src[y1 * w + x] + src[y1 * w + x1];
                dst[y * w + x] = sum / 16f;
            }
        }
        return dst;
    }

    private static float Percentile(float[] values, float max, float p)
    {
        var histogram = new int[512];
        foreach (float v in values) histogram[Math.Min(511, (int)(v / max * 511))]++;
        int target = (int)(values.Length * p), acc = 0;
        for (int i = 0; i < histogram.Length; i++)
        {
            acc += histogram[i];
            if (acc >= target) return i / 511f * max;
        }
        return max;
    }
}
