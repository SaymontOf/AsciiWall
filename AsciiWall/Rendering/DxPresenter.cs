using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace AsciiWall.Rendering;

/// <summary>
/// Entrega o quadro (já rasterizado na CPU) para a janela por meio de uma swapchain DXGI.
///
/// No desktop "elevado" do Windows 11 24H2+ o Progman não tem bitmap de redirecionamento,
/// e uma janela filha pintada com GDI não é composta pelo DWM. A orientação da Microsoft é usar
/// uma janela layered (alfa 255) e fazer "DX blt presents" nela — é o que esta classe faz.
/// </summary>
internal sealed class DxPresenter : IDisposable
{
    private static readonly FeatureLevel[] Levels =
        [FeatureLevel.Level_11_0, FeatureLevel.Level_10_1, FeatureLevel.Level_10_0];

    private readonly ID3D11Device _device;
    private readonly ID3D11DeviceContext _context;
    private readonly IDXGISwapChain1 _swapChain;
    private readonly ID3D11Texture2D _backBuffer;
    private readonly int _width;

    public string DriverName { get; }

    public DxPresenter(nint hwnd, int width, int height)
    {
        _width = width;

        var result = D3D11.D3D11CreateDevice(null, DriverType.Hardware, DeviceCreationFlags.BgraSupport, Levels,
            out ID3D11Device? device, out ID3D11DeviceContext? context);
        DriverName = "GPU";
        if (result.Failure || device is null || context is null)
        {
            // Sem GPU utilizável (VM, driver quebrado): rasterizador de software da Microsoft.
            D3D11.D3D11CreateDevice(null, DriverType.Warp, DeviceCreationFlags.BgraSupport, Levels,
                out device, out context).CheckError();
            DriverName = "WARP";
        }
        _device = device!;
        _context = context!;

        using var factory = DXGI.CreateDXGIFactory1<IDXGIFactory2>();
        var desc = new SwapChainDescription1
        {
            Width = (uint)width,
            Height = (uint)height,
            Format = Format.B8G8R8A8_UNorm,
            SampleDescription = new SampleDescription(1, 0),
            BufferUsage = Usage.RenderTargetOutput,
            BufferCount = 1,
            Scaling = Scaling.Stretch,
            SwapEffect = SwapEffect.Discard, // modelo "blt", como a Microsoft recomenda para este caso
            AlphaMode = AlphaMode.Ignore,
        };
        _swapChain = factory.CreateSwapChainForHwnd(_device, hwnd, desc);
        factory.MakeWindowAssociation(hwnd, WindowAssociationFlags.IgnoreAll);
        _backBuffer = _swapChain.GetBuffer<ID3D11Texture2D>(0);
    }

    /// <summary>Copia o buffer BGRA para o back buffer e apresenta. Retorna false se o dispositivo foi perdido.</summary>
    public unsafe bool Present(uint* pixels)
    {
        _context.UpdateSubresource(_backBuffer, 0, null, (nint)pixels, (uint)(_width * 4), 0);
        return _swapChain.Present(0, PresentFlags.None).Success;
    }

    public void Dispose()
    {
        _backBuffer.Dispose();
        _swapChain.Dispose();
        _context.ClearState();
        _context.Dispose();
        _device.Dispose();
    }
}
