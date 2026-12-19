using System.Text;
using AsciiWall.Native;

namespace AsciiWall.Desktop;

/// <summary>
/// Encontra o ponto da árvore de janelas do Explorer onde o wallpaper deve morar
/// (atrás dos ícones, na frente da imagem estática) e anexa nossas janelas ali.
///
/// Windows 11 24H2+: SHELLDLL_DefView (ícones) e WorkerW (imagem) são FILHOS do Progman.
///   Nossa janela vira filha do Progman, posicionada logo abaixo do DefView no Z-order.
/// Versões anteriores: o WorkerW é uma janela de topo, irmã da que contém o DefView.
///   Nossa janela vira filha desse WorkerW.
/// </summary>
internal sealed class DesktopHost
{
    public nint Progman { get; }
    public nint Parent { get; }
    public nint InsertAfter { get; }
    public nint WorkerW { get; }
    public bool IsRaisedDesktop { get; }

    private DesktopHost(nint progman, nint parent, nint insertAfter, nint workerW, bool raised)
    {
        Progman = progman;
        Parent = parent;
        InsertAfter = insertAfter;
        WorkerW = workerW;
        IsRaisedDesktop = raised;
    }

    public static DesktopHost Find()
    {
        nint progman = Win32.FindWindow("Progman", null);
        if (progman == 0)
            throw new InvalidOperationException("Janela Progman não encontrada. O Explorer está em execução?");

        // Mensagem não documentada que pede ao Explorer para criar o WorkerW por trás dos ícones.
        // Só (0xD, 1): a variante com lParam 0 libera a camada e o Explorer a destrói em seguida.
        Win32.SendMessageTimeout(progman, 0x052C, 0xD, 0x1, Win32.SMTO_NORMAL, 1000, out _);

        for (int attempt = 0; attempt < 20; attempt++)
        {
            // 24H2+: DefView é filho direto do Progman.
            nint defView = Win32.FindWindowEx(progman, 0, "SHELLDLL_DefView", null);
            if (defView != 0)
            {
                nint workerW = Win32.FindWindowEx(progman, 0, "WorkerW", null);
                return new DesktopHost(progman, progman, defView, workerW, raised: true);
            }

            // Legado: procurar a janela de topo que contém o DefView; o WorkerW vem logo depois dela.
            nint legacyWorker = 0;
            Win32.EnumWindows((top, _) =>
            {
                if (Win32.FindWindowEx(top, 0, "SHELLDLL_DefView", null) != 0)
                    legacyWorker = Win32.FindWindowEx(0, top, "WorkerW", null);
                return true;
            }, 0);

            if (legacyWorker != 0)
                return new DesktopHost(progman, legacyWorker, 0, legacyWorker, raised: false);

            Thread.Sleep(100);
        }

        throw new InvalidOperationException("Não foi possível localizar a camada do papel de parede (WorkerW/DefView).");
    }

    public void Attach(nint hwnd, Rectangle screenBounds)
    {
        long ex = Win32.GetWindowLongPtr(hwnd, Win32.GWL_EXSTYLE);
        ex |= Win32.WS_EX_TOOLWINDOW | Win32.WS_EX_NOACTIVATE;
        ex &= ~Win32.WS_EX_APPWINDOW;
        Win32.SetWindowLongPtr(hwnd, Win32.GWL_EXSTYLE, (nint)ex);

        // WS_POPUP -> WS_CHILD antes do SetParent.
        long style = Win32.GetWindowLongPtr(hwnd, Win32.GWL_STYLE);
        style &= ~(Win32.WS_POPUP | Win32.WS_CAPTION | Win32.WS_THICKFRAME);
        style |= Win32.WS_CHILD | Win32.WS_VISIBLE;
        Win32.SetWindowLongPtr(hwnd, Win32.GWL_STYLE, (nint)style);

        if (Win32.SetParent(hwnd, Parent) == 0)
            throw new InvalidOperationException($"SetParent falhou (erro {System.Runtime.InteropServices.Marshal.GetLastWin32Error()}).");

        // Layered + alfa 255 DEPOIS de virar filha. Testado no Windows 11 24H2+: aplicado antes do
        // SetParent, o DWM nunca compõe a janela dentro do Progman (fica invisível mesmo no topo).
        MakeLayered(hwnd);

        var origin = new POINT(screenBounds.X, screenBounds.Y);
        Win32.ScreenToClient(Parent, ref origin);

        uint flags = Win32.SWP_NOACTIVATE | Win32.SWP_SHOWWINDOW | Win32.SWP_FRAMECHANGED;
        if (InsertAfter == 0) flags |= Win32.SWP_NOZORDER;
        Win32.SetWindowPos(hwnd, InsertAfter, origin.X, origin.Y, screenBounds.Width, screenBounds.Height, flags);

        // Garante que a imagem estática fique abaixo de TODAS as nossas janelas. O WorkerW cobre
        // a área de todos os monitores: colocá-lo só abaixo da janela recém-anexada o deixava
        // entre as janelas de monitores diferentes, escondendo os monitores anexados antes.
        if (IsRaisedDesktop && WorkerW != 0)
            Win32.SetWindowPos(WorkerW, 1 /* HWND_BOTTOM */, 0, 0, 0, 0, Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE);

        Log.Info($"Janela anexada ({(IsRaisedDesktop ? "24H2+" : "legado")}) em {screenBounds}.");
    }

    private static void MakeLayered(nint hwnd)
    {
        long ex = Win32.GetWindowLongPtr(hwnd, Win32.GWL_EXSTYLE) | Win32.WS_EX_LAYERED;
        Win32.SetWindowLongPtr(hwnd, Win32.GWL_EXSTYLE, (nint)ex);
        Win32.SetLayeredWindowAttributes(hwnd, 0, 255, Win32.LWA_ALPHA);
    }

    /// <summary>Força o Explorer a redesenhar o papel de parede original depois que saímos.</summary>
    public void RestoreWallpaper()
    {
        // No 24H2+ NÃO se pode chamar RedrawWindow no Progman: isso destrói a camada do wallpaper
        // e deixa a tela preta. Ao remover nossa janela, o WorkerW por baixo volta a aparecer sozinho.
        if (IsRaisedDesktop) return;

        // No modo legado o WorkerW guarda o último quadro; reaplicar o wallpaper o limpa.
        var path = new StringBuilder(1024);
        if (Win32.SystemParametersInfoGet(Win32.SPI_GETDESKWALLPAPER, (uint)path.Capacity, path, 0))
            Win32.SystemParametersInfoSet(Win32.SPI_SETDESKWALLPAPER, 0, path.ToString(), Win32.SPIF_SENDCHANGE);
    }
}
