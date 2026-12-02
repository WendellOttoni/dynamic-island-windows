# Dynamic Island para Windows

<p align="center">
  <img src="docs/demo.gif" width="800" alt="Demonstração: a pílula na borda abre o cartão, que passa pelas páginas de mídia, sistema, volume e timer, muda de cor e troca de borda">
</p>

Um hub flutuante minimalista, inspirado na Dynamic Island, que fica escondido na borda da tela do Windows como uma pequena pílula e se expande com animação de mola quando o mouse encosta nela.

Não tem barra de título, não aparece na barra de tarefas nem no Alt+Tab, e não rouba o foco da janela em que você está trabalhando.

## Telas

| Mídia | Sistema |
|:---:|:---:|
| <img src="docs/screenshots/midia.png" width="340" alt="Página de mídia com faixa, progresso e controles"> | <img src="docs/screenshots/sistema.png" width="340" alt="Página Sistema com CPU, memória, disco, rede e processos"> |
| **Volume** | **Timer** |
| <img src="docs/screenshots/volume.png" width="340" alt="Página Volume com controle geral e por aplicativo"> | <img src="docs/screenshots/timer.png" width="340" alt="Página Timer com durações prontas"> |

| **Configurações** | **Recolhida na borda** |
| <img src="docs/screenshots/configuracoes.png" width="340" alt="Tela de configurações com posição, cor, transparência e opções de comportamento"> | <img src="docs/screenshots/pilula.png" width="300" alt="Pílula recolhida na borda direita, acesa em verde com música tocando"> |

