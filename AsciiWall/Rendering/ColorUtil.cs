using System.Globalization;

namespace AsciiWall.Rendering;

/// <summary>Cores no formato 0x00RRGGBB (o mesmo do DIB 32bpp).</summary>
internal static class ColorUtil
{
    public static uint Rgb(int r, int g, int b) => (uint)((Clamp(r) << 16) | (Clamp(g) << 8) | Clamp(b));

    public static int R(uint c) => (int)(c >> 16) & 0xFF;
    public static int G(uint c) => (int)(c >> 8) & 0xFF;
    public static int B(uint c) => (int)c & 0xFF;

    public static uint Scale(uint c, float f) => Rgb((int)(R(c) * f), (int)(G(c) * f), (int)(B(c) * f));

    public static uint Lerp(uint a, uint b, float t) => Rgb(
        (int)(R(a) + (R(b) - R(a)) * t),
        (int)(G(a) + (G(b) - G(a)) * t),
        (int)(B(a) + (B(b) - B(a)) * t));

    public static uint Parse(string? hex, uint fallback)
    {
        if (string.IsNullOrWhiteSpace(hex)) return fallback;
        var s = hex.Trim().TrimStart('#');
        return s.Length == 6 && uint.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var v) ? v : fallback;
    }

    public static uint FromHsv(float h, float s, float v)
    {
        h -= MathF.Floor(h);
        float c = v * s;
        float x = c * (1 - MathF.Abs(h * 6 % 2 - 1));
        float m = v - c;
        (float r, float g, float b) = (int)(h * 6) switch
        {
            0 => (c, x, 0f),
            1 => (x, c, 0f),
            2 => (0f, c, x),
            3 => (0f, x, c),
            4 => (x, 0f, c),
            _ => (c, 0f, x),
        };
        return Rgb((int)((r + m) * 255), (int)((g + m) * 255), (int)((b + m) * 255));
    }

    public static float Hue(uint c)
    {
        float r = R(c) / 255f, g = G(c) / 255f, b = B(c) / 255f;
        float max = MathF.Max(r, MathF.Max(g, b)), min = MathF.Min(r, MathF.Min(g, b));
        float d = max - min;
        if (d < 1e-5f) return 0;
        float h = max == r ? (g - b) / d % 6 : max == g ? (b - r) / d + 2 : (r - g) / d + 4;
        h /= 6;
        return h < 0 ? h + 1 : h;
    }

    private static int Clamp(int v) => v < 0 ? 0 : v > 255 ? 255 : v;
}
