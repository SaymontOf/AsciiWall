using System.Globalization;
using AsciiWall.Audio;
using AsciiWall.Monitoring;
using AsciiWall.Rendering;

namespace AsciiWall.Widgets;

/// <summary>
/// Desenha os widgets (relógio e monitor de hardware) por cima do efeito, já depois da reação ao
/// mouse, para ficarem sempre nítidos. Posição em cantos da área útil (sem a barra de tarefas).
/// </summary>
internal static class WidgetLayer
{
    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");
    private const int MarginX = 4, MarginY = 2;
    /// <summary>Largura mínima comum: todos os widgets usam a largura do mais largo (pelo menos esta).</summary>
    private const int BaseWidth = 58;

    /// <summary>Desenha os widgets ativos e devolve as áreas (em células) que devem ser escurecidas.</summary>
    public static List<Rectangle> Draw(AsciiCanvas canvas, Rectangle safe, Settings s, HardwareSnapshot? hw, DateTime now, uint accent,
        NowPlaying? playing = null, AudioFrame? audio = null)
    {
        var areas = new List<Rectangle>();
        if (safe.Width < 10 || safe.Height < 5) return areas;

        // Todos os widgets com a mesma largura: a do mais largo (o relógio grande pode passar da base).
        // A base não depende de o "Tocando agora" estar visível, para nada mudar de tamanho quando a música para.
        var clock = s.ClockEnabled ? new ClockLayout(canvas, safe, s, now, accent) : null;
        int width = Math.Min(Math.Max(BaseWidth, clock?.Width ?? 0), Math.Max(BaseWidth, safe.Width - 2 * MarginX));

        var widgets = new List<(string Pos, Size Size, Action<int, int> Paint)>();
        if (clock is not null)
        {
            clock.Width = width;
            widgets.Add((s.ClockPosition, clock.Size, clock.Paint));
        }
        if (s.HardwareEnabled)
        {
            var lines = HardwareLines(hw, accent, width);
            widgets.Add((s.HardwarePosition, new Size(width, lines.Count + 2),
                (x, y) => PaintPanel(canvas, x, y, lines, accent, width)));
        }

        if (s.NowPlayingEnabled && playing is not null)
        {
            var np = playing;
            var frame = audio ?? AudioFrame.Silent;
            widgets.Add((s.NowPlayingPosition, new Size(width, NowPlayingHeight),
                (x, y) => PaintNowPlaying(canvas, x, y, np, frame, accent, width)));
        }

        // Widgets no mesmo canto são empilhados, o primeiro encostado na borda.
        var used = new Dictionary<string, int>();
        foreach (var (pos, size, paint) in widgets)
        {
            bool right = pos.EndsWith("right", StringComparison.Ordinal);
            bool bottom = pos.StartsWith("bottom", StringComparison.Ordinal);
            int offset = used.GetValueOrDefault(pos);
            int x = right ? safe.Right - MarginX - size.Width : safe.Left + MarginX;
            int y = bottom ? safe.Bottom - MarginY - size.Height - offset : safe.Top + MarginY + offset;
            used[pos] = offset + size.Height + 3;
            if (x < safe.Left || y < safe.Top || y + size.Height > safe.Bottom) continue; // não cabe
            areas.Add(new Rectangle(x, y, size.Width, size.Height));
            paint(x, y);
        }
        return areas;
    }

