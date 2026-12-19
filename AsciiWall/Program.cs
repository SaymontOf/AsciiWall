namespace AsciiWall;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        using var mutex = new Mutex(initiallyOwned: true, "AsciiWall.SingleInstance", out bool isFirstInstance);
        if (!isFirstInstance) return;

        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => Log.Error("Exceção não tratada (UI)", e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Error("Exceção não tratada", e.ExceptionObject as Exception);

        ApplicationConfiguration.Initialize();
        Log.Info("AsciiWall iniciando.");
        Application.Run(new TrayApp());
        Log.Info("AsciiWall encerrado.");
    }
}
