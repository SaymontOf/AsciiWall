namespace AsciiWall.Effects;

/// <summary>
/// Lista de imagens da Foto ASCII (arquivos escolhidos + uma pasta opcional) e o relógio do
/// slideshow. Compartilhada por todos os monitores; <see cref="Update"/> roda no thread de render.
/// </summary>
internal sealed class Playlist
{
    public static readonly string[] Extensions = [".jpg", ".jpeg", ".png", ".bmp", ".gif", ".tif", ".tiff"];

    private readonly Settings _settings;
    private readonly object _gate = new();
    private readonly Random _rng = new();
    private List<string> _items = [];
    private int[] _order = [];
    private int _pos;
    private double _elapsed;
    private int _skipRequests;
    private volatile int _version;

    public Playlist(Settings settings) => _settings = settings;

    /// <summary>Muda sempre que a imagem atual muda (troca automática, "próxima" ou nova lista).</summary>
    public int Version => _version;

    public int Count { get { lock (_gate) return _items.Count; } }

    /// <summary>Relê arquivos e pasta das configurações, mantendo a imagem atual se ela continuar na lista.</summary>
    public void Reload()
    {
        lock (_gate)
        {
            string? current = CurrentUnlocked(0);
            _items = Collect();
            _order = BuildOrder(_items.Count, avoidFirst: -1);
            _pos = 0;
            if (current is not null)
            {
                int idx = _items.IndexOf(current);
                int at = Array.IndexOf(_order, idx);
                if (at >= 0) _pos = at;
            }
            _version++;
        }
    }

    /// <summary>Pede a próxima imagem (pode ser chamado do thread de UI).</summary>
    public void Next() => Interlocked.Increment(ref _skipRequests);

    public void Update(double dt)
    {
        bool skip = Interlocked.Exchange(ref _skipRequests, 0) > 0;
        int interval = _settings.SlideshowSeconds;
        if (!skip)
        {
            if (interval <= 0) return;
            _elapsed += dt;
            if (_elapsed < interval) return;
        }
        _elapsed = 0;

        lock (_gate)
        {
            if (_items.Count < 2) return;
            _pos++;
            if (_pos >= _order.Length)
            {
                // Fim da volta: relê a pasta (fotos novas entram) e embaralha de novo.
                int last = _order.Length > 0 ? _order[^1] : -1;
                string? lastPath = last >= 0 && last < _items.Count ? _items[last] : null;
                _items = Collect();
                _order = BuildOrder(_items.Count, lastPath is null ? -1 : _items.IndexOf(lastPath));
                _pos = 0;
            }
            _version++;
        }
    }

    /// <summary>Imagem atual para um monitor (com "imagem diferente em cada monitor", cada um pega a seguinte).</summary>
    public string? Current(int monitor)
    {
        lock (_gate) return CurrentUnlocked(monitor);
    }

    private string? CurrentUnlocked(int monitor)
    {
        if (_items.Count == 0 || _order.Length == 0) return null;
        int offset = _settings.SlideshowPerMonitor ? monitor : 0;
        return _items[_order[(_pos + offset) % _order.Length]];
    }

    private int[] BuildOrder(int n, int avoidFirst)
    {
        var order = Enumerable.Range(0, n).ToArray();
        if (!_settings.SlideshowShuffle || n < 2) return order;
        _rng.Shuffle(order);
        if (order[0] == avoidFirst) (order[0], order[^1]) = (order[^1], order[0]); // não repete na virada
        return order;
    }

    private List<string> Collect()
    {
        var list = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string p) { if (File.Exists(p) && seen.Add(p)) list.Add(p); }

        foreach (var p in _settings.ImagePaths) Add(p);
        if (list.Count == 0 && !string.IsNullOrEmpty(_settings.ImagePath)) Add(_settings.ImagePath); // configuração antiga

        string? folder = _settings.SlideshowFolder;
        if (!string.IsNullOrEmpty(folder) && Directory.Exists(folder))
        {
            try
            {
                foreach (var p in Directory.EnumerateFiles(folder).Order(StringComparer.OrdinalIgnoreCase))
                    if (Extensions.Contains(Path.GetExtension(p).ToLowerInvariant())) Add(p);
            }
            catch (Exception ex)
            {
                Log.Error("Não foi possível ler a pasta do slideshow", ex);
            }
        }
        return list;
    }
}