A animação e as imagens usam dados de exemplo e são geradas pelo próprio aplicativo (veja [Gerar as imagens](#gerar-as-imagens)).
## Recursos

- **Mídia** — título, artista e capa do que estiver tocando no Windows (Spotify, navegadores, players), com Voltar / Play-Pause / Avançar, barra de progresso clicável e troca de fonte quando há mais de um app tocando.
- **Vídeo do navegador na ilha** — ao abrir o picture-in-picture de um vídeo no navegador, ele aparece dentro do cartão em vez de numa janela solta, com opção de manter o cartão aberto enquanto houver vídeo. O vídeo continua tocando na aba. Com a [extensão opcional](#extensão-do-navegador-opcional), dá para abrir o picture-in-picture pelo próprio cartão.
- **Sistema** — CPU, memória e disco em anéis, velocidade de download/upload e os três programas que mais usam CPU. A temperatura aparece apenas em máquinas que a expõem ao Windows sem driver adicional.
- **Volume** — volume geral e de cada aplicativo que está emitindo áudio, com silenciar individual.
- **Timer** — contagem regressiva com durações prontas; avisa com som e abre o cartão ao terminar.
- **Pílula viva** — recolhida, a pílula pulsa quando há música tocando e mostra o tempo restante do timer. Ao trocar de faixa, ela avisa com uma animação curta (pulinho, vibrada ou esticada), sem abrir o cartão (opcional).
- **Posição configurável** — 12 pontos de ancoragem (início, centro e fim de cada borda) e escolha de monitor, com a animação crescendo a partir da borda escolhida.
- **Aparência** — cor de fundo e nível de transparência.
- **Discreta** — some sozinha quando há um app em tela cheia, e o atraso de abertura (ajustável) evita que ela abra quando o mouse só passa pela borda.
- **Bandeja do sistema** — reiniciar posição, iniciar com o Windows e fechar.

O cartão ajusta o próprio tamanho ao conteúdo de cada página. Para trocar de página, use os pontinhos no rodapé do cartão ou a rodinha do mouse.

## Download

Na página de [Releases](https://github.com/WendellOttoni/dynamic-island-windows/releases) há três arquivos. Os executáveis são para Windows 10/11 de 64 bits; baixe só um deles:

- `DynamicIsland.exe` — funciona em qualquer máquina, sem instalar nada (maior e usa mais memória).
- `DynamicIsland-requer-dotnet10.exe` — bem menor e mais leve, mas exige o [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) instalado.
- `DynamicIsland-extensao.zip` — a [extensão do navegador](#extensão-do-navegador-opcional). **É opcional**: o app funciona sem ela, e ela também já vem dentro dos executáveis.

O executável não é assinado digitalmente; o Windows SmartScreen pode exibir um aviso na primeira execução ("Mais informações" → "Executar assim mesmo").

## Vídeo do navegador na ilha

Funciona sem instalar nada no navegador:

1. Abra o picture-in-picture de um vídeo (no YouTube: clique com o botão direito **duas vezes** sobre o vídeo → "Picture-in-picture").
2. A janela solta some e o vídeo aparece dentro do cartão, que abre sozinho por alguns segundos.

Abaixo do vídeo há três botões: o **alfinete** mantém o cartão aberto enquanto houver vídeo, o do meio **devolve** o vídeo à janela solta do navegador e o **X** encerra o picture-in-picture. Clicar sobre o vídeo pausa ou retoma. O recurso pode ser desligado em Configurações → "Vídeo do navegador na ilha".

Testado no Chrome. Deve valer para os demais navegadores baseados em Chromium (Edge, Brave, Opera, Vivaldi); no Firefox a janela é reconhecida pelo título e ainda não foi testada.

## Extensão do navegador (opcional)

**O app não precisa da extensão.** Sem ela, tudo acima funciona; você só precisa abrir o picture-in-picture pelo próprio navegador. Com ela, aparece no cartão um botão que abre o picture-in-picture do vídeo em reprodução sem você sair do que está fazendo, mesmo que o vídeo esteja numa aba em segundo plano.

### Instalar (Chrome, Edge, Brave e outros baseados em Chromium)

1. Obtenha a pasta da extensão de um destes jeitos:
   - no app, abra Configurações e clique no ícone de pasta na linha "Extensão do navegador" (a pasta é criada em `%AppData%\DynamicIsland\extension` e aberta); ou
   - baixe `DynamicIsland-extensao.zip` da página de Releases e extraia para uma pasta que não vá ser apagada.
2. No navegador, abra `chrome://extensions` (no Edge, `edge://extensions`).
3. Ative o **Modo do desenvolvedor**.
4. Clique em **Carregar sem compactação** e escolha a pasta da extensão.
5. Dê play de novo nos vídeos que já estavam abertos (ou recarregue as abas).

Em até 30 segundos a linha "Extensão do navegador" nas Configurações passa a mostrar **Conectada**. A partir daí, com um vídeo tocando com som em alguma aba, o botão de câmera aparece ao lado do título no cartão.

O navegador pode avisar, a cada inicialização, que há extensões em modo de desenvolvedor ativas; isso é esperado para extensões instaladas fora da loja.

### O que a extensão faz e o que ela acessa

- Acompanha o vídeo principal de cada aba (título, se está tocando, posição e duração) e informa ao app. Vídeos sem som, como prévias e anúncios, são ignorados.
- Conversa apenas com o app, no próprio computador (`127.0.0.1:38917`). Nada é enviado para a internet, e o app recusa conexões que não venham da extensão.
- Para abrir o picture-in-picture, usa a permissão de depuração do navegador por uma fração de segundo. O navegador só aceita abrir picture-in-picture a partir de um gesto do usuário, e essa é a forma de um pedido vindo do app ser aceito. Por isso pode aparecer por um instante a faixa "…começou a depurar este navegador".

### Atualizar ou remover

Ao atualizar o app, os arquivos em `%AppData%\DynamicIsland\extension` são atualizados sozinhos; clique no botão de recarregar da extensão em `chrome://extensions`. Para remover, use "Remover" nessa mesma página; o app volta a funcionar no modo sem extensão.

## Requisitos

- Windows 10 (versão 2004 ou mais recente) ou Windows 11
- [.NET 10 SDK](https://dotnet.microsoft.com/download), apenas para compilar a partir do código

## Compilar e executar

```powershell
dotnet run -c Release
```

## Publicar

Versão que depende do .NET 10 instalado na máquina:

```powershell
dotnet publish -c Release -r win-x64 --self-contained false -o publish
```

Executável único, que roda em qualquer Windows 10/11 de 64 bits sem instalar o .NET:

```powershell
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o publish
```

O executável não é assinado digitalmente; o Windows SmartScreen pode exibir um aviso na primeira execução.

## Gerar as imagens

A animação e as capturas deste README não são gravadas da tela. O aplicativo tem dois modos que desenham a interface direto em arquivos PNG, com dados de exemplo e sem exibir nada nem alterar o sistema:

```powershell
dotnet build -c Release
$exe = ".\bin\Release\net10.0-windows10.0.19041.0\DynamicIsland.exe"

# Imagens estáticas de cada página
& $exe --screenshots docs\screenshots

# Animação: um roteiro conduz a interface real sobre uma área de trabalho fictícia
& $exe --demo quadros
ffmpeg -framerate 20 -i quadros\f_%05d.png -vf "split[a][b];[a]palettegen=stats_mode=diff[p];[b][p]paletteuse=dither=bayer:bayer_scale=5:diff_mode=rectangle" docs\demo.gif
```

Os dois comandos do aplicativo retornam antes de terminar; aguarde o processo encerrar (a animação leva cerca de um minuto) antes de rodar o `ffmpeg`.

## Configurações

As preferências ficam em `%AppData%\DynamicIsland\settings.json`. A opção "Iniciar com o Windows" grava o caminho do executável em uso na chave `Run` do usuário atual (não exige administrador).

## Limitações conhecidas

- Os efeitos de desfoque (vidro/fosco) estão desativados no código: o desfoque do sistema não acompanha o formato do cartão na técnica de janela atual.
- Voltar/Avançar e a barra de progresso dependem do que o aplicativo de mídia informa ao Windows; alguns sites não informam duração nem aceitam o comando de pular.
- Navegadores aparecem como um único item no volume por aplicativo (o Windows enxerga o processo, não a aba).
- Vídeo na ilha: conteúdo protegido (alguns serviços de streaming) pode aparecer preto. Qualquer janela flutuante "sempre no topo" de um navegador é tratada como picture-in-picture, o que inclui a mini-janela de chamadas de vídeo; o botão de devolver a solta. Se o app for encerrado à força com um vídeo na ilha, a janela de picture-in-picture fica fora da tela até o app ser aberto de novo.
- Extensão: o botão de picture-in-picture considera apenas o vídeo da página principal de cada aba (vídeos embutidos de outro site dentro da página não entram), e não funciona numa aba que esteja com as ferramentas de desenvolvedor abertas.

## Licença

[MIT](LICENSE)

## Estrutura

| Arquivo | Responsabilidade |
|---|---|
| `MainWindow.xaml` / `.cs` | Janela, animação de mola, páginas e configurações |
| `MainWindow.Screenshots.cs` | Geração das imagens do README com dados de exemplo |
| `MainWindow.Demo.cs` | Roteiro e desenho dos quadros da animação do README |
| `MainWindow.Video.cs` | Vídeo do navegador dentro do cartão |
| `MainWindow.Browser.cs` | Recursos que dependem da extensão do navegador |
| `PipCapture.cs` | Captura da janela de picture-in-picture (miniatura do DWM) |
| `BrowserBridge.cs` | Ponte local com a extensão do navegador |
| `extension/` | Extensão opcional do navegador (Manifest V3) |
| `MediaService.cs` | Sessão de mídia do Windows (SMTC) |
| `AudioMixer.cs` | Volume geral e por aplicativo (Core Audio) |
| `SystemInfo.cs` | Bateria, volume, CPU, memória, disco e temperatura |
| `AppSettings.cs` | Leitura e gravação das preferências |
| `StartupManager.cs` | Inicialização com o Windows |
| `TrayIcon.cs` | Ícone e menu da bandeja |
| `Native.cs` | Monitores, detecção de tela cheia, ícones e memória |
