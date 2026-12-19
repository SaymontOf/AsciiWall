using AsciiWall.Native;

namespace AsciiWall.Desktop;

/// <summary>Janela oculta que avisa quando o Explorer reinicia (mensagem "TaskbarCreated").</summary>
internal sealed class ShellWatcher : NativeWindow
{
    private readonly uint _taskbarCreated = Win32.RegisterWindowMessage("TaskbarCreated");
    private readonly Action _onExplorerRestarted;

    public ShellWatcher(Action onExplorerRestarted)
    {
        _onExplorerRestarted = onExplorerRestarted;
        CreateHandle(new CreateParams { Caption = "AsciiWall.ShellWatcher" });
    }

    protected override void WndProc(ref Message m)
    {
        if ((uint)m.Msg == _taskbarCreated)
        {
            Log.Info("Explorer reiniciado; reanexando.");
            _onExplorerRestarted();
        }
        base.WndProc(ref m);
    }
}
