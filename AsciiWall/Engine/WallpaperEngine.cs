using System.Diagnostics;
using AsciiWall.Audio;
using AsciiWall.Desktop;
using AsciiWall.Effects;
using AsciiWall.Native;
using AsciiWall.Monitoring;
using AsciiWall.Rendering;
using AsciiWall.Widgets;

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
    private AudioAnalyzer? _audio;
    private readonly Playlist _playlist;

    /// <summary>Playlist da Foto ASCII, para o menu (próxima imagem, contagem).</summary>
    public Playlist Playlist => _playlist;
    private HardwareMonitor? _hardware;
    private NowPlayingMonitor? _nowPlaying;

    public volatile bool UserPaused;
    public volatile bool SessionLocked;

    public string ModeDescription { get; private set; } = "parado";

    public WallpaperEngine(Settings settings)
    {
        _settings = settings;
        _playlist = new Playlist(settings);
    }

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
            _surfaces.Add(new MonitorSurface(window, bounds, bounds, isPrimary: true));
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
                _surfaces.Add(new MonitorSurface(window, screen.Bounds, screen.WorkingArea, screen.Primary));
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
            int lastSecond = -1;

            while (_running)
            {
                double frameStart = clock.Elapsed.TotalSeconds;
                double dt = Math.Clamp(frameStart - last, 0, 0.1);
                last = frameStart;

                if (_reinit)
                {
                    _reinit = false;
                    DisposeWidgetAtlases();
                    atlas.Dispose();
                    atlas = Setup();
                }

                if (frameStart >= nextOcclusionCheck)
                {
                    UpdateOcclusion();
                    UpdateServices();
                    nextOcclusionCheck = frameStart + 0.5;
                }

                bool globalPause = UserPaused || SessionLocked;
                bool anyActive = false;
                var mouseMode = MouseLayer.Parse(_settings.MouseEffect);
                var mouse = mouseMode == MouseMode.Off ? default : mouseTracker.Sample(frameStart);
                float mouseRadius = Math.Clamp(_settings.MouseRadius, 3f, 60f);

                // Áudio: analisado uma vez por quadro e compartilhado por todos os monitores.
                bool spectrum = _settings.Effect == "spectrum";
                AudioFrame audio = AudioFrame.Silent;
                if (_audio is not null && !globalPause)
                {
                    _audio.Analyze(dt);
                    audio = _audio.Frame;
                    audio.Intensity = Math.Clamp(_settings.MusicIntensity, 0.2f, 3f);
                }
                AudioFrame effectAudio = _settings.MusicReactive || spectrum ? audio : AudioFrame.Silent;
                if (!globalPause && _settings.Effect == "photo") _playlist.Update(dt);

                var now = DateTime.Now;
                bool newSecond = now.Second != lastSecond;
                lastSecond = now.Second;
                bool widgetsOn = _settings.ClockEnabled || _settings.HardwareEnabled || _settings.NowPlayingEnabled;
                var hw = _hardware?.Latest;
                var playing = _nowPlaying?.Latest;

                foreach (var s in _surfaces)
                {
                    bool showWidgets = widgetsOn && (s.IsPrimary || _settings.WidgetsOnAllMonitors);
                    GlyphAtlas? widgetAtlas = showWidgets ? WidgetAtlasFor(s) : null;
                    MonitorSurface.WidgetPainter? overlay = showWidgets
                        ? (canvas, safe) => WidgetLayer.Draw(canvas, safe, _settings, hw, now, _accent, playing, audio)
                        : null;

                    if (!globalPause && !s.Occluded)
                    {
                        if (s.Effect is IAudioReactive reactive) reactive.React(effectAudio);
                        s.Effect!.Update(dt);
                        s.Render(atlas, mouse, mouseMode, mouseRadius, _accent, (float)dt, widgetAtlas, overlay);
                        s.Blit();
                        anyActive = true;
                    }
                    else if (UserPaused && !SessionLocked && !s.Occluded && overlay is not null && newSecond)
                    {
                        // Animação pausada pelo usuário: o quadro fica parado, mas o relógio continua andando.
                        s.Render(atlas, default, MouseMode.Off, mouseRadius, _accent, 0f, widgetAtlas, overlay);
                        s.Blit();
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
            DisposeWidgetAtlases();
            _audio?.Dispose();
            _audio = null;
            _hardware?.Dispose();
            _hardware = null;
            _nowPlaying?.Dispose();
            _nowPlaying = null;
            atlas?.Dispose();
            foreach (var s in _surfaces) s.ReleaseBuffers();
            Win32.timeEndPeriod(1);
        }
    }

    private GlyphAtlas Setup()
    {
        var atlas = new GlyphAtlas(_settings.FontName, _settings.FontSize);
        _accent = ColorUtil.Parse(_settings.Accent, 0x00FF66);
        _playlist.Reload();
        for (int i = 0; i < _surfaces.Count; i++)
            _surfaces[i].Setup(atlas, EffectRegistry.Create(_settings, _accent, new EffectContext(_playlist, i, _surfaces[i].SafeCells(atlas))));
        return atlas;
    }

    private readonly Dictionary<int, GlyphAtlas> _widgetAtlases = [];

    /// <summary>
    /// Fonte dos widgets: proporcional à altura do monitor (≈15 px em 1080p, ≈31 px em 4K), para
    /// ficarem legíveis mesmo com a fonte mínima do efeito.
    /// </summary>
    private GlyphAtlas WidgetAtlasFor(MonitorSurface s)
    {
        int size = Math.Clamp((int)MathF.Round(s.Bounds.Height / 72f), 12, 48);
        if (!_widgetAtlases.TryGetValue(size, out var atlas))
            _widgetAtlases[size] = atlas = new GlyphAtlas(_settings.FontName, size);
        return atlas;
    }

    private void DisposeWidgetAtlases()
    {
        foreach (var a in _widgetAtlases.Values) a.Dispose();
        _widgetAtlases.Clear();
    }

    /// <summary>Liga/desliga a captura de áudio e a leitura de hardware conforme as opções atuais.</summary>
    private void UpdateServices()
    {
        bool needAudio = _settings.MusicReactive || _settings.Effect == "spectrum" || _settings.NowPlayingEnabled;
        if (needAudio && _audio is null) _audio = new AudioAnalyzer();
        else if (!needAudio && _audio is not null) { _audio.Dispose(); _audio = null; }

        if (_settings.HardwareEnabled && _hardware is null) _hardware = new HardwareMonitor();
        else if (!_settings.HardwareEnabled && _hardware is not null) { _hardware.Dispose(); _hardware = null; }

        if (_settings.NowPlayingEnabled && _nowPlaying is null) _nowPlaying = new NowPlayingMonitor();
        else if (!_settings.NowPlayingEnabled && _nowPlaying is not null) { _nowPlaying.Dispose(); _nowPlaying = null; }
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
