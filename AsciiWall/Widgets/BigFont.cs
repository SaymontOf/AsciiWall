namespace AsciiWall.Widgets;

/// <summary>
/// Fonte de 5x7 pixels para o relógio. Cada pixel vira meia célula (▀ ▄ █): como a célula tem
/// proporção ~1:2, meia célula fica quadrada.
/// </summary>
internal static class BigFont
{
    public const int Height = 7;

    private static readonly Dictionary<char, string[]> Glyphs = new()
    {
        ['0'] = [".###.", "#...#", "#..##", "#.#.#", "##..#", "#...#", ".###."],
        ['1'] = ["..#..", ".##..", "..#..", "..#..", "..#..", "..#..", ".###."],
        ['2'] = [".###.", "#...#", "....#", "...#.", "..#..", ".#...", "#####"],
        ['3'] = [".###.", "#...#", "....#", "..##.", "....#", "#...#", ".###."],
        ['4'] = ["...#.", "..##.", ".#.#.", "#..#.", "#####", "...#.", "...#."],
        ['5'] = ["#####", "#....", "####.", "....#", "....#", "#...#", ".###."],
        ['6'] = ["..##.", ".#...", "#....", "####.", "#...#", "#...#", ".###."],
        ['7'] = ["#####", "....#", "...#.", "..#..", ".#...", ".#...", ".#..."],
        ['8'] = [".###.", "#...#", "#...#", ".###.", "#...#", "#...#", ".###."],
        ['9'] = [".###.", "#...#", "#...#", ".####", "....#", "...#.", ".##.."],
        [':'] = [".", ".", "#", ".", "#", ".", "."],
        [' '] = [".", ".", ".", ".", ".", ".", "."],
    };

    public static int Width(char c) => Glyphs.TryGetValue(c, out var g) ? g[0].Length : 0;

    /// <summary>Largura total do texto em pixels, com 1 pixel entre caracteres.</summary>
    public static int Measure(string text)
    {
        int w = 0;
        foreach (char c in text) w += Width(c) + 1;
        return Math.Max(0, w - 1);
    }

    public static bool Pixel(char c, int x, int y)
    {
        if (!Glyphs.TryGetValue(c, out var g) || (uint)y >= Height || (uint)x >= (uint)g[0].Length) return false;
        return g[y][x] == '#';
    }
}
