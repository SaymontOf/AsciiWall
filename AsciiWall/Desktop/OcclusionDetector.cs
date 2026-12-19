using System.Runtime.InteropServices;
using System.Text;
using AsciiWall.Native;

namespace AsciiWall.Desktop;

/// <summary>Descobre quais monitores estão cobertos (app em tela cheia ou janela maximizada).</summary>
internal static class OcclusionDetector
{
    private static readonly HashSet<string> ShellClasses = new(StringComparer.Ordinal)
    {
        "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "SHELLDLL_DefView",
        "Windows.UI.Core.CoreWindow", "XamlExplorerHostIslandWindow",
    };

    private static readonly uint OwnPid = (uint)Environment.ProcessId;

    public static List<Rectangle> GetCoveredMonitors()
    {
        var covered = new List<Rectangle>();

        // Janela em primeiro plano ocupando o monitor inteiro (jogos, vídeos em tela cheia).
        nint fg = Win32.GetForegroundWindow();
        if (fg != 0 && IsCandidate(fg) && Win32.GetWindowRect(fg, out var wr) && MonitorRect(fg) is Rectangle fgMon)
        {
            if (wr.ToRectangle().Contains(fgMon))
                covered.Add(fgMon);
        }

        // Qualquer janela maximizada visível esconde o wallpaper daquele monitor.
        Win32.EnumWindows((h, _) =>
        {
            if (Win32.IsZoomed(h) && IsCandidate(h) && MonitorRect(h) is Rectangle mon && !covered.Contains(mon))
                covered.Add(mon);
            return true;
        }, 0);

        return covered;
    }

    private static bool IsCandidate(nint h)
    {
        if (!Win32.IsWindowVisible(h) || Win32.IsIconic(h)) return false;

        // Janelas "cloaked" (apps UWP suspensos, outras áreas de trabalho virtuais) não contam.
        if (Win32.DwmGetWindowAttribute(h, Win32.DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
            return false;

        Win32.GetWindowThreadProcessId(h, out uint pid);
        if (pid == OwnPid) return false;

        var cls = new StringBuilder(256);
        Win32.GetClassName(h, cls, cls.Capacity);
        return !ShellClasses.Contains(cls.ToString());
    }

    private static Rectangle? MonitorRect(nint h)
    {
        nint mon = Win32.MonitorFromWindow(h, Win32.MONITOR_DEFAULTTONEAREST);
        var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        return Win32.GetMonitorInfo(mon, ref info) ? info.rcMonitor.ToRectangle() : null;
    }
}
