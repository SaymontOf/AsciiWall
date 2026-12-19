# Changelog

## [0.2.0] - 2026-12-19

### Mudanças
- Requer Windows 10 versão 1809 ou mais novo.

### Novidades
- **Reação à música**: os efeitos acompanham o som que está tocando no PC (captura loopback; nunca o microfone, nada é gravado).
  - Matrix: a chuva acelera nos graves e cada batida solta uma rajada de gotas.
  - Fogo: chamas mais altas com o volume, labaredas nas batidas.
  - Campo de estrelas: velocidade pelos graves, salto nas batidas.
  - Plasma: fluxo, brilho e tom acompanham volume, graves e agudos.
  - Foto ASCII: a chuva acelera e a foto pulsa de brilho nas batidas.
  - Intensidade ajustável (Suave, Normal, Intensa); segue a troca do dispositivo de áudio padrão.
- **Várias imagens (slideshow)** na Foto ASCII: escolha vários arquivos ou uma pasta inteira (fotos novas entram sozinhas).
  - Troca automática de 30 s a 1 h, ordem aleatória ou sequencial, e "Próxima imagem" no menu.
  - Imagem diferente em cada monitor (opcional).
  - Transições em ASCII: varredura, do centro para fora, diagonal ou dissolução, com uma frente de caracteres embaralhados.
  - A próxima imagem é convertida em segundo plano, sem travar a animação.
- **Enquadramento** da Foto ASCII: "Ajustar" (novo padrão) mostra a imagem inteira, centralizada na área visível acima da barra de tarefas, sem esticar nem cortar; "Preencher" mantém o comportamento anterior (cobre a tela, cortando as bordas).
- Novo efeito **Espectro de áudio**: barras com marcadores de pico, reflexo e linha de base que acende nas batidas.
- **Widgets**, com fonte própria proporcional ao monitor (legíveis mesmo com a fonte mínima do efeito):
  - Relógio com dígitos grandes, data por extenso, segundos opcionais; três tamanhos.
  - Monitor de hardware: CPU, RAM, GPU (com temperatura), VRAM, disco, rede e tempo ligado, com barras e mini-gráficos.
  - Posição em qualquer canto (sempre acima da barra de tarefas); no monitor principal ou em todos.
  - O relógio continua andando com a animação pausada.
  - Todos os widgets com a mesma largura, alinhados quando empilhados no mesmo canto.
  - **Tocando agora**: capa da música em pixels de meio-bloco, título, artista e álbum (com letreiro para nomes longos), barra de progresso e mini-espectro. Funciona com Spotify, navegadores, Media Player e qualquer app que use os controles de mídia do Windows.
- "Iniciar com o Windows" se corrige sozinho se o executável mudar de pasta.

### Limitações conhecidas
- A temperatura da CPU não aparece: o Windows só a fornece com permissão de administrador.
- O uso da GPU conta os motores 3D/compute da placa principal; decodificação de vídeo não entra.

## [0.1.1] - 2026-12-19

### Corrigido
- Com mais de um monitor, o wallpaper animado aparecia em só um deles: o papel de parede estático do Windows ficava por cima dos demais.

## [0.1.0] - 2026-12-18

Primeira versão pública.

### Recursos
- Wallpaper animado atrás dos ícones da área de trabalho, compatível com o desktop "elevado" do Windows 11 24H2+ e com o desktop clássico.
- Efeitos: Matrix Rain, Fogo, Campo de estrelas e Plasma.
- **Foto ASCII**: transforma qualquer imagem (JPG, PNG, BMP, GIF, TIFF) em ASCII animado.
  - Estilos: ASCII clássico, ASCII + contornos, Esboço (só contornos) e Braille (alta definição).
  - Animações: Chuva, Onda de luz e Decodificação.
  - Cores da foto ou tons da cor de destaque; respeita a rotação EXIF.
- **Reação ao mouse**: Lanterna, Ondas e Lupa; clique na área de trabalho dispara uma onda.
- Um wallpaper por monitor, cores, tamanho de fonte e FPS configuráveis.
- Pausa automática com app em tela cheia ou maximizado, tela bloqueada e (opcional) bateria.
- Recuperação automática quando o Explorer reinicia ou a configuração de monitores muda.
- Ícone na bandeja do sistema com todas as opções; iniciar com o Windows.

### Limitações conhecidas
- GIF animado mostra só o primeiro quadro.
- WebP e HEIC não são suportados.
