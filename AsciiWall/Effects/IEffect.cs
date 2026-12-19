using AsciiWall.Audio;
using AsciiWall.Rendering;

namespace AsciiWall.Effects;

internal interface IEffect
{
    /// <summary>Cor de fundo (0x00RRGGBB).</summary>
    uint Background { get; }

    /// <summary>
    /// Chamado quando a grade é criada ou muda de tamanho.
    /// <paramref name="cell"/> é o tamanho de uma célula em pixels (útil para manter proporções).
    /// </summary>
    void Resize(int cols, int rows, Size cell);

    /// <summary>Avança a simulação em <paramref name="dt"/> segundos.</summary>
    void Update(double dt);

    /// <summary>Escreve o estado atual na grade (que já chega limpa).</summary>
    void Draw(AsciiCanvas canvas);
}

/// <summary>Efeito que reage à música. <see cref="React"/> é chamado antes de cada Update.</summary>
internal interface IAudioReactive
{
    void React(AudioFrame audio);
}

internal static class EffectRegistry
{
    public sealed record Entry(string Id, string Name, Func<Settings, uint, IEffect> Create);

    public static readonly Entry[] All =
    [
        new("matrix", "Matrix Rain", (_, accent) => new MatrixRain(accent)),
        new("fire", "Fogo", (_, _) => new AsciiFire()),
        new("starfield", "Campo de estrelas", (_, accent) => new Starfield(accent)),
        new("plasma", "Plasma", (_, accent) => new Plasma(accent)),
        new("spectrum", "Espectro de áudio", (_, accent) => new Spectrum(accent)),
        new("photo", "Foto ASCII", (s, accent) => new PhotoAscii(s.ImagePath, s.PhotoAnimation, s.PhotoStyle, s.PhotoColors, accent)),
    ];

    public static IEffect Create(Settings settings, uint accent) =>
        (All.FirstOrDefault(e => e.Id == settings.Effect) ?? All[0]).Create(settings, accent);
}
