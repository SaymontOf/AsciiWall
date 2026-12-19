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

    public MonitorSurface(WallpaperWindow window, Rectangle bounds)
    {
        Window = window;
        Bounds = bounds;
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

    public void Render(GlyphAtlas atlas, in MouseInput mouse, MouseMode mouseMode, float mouseRadius, uint accent, float dt)
    {
        if (Canvas is null || Effect is null) return;
        Canvas.Clear();
        Canvas.Background = Effect.Background;
        Effect.Draw(Canvas);
        _mouse.Apply(Canvas, mouse, Bounds, new Size(atlas.CellW, atlas.CellH), mouseMode, mouseRadius, accent, dt);
        Canvas.Rasterize(_bits, _width, _height, atlas);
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
