using System.Text.Json;

namespace AsciiWall;

internal sealed class Settings
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public string Effect { get; set; } = "matrix";
    public string FontName { get; set; } = "Consolas";
    public float FontSize { get; set; } = 16;
    public int Fps { get; set; } = 30;
    public string Accent { get; set; } = "#00FF66";
    public bool PauseOnFullscreen { get; set; } = true;
    public bool PauseOnBattery { get; set; } = false;

    // Reação ao mouse (lida a cada quadro: mudar não reinicia a animação)
    public string MouseEffect { get; set; } = "glow"; // off | glow | ripples | lens
    public float MouseRadius { get; set; } = 14;      // raio em células

    // Foto ASCII
    public string? ImagePath { get; set; }
    public string PhotoAnimation { get; set; } = "rain"; // rain | wave | decode
    public string PhotoStyle { get; set; } = "contours"; // ascii | contours | sketch | braille
    public bool PhotoColors { get; set; } = true;        // false = tons da cor de destaque
    public string PhotoFit { get; set; } = "fit";        // fit = inteira e centralizada | fill = cobre a tela, cortando

    // Várias imagens (slideshow). ImagePath acima fica só por compatibilidade com a 0.1.
    public List<string> ImagePaths { get; set; } = [];
    public string? SlideshowFolder { get; set; }
    public int SlideshowSeconds { get; set; } = 300;      // 0 = não troca sozinho
    public bool SlideshowShuffle { get; set; } = true;
    public bool SlideshowPerMonitor { get; set; } = true; // cada monitor mostra uma imagem diferente

    // Música (captura o som do PC por loopback; nunca o microfone)
    public bool MusicReactive { get; set; } = true;
    public float MusicIntensity { get; set; } = 1f;      // 0.6 suave | 1 normal | 1.6 intensa

    // Widgets (lidos a cada quadro)
    public bool ClockEnabled { get; set; } = true;
    public string ClockPosition { get; set; } = "top-right";  // top-left | top-right | bottom-left | bottom-right
    public string ClockSize { get; set; } = "medium";         // small | medium | large
    public bool ClockSeconds { get; set; } = false;
    public bool HardwareEnabled { get; set; } = false;
    public string HardwarePosition { get; set; } = "bottom-right";
    public bool WidgetsOnAllMonitors { get; set; } = false;   // false = só no monitor principal
    public bool NowPlayingEnabled { get; set; } = true;       // aparece só quando há mídia tocando/pausada
    public string NowPlayingPosition { get; set; } = "bottom-right";

    public static string Folder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AsciiWall");

    private static string FilePath => Path.Combine(Folder, "settings.json");

    public static Settings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath), JsonOptions) ?? new Settings();
        }
        catch (Exception ex)
        {
            Log.Error("Não foi possível ler settings.json; usando padrões", ex);
        }
        return new Settings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, JsonOptions));
        }
        catch (Exception ex)
        {
            Log.Error("Não foi possível salvar settings.json", ex);
        }
    }
}
