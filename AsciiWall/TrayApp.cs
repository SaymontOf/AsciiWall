using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using AsciiWall.Desktop;
using AsciiWall.Effects;
using AsciiWall.Engine;
using AsciiWall.Native;
using Microsoft.Win32;

namespace AsciiWall;

/// <summary>Aplicação de bandeja: menu, ciclo de vida do motor e reações a eventos do sistema.</summary>
internal sealed class TrayApp : ApplicationContext
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValue = "AsciiWall";

    private static readonly (string Label, string Hex)[] AccentColors =
    [
        ("Verde Matrix", "#00FF66"),
        ("Âmbar", "#FFB000"),
        ("Ciano", "#00E5FF"),
        ("Magenta", "#FF3EDB"),
        ("Vermelho", "#FF3B3B"),
        ("Branco", "#E0E0E0"),
    ];

    private readonly Settings _settings = Settings.Load();
    private readonly WallpaperEngine _engine;
    private readonly NotifyIcon _tray;
    private readonly ShellWatcher _shellWatcher;
    private readonly SynchronizationContext _ui;
    private readonly System.Windows.Forms.Timer _restartTimer = new() { Interval = 2000 };
    private ToolStripMenuItem _statusItem = null!;
    private ToolStripMenuItem _pauseItem = null!;

    public TrayApp()
    {
        _engine = new WallpaperEngine(_settings);
        _tray = new NotifyIcon
        {
            Icon = CreateTrayIcon(),
            Text = "AsciiWall",
            ContextMenuStrip = BuildMenu(),
            Visible = true,
        };
        _tray.DoubleClick += (_, _) => TogglePause();

        // O ContextMenuStrip já instalou o contexto de sincronização do WinForms.
        _ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();

        _restartTimer.Tick += (_, _) => { _restartTimer.Stop(); Restart(); };
        _shellWatcher = new ShellWatcher(ScheduleRestart);

        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        SystemEvents.SessionSwitch += OnSessionSwitch;

        FixStartupPath();
        TryStart();
    }

    /// <summary>
    /// Se "Iniciar com o Windows" aponta para outro executável (o app foi movido ou atualizado
    /// noutra pasta), passa a apontar para este.
    /// </summary>
    private static void FixStartupPath()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            if (key?.GetValue(RunValue) is not string current) return;
            string expected = $"\"{Environment.ProcessPath}\"";
            if (!string.Equals(current, expected, StringComparison.OrdinalIgnoreCase))
            {
                key.SetValue(RunValue, expected);
                Log.Info("Atalho de inicialização atualizado para o executável atual.");
            }
        }
        catch (Exception ex)
        {
            Log.Error("Não foi possível conferir o atalho de inicialização", ex);
        }
    }

    private ContextMenuStrip BuildMenu()
    {
        var menu = new ContextMenuStrip();

        _statusItem = new ToolStripMenuItem("AsciiWall") { Enabled = false };
        menu.Items.Add(_statusItem);
        menu.Items.Add(new ToolStripSeparator());

        menu.Items.Add(RadioMenu("Efeito",
            EffectRegistry.All.Select(e => (e.Name, (object)e.Id)),
            () => _settings.Effect,
            v => { _settings.Effect = (string)v; Apply(); }));

        menu.Items.Add(BuildPhotoMenu());

        var mouseMenu = new ToolStripMenuItem("Reação ao mouse");
        mouseMenu.DropDownItems.Add(RadioMenu("Modo",
            [("Desligado", "off"), ("Lanterna", "glow"), ("Ondas", "ripples"), ("Lupa", "lens")],
            () => _settings.MouseEffect,
            v => { _settings.MouseEffect = (string)v; _settings.Save(); }));
        mouseMenu.DropDownItems.Add(RadioMenu("Tamanho",
            [("Pequeno", 8f), ("Médio", 14f), ("Grande", 22f), ("Enorme", 34f)],
            () => _settings.MouseRadius,
            v => { _settings.MouseRadius = (float)v; _settings.Save(); }));
        menu.Items.Add(mouseMenu);

        var music = new ToolStripMenuItem("Música");
        var musicToggle = Toggle("Reagir ao som do PC", _settings.MusicReactive,
            on => { _settings.MusicReactive = on; _settings.Save(); });
        music.DropDownItems.Add(musicToggle);
        music.DropDownItems.Add(RadioMenu("Intensidade",
            [("Suave", 0.6f), ("Normal", 1f), ("Intensa", 1.6f)],
            () => _settings.MusicIntensity,
            v => { _settings.MusicIntensity = (float)v; _settings.Save(); }));
        music.DropDownItems.Add(new ToolStripSeparator());
        music.DropDownItems.Add("Usar o efeito Espectro de áudio", null, (_, _) => { _settings.Effect = "spectrum"; Apply(); });
        music.DropDownItems.Add(new ToolStripMenuItem("Usa o som que sai do PC, nunca o microfone") { Enabled = false });
        music.DropDownOpening += (_, _) => musicToggle.Checked = _settings.MusicReactive;
        menu.Items.Add(music);

        menu.Items.Add(BuildWidgetsMenu());

        menu.Items.Add(RadioMenu("Cor",
            AccentColors.Select(c => (c.Label, (object)c.Hex)),
            () => _settings.Accent.ToUpperInvariant(),
            v => { _settings.Accent = (string)v; Apply(); }));

        menu.Items.Add(RadioMenu("Tamanho da fonte",
            [("Mínima (8px) — mais detalhe em fotos", 8f), ("Muito pequena (10px)", 10f), ("Pequena (12px)", 12f),
             ("Média (16px)", 16f), ("Grande (22px)", 22f), ("Enorme (30px)", 30f)],
            () => _settings.FontSize,
            v => { _settings.FontSize = (float)v; Apply(); }));

        menu.Items.Add(RadioMenu("FPS",
            [("15", 15), ("24", 24), ("30", 30), ("60", 60)],
            () => _settings.Fps,
            v => { _settings.Fps = (int)v; _settings.Save(); }));

        menu.Items.Add(new ToolStripSeparator());

        _pauseItem = new ToolStripMenuItem("Pausar animação", null, (_, _) => TogglePause());
        menu.Items.Add(_pauseItem);

        menu.Items.Add(Toggle("Pausar com app em tela cheia/maximizado", _settings.PauseOnFullscreen,
            on => { _settings.PauseOnFullscreen = on; _settings.Save(); }));
        menu.Items.Add(Toggle("Pausar na bateria", _settings.PauseOnBattery,
            on => { _settings.PauseOnBattery = on; _settings.Save(); }));
        menu.Items.Add(Toggle("Iniciar com o Windows", IsStartupEnabled(), SetStartup));

        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Reanexar ao desktop", null, (_, _) => Restart());
        menu.Items.Add("Abrir pasta de configurações", null, (_, _) =>
        {
            Directory.CreateDirectory(Settings.Folder);
            Process.Start("explorer.exe", $"\"{Settings.Folder}\"");
        });
        menu.Items.Add("Sair", null, (_, _) => Exit());

        return menu;
    }

    private ToolStripMenuItem BuildPhotoMenu()
    {
        var photo = new ToolStripMenuItem("Foto ASCII");

        photo.DropDownItems.Add("Escolher imagens...", null, (_, _) => ChooseImages(append: false));
        photo.DropDownItems.Add("Adicionar imagens...", null, (_, _) => ChooseImages(append: true));
        photo.DropDownItems.Add("Usar uma pasta...", null, (_, _) => ChooseFolder());

        var current = new ToolStripMenuItem { Enabled = false };
        photo.DropDownItems.Add(current);
        var next = new ToolStripMenuItem("Próxima imagem", null, (_, _) => _engine.Playlist.Next());
        photo.DropDownItems.Add(next);
        var clear = new ToolStripMenuItem("Limpar lista", null, (_, _) =>
        {
            _settings.ImagePaths = [];
            _settings.ImagePath = null;
            _settings.SlideshowFolder = null;
            Apply();
        });
        photo.DropDownItems.Add(clear);
        photo.DropDownItems.Add(new ToolStripSeparator());

        photo.DropDownItems.Add(RadioMenu("Trocar de imagem a cada",
            [("30 segundos", 30), ("1 minuto", 60), ("5 minutos", 300), ("15 minutos", 900),
             ("30 minutos", 1800), ("1 hora", 3600), ("Nunca (só pelo menu)", 0)],
            () => _settings.SlideshowSeconds,
            v => { _settings.SlideshowSeconds = (int)v; _settings.Save(); }));
        var shuffle = Toggle("Ordem aleatória", _settings.SlideshowShuffle, on => { _settings.SlideshowShuffle = on; Apply(); });
        photo.DropDownItems.Add(shuffle);
        var perMonitor = Toggle("Imagem diferente em cada monitor", _settings.SlideshowPerMonitor,
            on => { _settings.SlideshowPerMonitor = on; Apply(); });
        photo.DropDownItems.Add(perMonitor);
        photo.DropDownItems.Add(new ToolStripSeparator());

        photo.DropDownItems.Add(RadioMenu("Estilo",
            [("ASCII clássico", "ascii"), ("ASCII + contornos", "contours"),
             ("Esboço (só contornos)", "sketch"), ("Braille (alta definição)", "braille")],
            () => _settings.PhotoStyle,
            v => { _settings.PhotoStyle = (string)v; _settings.Effect = "photo"; Apply(); }));

        photo.DropDownItems.Add(RadioMenu("Enquadramento",
            [("Ajustar (imagem inteira, centralizada)", "fit"), ("Preencher (cobre a tela, corta as bordas)", "fill")],
            () => _settings.PhotoFit,
            v => { _settings.PhotoFit = (string)v; _settings.Effect = "photo"; Apply(); }));

        photo.DropDownItems.Add(RadioMenu("Animação",
            [("Chuva", "rain"), ("Onda de luz", "wave"), ("Decodificação", "decode")],
            () => _settings.PhotoAnimation,
            v => { _settings.PhotoAnimation = (string)v; _settings.Effect = "photo"; Apply(); }));

        var colors = Toggle("Usar as cores da foto", _settings.PhotoColors, on =>
        {
            _settings.PhotoColors = on;
            Apply();
        });
        photo.DropDownItems.Add(colors);

        photo.DropDownOpening += (_, _) =>
        {
            int count = _engine.Playlist.Count;
            string? now = _engine.Playlist.Current(0);
            string source = string.IsNullOrEmpty(_settings.SlideshowFolder) ? "" : $" (pasta {Path.GetFileName(_settings.SlideshowFolder.TrimEnd('\\'))})";
            current.Text = count == 0 ? "(nenhuma imagem)"
                : count == 1 ? $"Atual: {Path.GetFileName(now)}"
                : $"{count} imagens{source}, atual: {Path.GetFileName(now)}";
            next.Enabled = count > 1;
            clear.Enabled = count > 0 || !string.IsNullOrEmpty(_settings.SlideshowFolder);
            colors.Checked = _settings.PhotoColors;
            shuffle.Checked = _settings.SlideshowShuffle;
            perMonitor.Checked = _settings.SlideshowPerMonitor;
        };
        return photo;
    }

    private ToolStripMenuItem BuildWidgetsMenu()
    {
        (string, object)[] corners =
        [
            ("Canto superior direito", "top-right"), ("Canto superior esquerdo", "top-left"),
            ("Canto inferior direito", "bottom-right"), ("Canto inferior esquerdo", "bottom-left"),
        ];
        var widgets = new ToolStripMenuItem("Widgets");

        var clock = Toggle("Relógio", _settings.ClockEnabled, on => { _settings.ClockEnabled = on; _settings.Save(); });
        widgets.DropDownItems.Add(clock);
        var clockOptions = new ToolStripMenuItem("Opções do relógio");
        clockOptions.DropDownItems.Add(RadioMenu("Posição", corners,
            () => _settings.ClockPosition, v => { _settings.ClockPosition = (string)v; _settings.Save(); }));
        clockOptions.DropDownItems.Add(RadioMenu("Tamanho",
            [("Pequeno", "small"), ("Médio", "medium"), ("Grande", "large")],
            () => _settings.ClockSize, v => { _settings.ClockSize = (string)v; _settings.Save(); }));
        var seconds = Toggle("Mostrar segundos", _settings.ClockSeconds, on => { _settings.ClockSeconds = on; _settings.Save(); });
        clockOptions.DropDownItems.Add(seconds);
        widgets.DropDownItems.Add(clockOptions);
        widgets.DropDownItems.Add(new ToolStripSeparator());

        var hardware = Toggle("Monitor de hardware", _settings.HardwareEnabled, on => { _settings.HardwareEnabled = on; _settings.Save(); });
        widgets.DropDownItems.Add(hardware);
        widgets.DropDownItems.Add(RadioMenu("Posição do monitor de hardware", corners,
            () => _settings.HardwarePosition, v => { _settings.HardwarePosition = (string)v; _settings.Save(); }));
        widgets.DropDownItems.Add(new ToolStripSeparator());

        var nowPlaying = Toggle("Tocando agora (com mini-espectro)", _settings.NowPlayingEnabled,
            on => { _settings.NowPlayingEnabled = on; _settings.Save(); });
        widgets.DropDownItems.Add(nowPlaying);
        widgets.DropDownItems.Add(RadioMenu("Posição do Tocando agora", corners,
            () => _settings.NowPlayingPosition, v => { _settings.NowPlayingPosition = (string)v; _settings.Save(); }));
        widgets.DropDownItems.Add(new ToolStripSeparator());

        widgets.DropDownItems.Add(RadioMenu("Exibir em",
            [("Só no monitor principal", false), ("Todos os monitores", true)],
            () => _settings.WidgetsOnAllMonitors, v => { _settings.WidgetsOnAllMonitors = (bool)v; _settings.Save(); }));

        widgets.DropDownOpening += (_, _) =>
        {
            clock.Checked = _settings.ClockEnabled;
            seconds.Checked = _settings.ClockSeconds;
            hardware.Checked = _settings.HardwareEnabled;
            nowPlaying.Checked = _settings.NowPlayingEnabled;
        };
        return widgets;
    }

    private string LastImageFolder()
    {
        string? last = _settings.ImagePaths.LastOrDefault() ?? _settings.ImagePath;
        return !string.IsNullOrEmpty(last) && Directory.Exists(Path.GetDirectoryName(last))
            ? Path.GetDirectoryName(last)!
            : Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
    }

    private void ChooseImages(bool append)
    {
        using var dialog = new OpenFileDialog
        {
            Title = append ? "Adicionar imagens à lista" : "Escolha uma ou mais imagens (Ctrl ou Shift para várias)",
            Filter = "Imagens|*.jpg;*.jpeg;*.png;*.bmp;*.gif;*.tif;*.tiff|Todos os arquivos|*.*",
            Multiselect = true,
            InitialDirectory = LastImageFolder(),
        };
        if (dialog.ShowDialog() != DialogResult.OK) return;

        var list = append ? new List<string>(_settings.ImagePaths) : [];
        if (append && list.Count == 0 && !string.IsNullOrEmpty(_settings.ImagePath)) list.Add(_settings.ImagePath);
        foreach (var f in dialog.FileNames)
            if (!list.Contains(f, StringComparer.OrdinalIgnoreCase)) list.Add(f);
        _settings.ImagePaths = list;
        _settings.ImagePath = null; // a lista substitui o campo antigo
        if (!append) _settings.SlideshowFolder = null;
        _settings.Effect = "photo";
        Apply();
    }

    private void ChooseFolder()
    {
        using var dialog = new FolderBrowserDialog
        {
            Description = "Escolha uma pasta: todas as imagens dela entram no slideshow (fotos novas entram sozinhas)",
            UseDescriptionForTitle = true,
            InitialDirectory = _settings.SlideshowFolder ?? LastImageFolder(),
        };
        if (dialog.ShowDialog() != DialogResult.OK) return;

        int found = Directory.EnumerateFiles(dialog.SelectedPath)
            .Count(p => Playlist.Extensions.Contains(Path.GetExtension(p).ToLowerInvariant()));
        if (found == 0)
        {
            _tray.ShowBalloonTip(4000, "AsciiWall", "Essa pasta não tem imagens (JPG, PNG, BMP, GIF ou TIFF).", ToolTipIcon.Warning);
            return;
        }
        _settings.SlideshowFolder = dialog.SelectedPath;
        _settings.Effect = "photo";
        Apply();
    }

    private static ToolStripMenuItem RadioMenu(string title, IEnumerable<(string Label, object Value)> options,
        Func<object> current, Action<object> select)
    {
        var parent = new ToolStripMenuItem(title);
        foreach (var (label, value) in options)
        {
            var item = new ToolStripMenuItem(label) { Tag = value };
            item.Click += (_, _) => select(value);
            parent.DropDownItems.Add(item);
        }
        parent.DropDownOpening += (_, _) =>
        {
            var cur = current();
            foreach (ToolStripMenuItem item in parent.DropDownItems)
                item.Checked = Equals(item.Tag, cur);
        };
        return parent;
    }

    private static ToolStripMenuItem Toggle(string text, bool initial, Action<bool> changed)
    {
        var item = new ToolStripMenuItem(text) { CheckOnClick = true, Checked = initial };
        item.CheckedChanged += (_, _) => changed(item.Checked);
        return item;
    }

    private void Apply()
    {
        _settings.Save();
        _engine.Reinitialize();
    }

    private void TogglePause()
    {
        _engine.UserPaused = !_engine.UserPaused;
        _pauseItem.Checked = _engine.UserPaused;
        UpdateStatus();
    }

    private void TryStart()
    {
        try
        {
            _engine.Start();
        }
        catch (Exception ex)
        {
            Log.Error("Não foi possível iniciar", ex);
            _engine.Stop();
            _tray.ShowBalloonTip(5000, "AsciiWall", $"Não foi possível anexar ao desktop: {ex.Message}", ToolTipIcon.Error);
        }
        UpdateStatus();
    }

    private void Restart()
    {
        _engine.Stop();
        TryStart();
    }

    private void ScheduleRestart()
    {
        // Eventos de tela/Explorer costumam vir em rajadas; espera estabilizar.
        _restartTimer.Stop();
        _restartTimer.Start();
    }

    private void UpdateStatus()
    {
        string state = _engine.UserPaused ? "pausado" : _engine.ModeDescription;
        _statusItem.Text = $"AsciiWall — {state}";
        _tray.Text = $"AsciiWall ({state})";
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e) => _ui.Post(_ => ScheduleRestart(), null);

    private void OnSessionSwitch(object? sender, SessionSwitchEventArgs e)
    {
        if (e.Reason is SessionSwitchReason.SessionLock or SessionSwitchReason.ConsoleDisconnect or SessionSwitchReason.RemoteDisconnect)
            _engine.SessionLocked = true;
        else if (e.Reason is SessionSwitchReason.SessionUnlock or SessionSwitchReason.ConsoleConnect or SessionSwitchReason.RemoteConnect)
            _engine.SessionLocked = false;
    }

    private static bool IsStartupEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(RunValue) is not null;
    }

    private static void SetStartup(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled) key.SetValue(RunValue, $"\"{Environment.ProcessPath}\"");
        else key.DeleteValue(RunValue, throwOnMissingValue: false);
    }

    private static Icon CreateTrayIcon()
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.Clear(Color.Transparent);
            using var bg = new SolidBrush(Color.FromArgb(255, 14, 14, 14));
            g.FillRoundedRectangle(bg, new RectangleF(0, 0, 32, 32), new SizeF(10, 10));
            using var font = new Font("Consolas", 16, FontStyle.Bold, GraphicsUnit.Pixel);
            using var fg = new SolidBrush(Color.FromArgb(0, 255, 102));
            using var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            g.DrawString(">_", font, fg, new RectangleF(0, 1, 32, 32), format);
        }
        nint hIcon = bmp.GetHicon();
        var icon = (Icon)Icon.FromHandle(hIcon).Clone();
        Win32.DestroyIcon(hIcon);
        return icon;
    }

    private void Exit()
    {
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        _restartTimer.Stop();
        _engine.Stop();
        _shellWatcher.DestroyHandle();
        _tray.Visible = false;
        _tray.Dispose();
        ExitThread();
    }
}
