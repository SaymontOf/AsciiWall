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

/// <summary>
/// O que um efeito pode precisar além das configurações: a playlist de imagens, qual monitor ele é e
/// a área visível em células (sem a barra de tarefas).
/// </summary>
internal sealed record EffectContext(Playlist Playlist, int Monitor, Rectangle SafeCells);

/// <summary>Efeito que reage à música. <see cref="React"/> é chamado antes de cada Update.</summary>
internal interface IAudioReactive
{
    void React(AudioFrame audio);
}

internal static class EffectRegistry
{
    public sealed record Entry(string Id, string Name, Func<Settings, uint, EffectContext, IEffect> Create);

    public static readonly Entry[] All =
    [
        new("matrix", "Matrix Rain", (_, accent, _) => new MatrixRain(accent)),
        new("fire", "Fogo", (_, _, _) => new AsciiFire()),
        new("starfield", "Campo de estrelas", (_, accent, _) => new Starfield(accent)),
        new("plasma", "Plasma", (_, accent, _) => new Plasma(accent)),
        new("spectrum", "Espectro de áudio", (_, accent, _) => new Spectrum(accent)),
        new("photo", "Foto ASCII", (s, accent, ctx) => new PhotoAscii(ctx.Playlist, ctx.Monitor, s.PhotoAnimation, s.PhotoStyle, s.PhotoColors, accent, s.PhotoFit != "fill", ctx.SafeCells)),
    ];

    public static IEffect Create(Settings settings, uint accent, EffectContext context) =>
        (All.FirstOrDefault(e => e.Id == settings.Effect) ?? All[0]).Create(settings, accent, context);
}