    /// <summary>
    /// Escurece os pixels sob um widget, com borda suave e cantos arredondados, para o texto se
    /// destacar sobre qualquer animação.
    /// </summary>
    public static unsafe void Darken(uint* bits, int width, int height, Rectangle cells, Size cell)
    {
        // Área interna (escura) = widget + respiro; depois uma faixa de transição.
        var inner = Rectangle.FromLTRB((cells.Left - 2) * cell.Width, (cells.Top - 1) * cell.Height,
            (cells.Right + 2) * cell.Width, (cells.Bottom + 1) * cell.Height);
        float feather = cell.Height * 2.5f;
        int x0 = Math.Max(0, (int)(inner.Left - feather)), x1 = Math.Min(width, (int)(inner.Right + feather));
        int y0 = Math.Max(0, (int)(inner.Top - feather)), y1 = Math.Min(height, (int)(inner.Bottom + feather));
        const float Floor = 0.10f;
        for (int y = y0; y < y1; y++)
        {
            float dy = Math.Max(0, Math.Max(inner.Top - y, y - inner.Bottom + 1));
            uint* row = bits + (long)y * width;
            for (int x = x0; x < x1; x++)
            {
                float dx = Math.Max(0, Math.Max(inner.Left - x, x - inner.Right + 1));
                float d = MathF.Sqrt(dx * dx + dy * dy) / feather;
                if (d >= 1f) continue;
                float s = d * d * (3 - 2 * d); // smoothstep
                int f = (int)((Floor + (1 - Floor) * s) * 256);
                uint p = row[x];
                row[x] = 0xFF000000
                    | (uint)((((int)(p >> 16) & 0xFF) * f >> 8) << 16)
                    | (uint)((((int)(p >> 8) & 0xFF) * f >> 8) << 8)
                    | (uint)(((int)p & 0xFF) * f >> 8);
            }
        }
    }
    private static void Text(AsciiCanvas canvas, int x, int y, string text, uint color)
    {
        for (int i = 0; i < text.Length; i++) canvas.Set(x + i, y, text[i], color);
    }

    // ───────────────────────── Relógio ─────────────────────────

    private sealed class ClockLayout
    {
        private readonly AsciiCanvas _canvas;
        private readonly string _digits, _date;
        private readonly int _scale, _digitCols, _digitRows;
        private readonly uint _accent;
        /// <summary>Largura ocupada; começa na natural e pode ser alargada para acompanhar os outros widgets.</summary>
        public int Width { get; set; }
        public Size Size => new(Width, _digitRows + 2);

        public ClockLayout(AsciiCanvas canvas, Rectangle safe, Settings s, DateTime now, uint accent)
        {
            _canvas = canvas;
            _accent = accent;
            bool colon = now.Millisecond < 500 || s.ClockSeconds; // pisca quando não mostra os segundos
            string sep = colon ? ":" : " ";
            _digits = s.ClockSeconds ? $"{now:HH}{sep}{now:mm}{sep}{now:ss}" : $"{now:HH}{sep}{now:mm}";
            string date = now.ToString("dddd, d 'de' MMMM", PtBr);
            _date = date.Length > 0 ? char.ToUpper(date[0], PtBr) + date[1..] : date;

            // Escala automática: o relógio ocupa uma fração parecida da tela em qualquer resolução.
            int basePixels = BigFont.Measure("00:00");
            float fraction = s.ClockSize switch { "small" => 0.14f, "large" => 0.32f, _ => 0.22f };
            _scale = Math.Clamp((int)MathF.Round(safe.Width * fraction / basePixels), 1, 8);
            _digitCols = BigFont.Measure(_digits) * _scale;
            _digitRows = (BigFont.Height * _scale + 1) / 2;
            Width = Math.Max(_digitCols, _date.Length);
        }

        public void Paint(int x, int y)
        {
            int dx = x + (Size.Width - _digitCols) / 2;
            uint top = ColorUtil.Lerp(_accent, 0xFFFFFF, 0.6f);
            for (int cy = 0; cy < _digitRows; cy++)
            {
                uint color = ColorUtil.Lerp(top, _accent, cy / (float)Math.Max(1, _digitRows - 1));
                for (int cx = 0; cx < _digitCols; cx++)
                {
                    bool t = Pixel(cx, cy * 2), b = Pixel(cx, cy * 2 + 1);
                    if (!t && !b) continue;
                    _canvas.Set(dx + cx, y + cy, t && b ? '█' : t ? '▀' : '▄', color);
                }
            }
            Text(_canvas, x + (Size.Width - _date.Length) / 2, y + _digitRows + 1, _date, ColorUtil.Scale(_accent, 0.8f));
        }

        /// <summary>Pixel na grade ampliada: (px, py) em pixels de meia célula.</summary>
        private bool Pixel(int px, int py)
        {
            int fx = px / _scale, fy = py / _scale;
            foreach (char c in _digits)
            {
                int w = BigFont.Width(c);
                if (fx < w) return BigFont.Pixel(c, fx, fy);
                fx -= w + 1;
                if (fx < 0) return false; // espaço entre caracteres
            }
            return false;
        }
    }

    // ───────────────────────── Tocando agora ─────────────────────────

    private const int NowPlayingHeight = 12;
    private const int CoverCols = NowPlayingMonitor.CoverSize, CoverRows = NowPlayingMonitor.CoverSize / 2;

