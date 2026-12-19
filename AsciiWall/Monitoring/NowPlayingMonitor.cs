using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Windows.Media.Control;

namespace AsciiWall.Monitoring;

/// <summary>O que está tocando agora. Imutável: o thread de render só lê.</summary>
internal sealed record NowPlaying(
    string Title, string Artist, string Album, string Source,
    bool Playing, TimeSpan Position, TimeSpan Duration, long PositionTicks,
    uint[]? Cover, int CoverSize)
{
    /// <summary>Posição estimada agora (os players só atualizam a posição de tempos em tempos).</summary>
    public TimeSpan CurrentPosition
    {
        get
        {
            if (!Playing || Duration <= TimeSpan.Zero) return Position;
            var p = Position + TimeSpan.FromMilliseconds(Environment.TickCount64 - PositionTicks);
            return p > Duration ? Duration : p;
        }
    }
}

/// <summary>
/// Lê a mídia em reprodução pela interface de controle de mídia do Windows (a mesma do painel de
/// volume e da tela de bloqueio): Spotify, navegadores, Media Player etc. Consulta a cada segundo,
/// num timer próprio. Nada sai do computador.
/// </summary>
internal sealed class NowPlayingMonitor : IDisposable
{
    public const int CoverSize = 20; // pixels por lado (= 20 colunas x 10 linhas com meio-bloco)

    private readonly System.Threading.Timer _timer;
    private readonly object _gate = new();
    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private string? _coverKey;
    private uint[]? _cover;
    private bool _busy, _disposed, _failed;

    public NowPlaying? Latest { get; private set; }

    public NowPlayingMonitor() => _timer = new System.Threading.Timer(_ => Poll(), null, 0, 1000);

    private void Poll()
    {
        lock (_gate)
        {
            if (_busy || _disposed || _failed) return;
            _busy = true;
        }
        try
        {
            _manager ??= GlobalSystemMediaTransportControlsSessionManager.RequestAsync().AsTask().GetAwaiter().GetResult();
            var session = _manager.GetCurrentSession();
            if (session is null)
            {
                Latest = null;
                return;
            }

            var props = session.TryGetMediaPropertiesAsync().AsTask().GetAwaiter().GetResult();
            var playback = session.GetPlaybackInfo();
            var timeline = session.GetTimelineProperties();
            if (props is null || string.IsNullOrWhiteSpace(props.Title))
            {
                Latest = null;
                return;
            }

            // Capa: só é lida de novo quando a música muda.
            string key = $"{props.Title}\u0001{props.Artist}\u0001{props.AlbumTitle}";
            if (key != _coverKey)
            {
                _coverKey = key;
                _cover = props.Thumbnail is null ? null : ReadCover(props.Thumbnail);
            }

            // A posição informada é de "LastUpdatedTime"; desconta o tempo desde então.
            var position = timeline.Position;
            bool playing = playback.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            if (playing && timeline.LastUpdatedTime.Year > 2000)
            {
                var since = DateTimeOffset.Now - timeline.LastUpdatedTime;
                if (since > TimeSpan.Zero && since < TimeSpan.FromHours(6)) position += since;
            }
            var duration = timeline.EndTime - timeline.StartTime;

            Latest = new NowPlaying(
                props.Title.Trim(), props.Artist?.Trim() ?? "", props.AlbumTitle?.Trim() ?? "",
                FriendlySource(session.SourceAppUserModelId),
                playing, position, duration, Environment.TickCount64,
                _cover, CoverSize);
        }
        catch (Exception ex)
        {
            // Sem suporte (Windows antigo ou serviço desligado): para de tentar e esconde o widget.
            Log.Error("Não foi possível ler a mídia em reprodução", ex);
            _failed = true;
            Latest = null;
        }
        finally
        {
            lock (_gate) _busy = false;
        }
    }

    private static uint[]? ReadCover(Windows.Storage.Streams.IRandomAccessStreamReference reference)
    {
        try
        {
            using var winStream = reference.OpenReadAsync().AsTask().GetAwaiter().GetResult();
            using var stream = winStream.AsStreamForRead();
            using var image = Image.FromStream(stream);

            // Recorta o centro em quadrado (capas de vídeo do YouTube são 16:9) e reduz.
            int side = Math.Min(image.Width, image.Height);
            var src = new Rectangle((image.Width - side) / 2, (image.Height - side) / 2, side, side);
            using var small = new Bitmap(CoverSize, CoverSize, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(small))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.DrawImage(image, new Rectangle(0, 0, CoverSize, CoverSize), src, GraphicsUnit.Pixel);
            }
            var data = small.LockBits(new Rectangle(0, 0, CoverSize, CoverSize), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                var pixels = new int[CoverSize * CoverSize];
                for (int y = 0; y < CoverSize; y++)
                    Marshal.Copy(data.Scan0 + y * data.Stride, pixels, y * CoverSize, CoverSize);
                return Array.ConvertAll(pixels, p => (uint)p & 0xFFFFFF);
            }
            finally
            {
                small.UnlockBits(data);
            }
        }
        catch (Exception ex)
        {
            Log.Error("Não foi possível ler a capa", ex);
            return null;
        }
    }

    private static string FriendlySource(string? appId)
    {
        string id = (appId ?? "").ToLowerInvariant();
        if (id.Contains("spotify")) return "Spotify";
        if (id.Contains("chrome")) return "Chrome";
        if (id.Contains("msedge")) return "Edge";
        if (id.Contains("firefox")) return "Firefox";
        if (id.Contains("opera")) return "Opera";
        if (id.Contains("brave")) return "Brave";
        if (id.Contains("zunemusic") || id.Contains("mediaplayer")) return "Media Player";
        if (id.Contains("vlc")) return "VLC";
        if (id.Contains("deezer")) return "Deezer";
        if (id.Contains("tidal")) return "TIDAL";
        if (id.Contains("applemusic") || id.Contains("itunes")) return "Apple Music";
        string name = Path.GetFileNameWithoutExtension(appId ?? "");
        int bang = name.IndexOf('!');
        return bang > 0 ? name[..bang] : name;
    }

    public void Dispose()
    {
        lock (_gate) _disposed = true;
        _timer.Dispose();
    }
}
