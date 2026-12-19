using System.Text;
using AsciiWall.Native;

namespace AsciiWall.Engine;

/// <summary>Estado do mouse num quadro, em coordenadas de tela (pixels físicos).</summary>
internal readonly record struct MouseInput(Point Screen, bool Clicked, bool OverDesktop, double Time);

/// <summary>
/// Lê o mouse sem hooks: só posição (GetCursorPos) e estado do botão (GetAsyncKeyState).
/// Nada é capturado — cliques continuam indo para os ícones normalmente.
/// </summary>
internal sealed class MouseTracker
{
    private static readonly HashSet<string> DesktopRoots = new(StringComparer.Ordinal) { "Progman", "WorkerW" };

    private readonly StringBuilder _className = new(64);
    private bool _wasDown;

    // Diagnóstico: ASCIIWALL_FAKEMOUSE=x,y,raio faz um cursor simulado orbitar esse ponto e "clicar" a cada 1,5 s.
    private static readonly float[]? FakeOrbit = ParseFake(Environment.GetEnvironmentVariable("ASCIIWALL_FAKEMOUSE"));
    private int _fakeClicks;

    private static float[]? ParseFake(string? value)
    {
        var parts = value?.Split(',');
        if (parts is not { Length: 3 }) return null;
        return parts.Select(p => float.Parse(p, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
    }

    public MouseInput Sample(double time)
    {
        if (FakeOrbit is { } o)
        {
            var fake = new Point((int)(o[0] + MathF.Cos((float)time * 1.3f) * o[2]),
                                 (int)(o[1] + MathF.Sin((float)time * 1.9f) * o[2] * 0.6f));
            int clicks = (int)(time / 1.5);
            bool click = clicks != _fakeClicks;
            _fakeClicks = clicks;
            return new MouseInput(fake, click, true, time);
        }

        Win32.GetCursorPos(out var pt);

        bool down = (Win32.GetAsyncKeyState(Win32.VK_LBUTTON) & 0x8000) != 0;
        bool pressed = down && !_wasDown;
        _wasDown = down;

        return new MouseInput(new Point(pt.X, pt.Y), pressed, IsDesktopAt(pt), time);
    }

    /// <summary>O cursor está sobre a área de trabalho (e não sobre a janela de algum app)?</summary>
    private bool IsDesktopAt(POINT pt)
    {
        nint hwnd = Win32.WindowFromPoint(pt);
        if (hwnd == 0) return false;
        nint root = Win32.GetAncestor(hwnd, Win32.GA_ROOT);
        _className.Clear();
        Win32.GetClassName(root == 0 ? hwnd : root, _className, _className.Capacity);
        return DesktopRoots.Contains(_className.ToString());
    }
}
