# AsciiWall

Papéis de parede animados em ASCII para o Windows, rodando atrás dos ícones da área de trabalho.

## Recursos

- **Efeitos:** Matrix Rain, Fogo, Campo de estrelas, Plasma, **Espectro de áudio** e **Foto ASCII** (converte imagens em ASCII animado: chuva, onda de luz ou decodificação; aceita várias imagens ou uma pasta, em slideshow com transições).
- **Reação à música:** os efeitos acompanham o som que está tocando no PC (graves, volume e batidas). Usa a captura *loopback* do Windows: o mesmo som que vai para os alto-falantes, nunca o microfone, e nada é gravado.
- **Widgets:** relógio com dígitos grandes e data por extenso; monitor de hardware com CPU, RAM, GPU (com temperatura), VRAM, disco, rede e tempo ligado (contadores do Windows, sem precisar de administrador); **Tocando agora** com capa, progresso e mini-espectro (Spotify, navegadores, Media Player e outros).
- **Reação ao mouse:** lanterna, ondas ou lupa seguindo o cursor; clique no desktop dispara uma onda.
- Um wallpaper por monitor, pausa automática (tela cheia/maximizado, tela bloqueada, bateria), recuperação quando o Explorer reinicia.
- Controle pelo ícone `>_` na bandeja do sistema.

## Download

Baixe a versão mais recente em **Releases**:

- `AsciiWall-0.1.1-win-x64.zip`: executável único, roda sem instalar nada.
- `AsciiWall-0.1.1-win-x64-framework.zip`: bem menor, mas exige o [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0).

Extraia e execute `AsciiWall.exe`. O ícone `>_` aparece na bandeja do sistema (perto do relógio).

> O executável não é assinado digitalmente, então o Windows SmartScreen pode mostrar um aviso na primeira execução: clique em "Mais informações" e depois em "Executar assim mesmo".

## Requisitos

- Windows 10 (1809 ou mais novo) ou 11 (testado no Windows 11 24H2+, desktop "elevado")
- [.NET 10 SDK](https://dotnet.microsoft.com/download) para compilar

## Compilar e rodar

```powershell
cd AsciiWall
dotnet build -c Release
.\bin\Release\net10.0-windows10.0.19041.0\AsciiWall.exe
```

Configurações e log ficam em `%AppData%\AsciiWall\`.

## Estrutura

| Pasta | Conteúdo |
|---|---|
| `AsciiWall/Desktop/` | Encaixe na árvore de janelas do Explorer (Progman/WorkerW), detecção de tela cheia |
| `AsciiWall/Rendering/` | Atlas de glifos, grade de caracteres, conversão de imagens, apresentação via DirectX |
| `AsciiWall/Effects/` | Efeitos (implementam `IEffect`) |
| `AsciiWall/Engine/` | Loop de renderização, superfícies por monitor, camada de reação ao mouse |
| `AsciiWall/Audio/` | Captura loopback, FFT, bandas de frequência e detecção de batidas |
| `AsciiWall/Monitoring/` | Leitura de CPU, RAM, GPU, disco e rede (PDH) |
| `AsciiWall/Widgets/` | Relógio e monitor de hardware, desenhados numa camada com fonte própria |

## Notas técnicas (Windows 11 24H2+)

No desktop "elevado", `SHELLDLL_DefView` e `WorkerW` são filhos do `Progman`. Para a janela aparecer entre os ícones e a imagem do wallpaper:

1. Enviar `0x052C` ao Progman só com `(0xD, 1)`.
2. Trocar `WS_POPUP` por `WS_CHILD`, chamar `SetParent(hwnd, Progman)` e **só depois** aplicar `WS_EX_LAYERED` + `SetLayeredWindowAttributes(255)`. Na ordem inversa a janela fica invisível.
3. Posicionar logo abaixo do `SHELLDLL_DefView`.
4. Apresentar os quadros via swapchain DXGI; pintura GDI não é composta.
5. Nunca chamar `RedrawWindow` no Progman: isso destrói a camada do wallpaper.

## Diagnóstico

- `ASCIIWALL_DIAG=plain` ou `layered`: mostra a animação numa janela flutuante comum, sem encaixar no desktop.
- `ASCIIWALL_FAKEMOUSE=x,y,raio`: cursor simulado para testar a reação ao mouse.

## Créditos

- **saymont**: idealização, direção do projeto e testes.
- **Claude** (Anthropic): desenvolvimento em parceria, via [Claude Code](https://claude.com/claude-code).

## Licença

[MIT](LICENSE)

### Bibliotecas de terceiros

- [Vortice.Windows](https://github.com/amerkoleci/Vortice.Windows) (MIT): Direct3D 11 e DXGI.
- [NAudio](https://github.com/naudio/NAudio) (MIT): captura de áudio WASAPI.
