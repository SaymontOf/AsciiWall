using AsciiWall.Native;

namespace AsciiWall.Desktop;

/// <summary>Janela nativa crua: só existe para receber os pixels via BitBlt.</summary>
internal sealed class WallpaperWindow : NativeWindow
{
    private const int WM_PAINT = 0x000F;
    private const int WM_ERASEBKGND = 0x0014;
    private const int WM_MOUSEACTIVATE = 0x0021;
    private const int MA_NOACTIVATE = 3;

    /// <summary>Sinaliza ao thread de render que a janela foi invalidada e precisa de um novo blit.</summary>
    public volatile bool NeedsBlit = true;

    public nint Hwnd { get; }

    public WallpaperWindow(Rectangle bounds)
    {
        CreateHandle(new CreateParams
        {
            Caption = "AsciiWall",
            X = bounds.X,
            Y = bounds.Y,
            Width = bounds.Width,
            Height = bounds.Height,
            Style = unchecked((int)Win32.WS_POPUP),
            ExStyle = (int)(Win32.WS_EX_TOOLWINDOW | Win32.WS_EX_NOACTIVATE),
        });
        Hwnd = Handle;
    }

    protected override void WndProc(ref Message m)
    {
        switch (m.Msg)
        {
            case WM_ERASEBKGND:
                m.Result = 1;
                return;
            case WM_PAINT:
                Win32.ValidateRect(m.HWnd, 0);
                NeedsBlit = true;
                m.Result = 0;
                return;
            case WM_MOUSEACTIVATE:
                m.Result = MA_NOACTIVATE;
                return;
        }
        base.WndProc(ref m);
    }
}