    private static void PaintNowPlaying(AsciiCanvas canvas, int x, int y, NowPlaying np, AudioFrame audio, uint accent, int width)
    {
        int w = width;
        uint frame = ColorUtil.Scale(accent, 0.5f);
        uint bright = ColorUtil.Lerp(accent, 0xFFFFFF, 0.7f);
        uint value = 0xE8E8E8;
        uint dim = ColorUtil.Scale(accent, 0.6f);

        // Moldura com o título e o app de origem.
        string title = $" TOCANDO AGORA · {np.Source} ";
        if (title.Length > w - 4) title = title[..(w - 4)];
        canvas.Set(x, y, '╭', frame);
        canvas.Set(x + 1, y, '─', frame);
        Text(canvas, x + 2, y, title, ColorUtil.Lerp(accent, 0xFFFFFF, 0.4f));
        for (int i = x + 2 + title.Length; i < x + w - 1; i++) canvas.Set(i, y, '─', frame);
        canvas.Set(x + w - 1, y, '╮', frame);
        for (int r = 1; r < NowPlayingHeight - 1; r++)
        {
            canvas.Set(x, y + r, '│', frame);
            canvas.Set(x + w - 1, y + r, '│', frame);
        }
        int bottom = y + NowPlayingHeight - 1;
        canvas.Set(x, bottom, '╰', frame);
        for (int i = x + 1; i < x + w - 1; i++) canvas.Set(i, bottom, '─', frame);
        canvas.Set(x + w - 1, bottom, '╯', frame);

        // Capa: cada célula leva dois pixels (▀ com a cor de cima na frente e a de baixo no fundo).
        int cx0 = x + 2, cy0 = y + 1;
        if (np.Cover is { } cover)
        {
            for (int r = 0; r < CoverRows; r++)
            {
                for (int c = 0; c < CoverCols; c++)
                {
                    canvas.Set(cx0 + c, cy0 + r, '▀', cover[(r * 2) * CoverCols + c]);
                    canvas.SetBackground(cx0 + c, cy0 + r, cover[(r * 2 + 1) * CoverCols + c]);
                }
            }
        }
        else
        {
            for (int r = 0; r < CoverRows; r++)
                for (int c = 0; c < CoverCols; c++)
                    canvas.Set(cx0 + c, cy0 + r, '░', ColorUtil.Scale(accent, 0.25f));
            canvas.Set(cx0 + CoverCols / 2, cy0 + CoverRows / 2, '♪', bright);
        }

        // Textos à direita da capa.
        int tx = cx0 + CoverCols + 2, tw = x + w - 2 - tx;
        Text(canvas, tx, y + 2, Marquee(np.Title, tw), bright);
        Text(canvas, tx, y + 3, Marquee(np.Artist, tw), value);
        if (np.Album.Length > 0 && np.Album != np.Title) Text(canvas, tx, y + 4, Marquee(np.Album, tw), dim);

        // Estado e progresso: ► 1:23 ━━━━━━──── 3:45
        int py = y + 6;
        if (np.Playing) canvas.Set(tx, py, '►', bright);
        else { canvas.Set(tx, py, '▌', dim); canvas.Set(tx + 1, py, '▌', dim); }
        if (np.Duration > TimeSpan.FromSeconds(1))
        {
            var pos = np.CurrentPosition;
            string a = Clock(pos), b = Clock(np.Duration);
            Text(canvas, tx + 3, py, a, value);
            int barX = tx + 3 + a.Length + 1, barW = tw - (3 + a.Length + 1) - (b.Length + 1);
            int filled = (int)MathF.Round(barW * 8 * (float)Math.Clamp(pos / np.Duration, 0, 1));
            for (int i = 0; i < barW; i++)
            {
                int eighths = Math.Clamp(filled - i * 8, 0, 8);
                canvas.Set(barX + i, py, (char)(GlyphAtlas.BarBase + (eighths == 0 ? 8 : eighths)),
                    eighths == 0 ? ColorUtil.Scale(accent, 0.2f) : accent); // trilho apagado no que falta tocar
            }
            Text(canvas, barX + barW + 1, py, b, dim);
        }
        else
        {
            Text(canvas, tx + 3, py, np.Playing ? "tocando" : "pausado", dim);
        }

        // Mini-espectro: 4 linhas, resolução de 1/8 de célula (32 níveis por barra).
        const int SpecRows = 4;
        int sy0 = y + 7;
        for (int i = 0; i < tw; i++)
        {
            float pos = i * (AudioFrame.BandCount - 1f) / Math.Max(1, tw - 1);
            int b = (int)pos;
            float v = audio.Bands[b] + (audio.Bands[Math.Min(b + 1, AudioFrame.BandCount - 1)] - audio.Bands[b]) * (pos - b);
            int level = (int)MathF.Round(MathF.Pow(v, 1.3f) * SpecRows * 8);
            for (int r = 0; r < SpecRows; r++)
            {
                int inCell = Math.Clamp(level - r * 8, 0, 8);
                int row = sy0 + SpecRows - 1 - r;
                if (inCell == 0)
                {
                    if (r == 0) canvas.Set(tx + i, row, '▁', ColorUtil.Scale(accent, 0.25f)); // linha de base
                    continue;
                }
                uint color = ColorUtil.Lerp(ColorUtil.Scale(accent, 0.6f), bright, r / (SpecRows - 1f));
                canvas.Set(tx + i, row, (char)('\u2580' + inCell), color);
            }
        }
    }

