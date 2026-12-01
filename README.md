# Dynamic Island para Windows

Um hub flutuante minimalista, inspirado na Dynamic Island, que fica escondido na borda da tela do Windows como uma pequena pílula e se expande com animação de mola quando o mouse encosta nela.

Não tem barra de título, não aparece na barra de tarefas nem no Alt+Tab, e não rouba o foco da janela em que você está trabalhando.

## Recursos

- **Mídia** — título, artista e capa do que estiver tocando no Windows (Spotify, navegadores, players), com Voltar / Play-Pause / Avançar, barra de progresso clicável e troca de fonte quando há mais de um app tocando.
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

Na página de [Releases](https://github.com/WendellOttoni/dynamic-island-windows/releases) há dois arquivos, ambos para Windows 10/11 de 64 bits:

- `DynamicIsland.exe` — funciona em qualquer máquina, sem instalar nada (maior e usa mais memória).
- `DynamicIsland-requer-dotnet10.exe` — bem menor e mais leve, mas exige o [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) instalado.

O executável não é assinado digitalmente; o Windows SmartScreen pode exibir um aviso na primeira execução ("Mais informações" → "Executar assim mesmo").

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
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish
```

O executável não é assinado digitalmente; o Windows SmartScreen pode exibir um aviso na primeira execução.

## Configurações

As preferências ficam em `%AppData%\DynamicIsland\settings.json`. A opção "Iniciar com o Windows" grava o caminho do executável em uso na chave `Run` do usuário atual (não exige administrador).

## Limitações conhecidas

- Os efeitos de desfoque (vidro/fosco) estão desativados no código: o desfoque do sistema não acompanha o formato do cartão na técnica de janela atual.
- Voltar/Avançar e a barra de progresso dependem do que o aplicativo de mídia informa ao Windows; alguns sites não informam duração nem aceitam o comando de pular.
- Navegadores aparecem como um único item no volume por aplicativo (o Windows enxerga o processo, não a aba).

## Licença

[MIT](LICENSE)

## Estrutura

| Arquivo | Responsabilidade |
|---|---|
| `MainWindow.xaml` / `.cs` | Janela, animação de mola, páginas e configurações |
| `MediaService.cs` | Sessão de mídia do Windows (SMTC) |
| `AudioMixer.cs` | Volume geral e por aplicativo (Core Audio) |
| `SystemInfo.cs` | Bateria, volume, CPU, memória, disco e temperatura |
| `AppSettings.cs` | Leitura e gravação das preferências |
| `StartupManager.cs` | Inicialização com o Windows |
| `TrayIcon.cs` | Ícone e menu da bandeja |
| `Native.cs` | Monitores, detecção de tela cheia, ícones e memória |
