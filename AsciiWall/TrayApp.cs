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

        TryStart();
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

        photo.DropDownItems.Add("Escolher imagem...", null, (_, _) => ChooseImage());

        var current = new ToolStripMenuItem { Enabled = false };
        photo.DropDownItems.Add(current);
        photo.DropDownItems.Add(new ToolStripSeparator());

        photo.DropDownItems.Add(RadioMenu("Estilo",
            [("ASCII clássico", "ascii"), ("ASCII + contornos", "contours"),
             ("Esboço (só contornos)", "sketch"), ("Braille (alta definição)", "braille")],
            () => _settings.PhotoStyle,
            v => { _settings.PhotoStyle = (string)v; _settings.Effect = "photo"; Apply(); }));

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
            current.Text = string.IsNullOrEmpty(_settings.ImagePath)
                ? "(nenhuma imagem)"
                : $"Atual: {Path.GetFileName(_settings.ImagePath)}";
            colors.Checked = _settings.PhotoColors;
        };
        return photo;
    }

    private void ChooseImage()
    {
        using var dialog = new OpenFileDialog
        {
            Title = "Escolha uma imagem para transformar em ASCII",
            Filter = "Imagens|*.jpg;*.jpeg;*.png;*.bmp;*.gif;*.tif;*.tiff|Todos os arquivos|*.*",
            InitialDirectory = string.IsNullOrEmpty(_settings.ImagePath)
                ? Environment.GetFolderPath(Environment.SpecialFolder.MyPictures)
                : Path.GetDirectoryName(_settings.ImagePath),
        };
        if (dialog.ShowDialog() != DialogResult.OK) return;

        _settings.ImagePath = dialog.FileName;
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