    /// <summary>Texto que cabe em <paramref name="width"/>; se não couber, rola devagar como um letreiro.</summary>
    private static string Marquee(string text, int width)
    {
        if (text.Length <= width) return text;
        string loop = text + "   •   ";
        int offset = (int)(Environment.TickCount64 / 300 % loop.Length);
        return (loop + loop).Substring(offset, width);
    }

    private static string Clock(TimeSpan t) => t.TotalHours >= 1
        ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}"
        : $"{(int)t.TotalMinutes}:{t.Seconds:00}";

    // ───────────────────── Monitor de hardware ─────────────────────

    private readonly record struct Segment(string Text, uint Color);

    private static List<List<Segment>> HardwareLines(HardwareSnapshot? hw, uint accent, int width)
    {
        uint label = ColorUtil.Lerp(accent, 0xFFFFFF, 0.25f);
        uint value = 0xE8E8E8;
        uint dim = ColorUtil.Scale(accent, 0.55f);
        var lines = new List<List<Segment>>();
        int barWidth = Math.Max(8, width - 4 - 6 - 7 - 14);

        if (hw is null)
        {
            lines.Add([new("lendo sensores...", dim)]);
            return lines;
        }

        List<Segment> Meter(string name, float pct, string extra, uint extraColor) =>
        [
            new(name.PadRight(6), label),
            .. Bar(pct, accent, barWidth),
            new($" {pct,3:0}%  ", value),
            new(extra, extraColor),
        ];

        lines.Add([.. Meter("CPU", hw.Cpu, "", value), .. TempAndSpark(hw.CpuTemp, hw.CpuHistory, accent)]);
        lines.Add(Meter("RAM", hw.Ram, $"{Gb(hw.RamUsed)}/{Gb(hw.RamTotal)} GB", dim));
        if (hw.HasGpu)
        {
            lines.Add([.. Meter("GPU", hw.Gpu, "", value), .. TempAndSpark(hw.GpuTemp, hw.GpuHistory, accent)]);
            if (hw.VramTotal > 0)
                lines.Add(Meter("VRAM", 100f * hw.VramUsed / hw.VramTotal, $"{Gb(hw.VramUsed)}/{Gb(hw.VramTotal)} GB", dim));
        }
        lines.Add(Meter("DISCO", hw.Disk, Rate(hw.DiskBytesPerSec), dim));
        lines.Add(
        [
            new("REDE  ", label),
            new("↓ ", accent), new(Rate(hw.NetDownPerSec).PadRight(10), value),
            new("↑ ", accent), new(Rate(hw.NetUpPerSec).PadRight(10), value),
            .. Spark(hw.NetHistory, accent, Math.Max(4, width - 4 - 30)),
        ]);
        var up = hw.Uptime;
        lines.Add([new("LIGADO ", label), new(up.TotalDays >= 1 ? $"{(int)up.TotalDays}d {up.Hours:00}h {up.Minutes:00}m" : $"{up.Hours}h {up.Minutes:00}m", dim)]);
        return lines;
    }

    private static void PaintPanel(AsciiCanvas canvas, int x, int y, List<List<Segment>> lines, uint accent, int width)
    {
        uint frame = ColorUtil.Scale(accent, 0.5f);
        int w = width;
        const string title = " SISTEMA ";
        canvas.Set(x, y, '╭', frame);
        canvas.Set(x + 1, y, '─', frame);
        Text(canvas, x + 2, y, title, ColorUtil.Lerp(accent, 0xFFFFFF, 0.4f));
        for (int i = x + 2 + title.Length; i < x + w - 1; i++) canvas.Set(i, y, '─', frame);
        canvas.Set(x + w - 1, y, '╮', frame);

        for (int l = 0; l < lines.Count; l++)
        {
            int row = y + 1 + l;
            canvas.Set(x, row, '│', frame);
            canvas.Set(x + w - 1, row, '│', frame);
            int cx = x + 2;
            foreach (var seg in lines[l])
            {
                for (int i = 0; i < seg.Text.Length && cx < x + w - 2; i++, cx++)
                    canvas.Set(cx, row, seg.Text[i], seg.Color);
            }
        }

        int last = y + lines.Count + 1;
        canvas.Set(x, last, '╰', frame);
        for (int i = x + 1; i < x + w - 1; i++) canvas.Set(i, last, '─', frame);
        canvas.Set(x + w - 1, last, '╯', frame);
    }

    /// <summary>Barra com resolução de 1/8 de célula, desenhada com os glifos de barra do atlas.</summary>
    private static IEnumerable<Segment> Bar(float pct, uint accent, int width = 16)
    {
        int eighthsTotal = (int)MathF.Round(Math.Clamp(pct / 100f, 0f, 1f) * width * 8);
        if (pct > 0 && eighthsTotal == 0) eighthsTotal = 1; // algo acima de zero sempre aparece
        int full = eighthsTotal / 8, rest = eighthsTotal % 8;
        var on = new System.Text.StringBuilder(width);
        on.Append((char)(GlyphAtlas.BarBase + 8), full);
        if (rest > 0) on.Append((char)(GlyphAtlas.BarBase + rest));
        yield return new(on.ToString(), LevelColor(pct, accent));
        yield return new(new string((char)(GlyphAtlas.BarBase + 8), width - on.Length), ColorUtil.Scale(accent, 0.2f));
    }
    /// <summary>Mini-gráfico do histórico recente (▁..█), uma célula por segundo.</summary>
    private static IEnumerable<Segment> Spark(float[] history, uint accent, int width = 14)
    {
        int start = Math.Max(0, history.Length - width);
        var chars = new char[width];
        Array.Fill(chars, ' ');
        for (int i = start; i < history.Length; i++)
        {
            int level = Math.Clamp((int)MathF.Round(history[i] * 7), 0, 7);
            chars[width - (history.Length - i)] = (char)('\u2581' + level);
        }
        yield return new(new string(chars), ColorUtil.Scale(accent, 0.8f));
    }

    /// <summary>Temperatura (quando disponível) seguida do mini-gráfico, no espaço de 14 colunas.</summary>
    private static IEnumerable<Segment> TempAndSpark(float? temp, float[] history, uint accent)
    {
        if (temp is not { } c) return Spark(history, accent);
        // Normal até 70 °C, âmbar até 85 °C, vermelho acima.
        uint color = c < 70 ? 0xE8E8E8 : c < 85 ? ColorUtil.Lerp(0xE8E8E8, 0xFFB000, (c - 70) / 15f) : 0xFF3B3B;
        return [new($"{c,3:0}°C  ", color), .. Spark(history, accent, 8)];
    }

    /// <summary>Cor de destaque até 60%, âmbar perto de 80%, vermelho quando quase no limite.</summary>
    private static uint LevelColor(float pct, uint accent)
    {
        if (pct < 60) return accent;
        if (pct < 85) return ColorUtil.Lerp(accent, 0xFFB000, (pct - 60) / 25f);
        return ColorUtil.Lerp(0xFFB000, 0xFF3B3B, Math.Clamp((pct - 85) / 15f, 0f, 1f));
    }

    private static string Gb(ulong bytes) => (bytes / 1073741824.0).ToString("0.0", PtBr);

    private static string Rate(double bytesPerSec) => bytesPerSec >= 1_000_000
        ? (bytesPerSec / 1_000_000).ToString("0.0", PtBr) + " MB/s"
        : (bytesPerSec / 1000).ToString("0", PtBr) + " KB/s";
}
