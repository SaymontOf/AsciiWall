using System.Diagnostics;
using AsciiWall.Desktop;
using AsciiWall.Effects;
using AsciiWall.Native;
using AsciiWall.Rendering;

namespace AsciiWall.Engine;

/// <summary>
/// Cria uma janela por monitor (no thread de UI) e roda a animação num thread dedicado.
/// </summary>
internal sealed class WallpaperEngine
{
    private readonly Settings _settings;
    private readonly List<MonitorSurface> _surfaces = [];
    private DesktopHost? _host;
    private Thread? _thread;
    private volatile bool _running;
    private volatile bool _reinit;
    private uint _accent = 0x00FF66;

    public volatile bool UserPaused;
    public volatile bool SessionLocked;

    public string ModeDescription { get; private set; } = "parado";

    public WallpaperEngine(Settings settings) => _settings = settings;

    /// <summary>Precisa ser chamado no thread de UI.</summary>
    public void Start()
    {
        if (_running) return;

        string? diag = Environment.GetEnvironmentVariable("ASCIIWALL_DIAG");
        if (!string.IsNullOrEmpty(diag))
        {
            // Diagnóstico: janela flutuante comum (sem encaixe no desktop), para isolar o pipeline de desenho.
            // ASCIIWALL_DIAG=plain   -> popup normal
            // ASCIIWALL_DIAG=layered -> popup layered (alfa 255), igual ao que usamos no Progman
            var bounds = new Rectangle(100, 100, 800, 450);
            var window = new WallpaperWindow(bounds);
            if (diag == "layered")
            {
                long ex = Win32.GetWindowLongPtr(window.Hwnd, Win32.GWL_EXSTYLE) | Win32.WS_EX_LAYERED;
                Win32.SetWindowLongPtr(window.Hwnd, Win32.GWL_EXSTYLE, (nint)ex);
                Win32.SetLayeredWindowAttributes(window.Hwnd, 0, 255, Win32.LWA_ALPHA);
            }
            Win32.SetWindowPos(window.Hwnd, -1 /* HWND_TOPMOST */, bounds.X, bounds.Y, bounds.Width, bounds.Height,
                Win32.SWP_NOACTIVATE | Win32.SWP_SHOWWINDOW);
            _surfaces.Add(new MonitorSurface(window, bounds));
            ModeDescription = $"diagnóstico ({diag})";
        }
        else
        {
            _host = DesktopHost.Find();
            ModeDescription = _host.IsRaisedDesktop ? "modo 24H2+" : "modo legado";

            foreach (var screen in Screen.AllScreens)
            {
                var window = new WallpaperWindow(screen.Bounds);
                _host.Attach(window.Hwnd, screen.Bounds);
                _surfaces.Add(new MonitorSurface(window, screen.Bounds));
            }
        }

        _running = true;
        _thread = new Thread(RenderLoop)
        {
            IsBackground = true,
            Name = "AsciiWall.Render",
            Priority = ThreadPriority.BelowNormal,
        };
        _thread.Start();
        Log.Info($"Motor iniciado: {_surfaces.Count} monitor(es), {ModeDescription}.");
    }

    /// <summary>Precisa ser chamado no thread de UI.</summary>
    public void Stop()
    {
        _running = false;
        _thread?.Join(3000);
        _thread = null;

        foreach (var s in _surfaces)
        {
            Win32.ShowWindow(s.Window.Hwnd, Win32.SW_HIDE); // esconder antes de destruir evita flicker no Explorer
            s.Window.DestroyHandle();
        }
        _surfaces.Clear();

        _host?.RestoreWallpaper();
        _host = null;
        ModeDescription = "parado";
    }

    /// <summary>Recria fonte, grade e efeitos com as configurações atuais (sem recriar janelas).</summary>
    public void Reinitialize() => _reinit = true;

    private void RenderLoop()
    {
        Win32.timeBeginPeriod(1);
        GlyphAtlas? atlas = null;
        try
        {
            foreach (var s in _surfaces) s.CreateBuffers();
            atlas = Setup();

            var clock = Stopwatch.StartNew();
            var mouseTracker = new MouseTracker();
            double last = 0, nextOcclusionCheck = 0;

            while (_running)
            {
                double frameStart = clock.Elapsed.TotalSeconds;
                double dt = Math.Clamp(frameStart - last, 0, 0.1);
                last = frameStart;

                if (_reinit)
                {
                    _reinit = false;
                    atlas.Dispose();
                    atlas = Setup();
                }

                if (frameStart >= nextOcclusionCheck)
                {
                    UpdateOcclusion();
                    nextOcclusionCheck = frameStart + 0.5;
                }

                bool globalPause = UserPaused || SessionLocked;
                bool anyActive = false;
                var mouseMode = MouseLayer.Parse(_settings.MouseEffect);
                var mouse = mouseMode == MouseMode.Off ? default : mouseTracker.Sample(frameStart);
                float mouseRadius = Math.Clamp(_settings.MouseRadius, 3f, 60f);
                foreach (var s in _surfaces)
                {
                    if (!globalPause && !s.Occluded)
                    {
                        s.Effect!.Update(dt);
                        s.Render(atlas, mouse, mouseMode, mouseRadius, _accent, (float)dt);
                        s.Blit();
                        anyActive = true;
                    }
                    else if (s.Window.NeedsBlit)
                    {
                        s.Blit(); // repinta o último quadro se o Windows invalidou a janela
                    }
                }

                double target = anyActive ? 1.0 / Math.Clamp(_settings.Fps, 5, 144) : 0.1;
                double remaining = target - (clock.Elapsed.TotalSeconds - frameStart);
                if (remaining > 0) Thread.Sleep(TimeSpan.FromSeconds(remaining));
            }
        }
        catch (Exception ex)
        {
            Log.Error("Falha no loop de renderização", ex);
        }
        finally
        {
            atlas?.Dispose();
            foreach (var s in _surfaces) s.ReleaseBuffers();
            Win32.timeEndPeriod(1);
        }
    }

    private GlyphAtlas Setup()
    {
        var atlas = new GlyphAtlas(_settings.FontName, _settings.FontSize);
        _accent = ColorUtil.Parse(_settings.Accent, 0x00FF66);
        foreach (var s in _surfaces)
            s.Setup(atlas, EffectRegistry.Create(_settings, _accent));
        return atlas;
    }

    private void UpdateOcclusion()
    {
        bool onBattery = _settings.PauseOnBattery
            && SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Offline;
        var covered = _settings.PauseOnFullscreen ? OcclusionDetector.GetCoveredMonitors() : new List<Rectangle>();
        foreach (var s in _surfaces)
            s.Occluded = onBattery || covered.Contains(s.Bounds);
    }
}
