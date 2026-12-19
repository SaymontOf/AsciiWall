using AsciiWall.Desktop;
using AsciiWall.Effects;
using AsciiWall.Native;
using AsciiWall.Rendering;

namespace AsciiWall.Engine;

/// <summary>Um monitor: sua janela, seu buffer de pixels (DIB) e sua instância de efeito.</summary>
internal sealed unsafe class MonitorSurface
{
    private nint _memDC, _dib, _oldBitmap;
    private uint* _bits;
    private int _width, _height;
    private DxPresenter? _presenter;
    private bool _presenterFailed;
    private readonly MouseLayer _mouse = new();

    public WallpaperWindow Window { get; }
    public Rectangle Bounds { get; }
    public AsciiCanvas? Canvas { get; private set; }
    public IEffect? Effect { get; private set; }
    public bool Occluded { get; set; }

    /// <summary>Área útil do monitor (sem a barra de tarefas), em coordenadas de tela.</summary>
    public Rectangle WorkArea { get; }
    public bool IsPrimary { get; }

    public MonitorSurface(WallpaperWindow window, Rectangle bounds, Rectangle workArea, bool isPrimary)
    {
        Window = window;
        Bounds = bounds;
        WorkArea = workArea;
        IsPrimary = isPrimary;
    }

    /// <summary>Área útil convertida para células da grade (só células inteiras).</summary>
    public Rectangle SafeCells(GlyphAtlas atlas)
    {
        int left = (int)Math.Ceiling((WorkArea.Left - Bounds.Left) / (double)atlas.CellW);
        int top = (int)Math.Ceiling((WorkArea.Top - Bounds.Top) / (double)atlas.CellH);
        int right = (WorkArea.Right - Bounds.Left) / atlas.CellW;
        int bottom = (WorkArea.Bottom - Bounds.Top) / atlas.CellH;
        return Rectangle.FromLTRB(Math.Max(0, left), Math.Max(0, top), Math.Max(left, right), Math.Max(top, bottom));
    }

    /// <summary>Cria o DIB. Chamado no thread de render.</summary>
    public void CreateBuffers()
    {
        _width = Bounds.Width;
        _height = Bounds.Height;
        var bmi = new BITMAPINFOHEADER
        {
            biSize = (uint)sizeof(BITMAPINFOHEADER),
            biWidth = _width,
            biHeight = -_height, // top-down
            biPlanes = 1,
            biBitCount = 32,
        };

        nint screen = Win32.GetDC(0);
        _memDC = Win32.CreateCompatibleDC(screen);
        Win32.ReleaseDC(0, screen);

        _dib = Win32.CreateDIBSection(_memDC, ref bmi, 0, out nint bits, 0, 0);
        if (_dib == 0) throw new InvalidOperationException($"CreateDIBSection falhou para {_width}x{_height}.");
        _bits = (uint*)bits;
        _oldBitmap = Win32.SelectObject(_memDC, _dib);
    }

    public void Setup(GlyphAtlas atlas, IEffect effect)
    {
        int cols = (_width + atlas.CellW - 1) / atlas.CellW;
        int rows = (_height + atlas.CellH - 1) / atlas.CellH;
        Canvas = new AsciiCanvas(cols, rows);
        Effect = effect;
        effect.Resize(cols, rows, new Size(atlas.CellW, atlas.CellH));
    }

    /// <summary>
    /// Desenha a camada de widgets por cima do quadro já rasterizado, com fonte própria
    /// (<paramref name="widgetAtlas"/>), independente do tamanho de fonte do efeito.
    /// <paramref name="draw"/> recebe a grade e a área útil em células e devolve as áreas a escurecer.
    /// </summary>
    public delegate List<Rectangle> WidgetPainter(AsciiCanvas canvas, Rectangle safeCells);

    private AsciiCanvas? _widgetCanvas;

    public void Render(GlyphAtlas atlas, in MouseInput mouse, MouseMode mouseMode, float mouseRadius, uint accent, float dt,
        GlyphAtlas? widgetAtlas = null, WidgetPainter? widgets = null)
    {
        if (Canvas is null || Effect is null) return;
        Canvas.Clear();
        Canvas.Background = Effect.Background;
        Effect.Draw(Canvas);
        _mouse.Apply(Canvas, mouse, Bounds, new Size(atlas.CellW, atlas.CellH), mouseMode, mouseRadius, accent, dt);
        Canvas.Rasterize(_bits, _width, _height, atlas);

        if (widgetAtlas is null || widgets is null) return;
        int cols = _width / widgetAtlas.CellW, rows = _height / widgetAtlas.CellH;
        if (_widgetCanvas is null || _widgetCanvas.Cols != cols || _widgetCanvas.Rows != rows)
            _widgetCanvas = new AsciiCanvas(cols, rows);
        _widgetCanvas.Clear();
        var cell = new Size(widgetAtlas.CellW, widgetAtlas.CellH);
        foreach (var area in widgets(_widgetCanvas, SafeCells(widgetAtlas)))
            Widgets.WidgetLayer.Darken(_bits, _width, _height, area, cell);
        _widgetCanvas.Rasterize(_bits, _width, _height, widgetAtlas, overlay: true);
    }

    public void Blit()
    {
        if (_presenter is null && !_presenterFailed)
            TryCreatePresenter();

        if (_presenter is not null)
        {
            if (_presenter.Present(_bits))
            {
                Window.NeedsBlit = false;
                return;
            }
            // Dispositivo perdido (troca de driver, GPU reiniciada): recria no próximo quadro.
            Log.Error("Present falhou; recriando o dispositivo DirectX.");
            _presenter.Dispose();
            _presenter = null;
            return;
        }

        // Fallback GDI (funciona no desktop clássico, anterior ao 24H2).
        nint hdc = Win32.GetDC(Window.Hwnd);
        if (hdc == 0) return;
        Win32.BitBlt(hdc, 0, 0, _width, _height, _memDC, 0, 0, Win32.SRCCOPY);
        Win32.ReleaseDC(Window.Hwnd, hdc);
        Window.NeedsBlit = false;
    }

    private void TryCreatePresenter()
    {
        try
        {
            _presenter = new DxPresenter(Window.Hwnd, _width, _height);
            Log.Info($"Apresentação DirectX ({_presenter.DriverName}) ativa em {Bounds}.");
        }
        catch (Exception ex)
        {
            _presenterFailed = true;
            Log.Error("DirectX indisponível; usando GDI", ex);
        }
    }

    public void ReleaseBuffers()
    {
        _presenter?.Dispose();
        _presenter = null;

        if (_memDC != 0)
        {
            Win32.SelectObject(_memDC, _oldBitmap);
            Win32.DeleteDC(_memDC);
            _memDC = 0;
        }
        if (_dib != 0)
        {
            Win32.DeleteObject(_dib);
            _dib = 0;
        }
        _bits = null;
    }
}
