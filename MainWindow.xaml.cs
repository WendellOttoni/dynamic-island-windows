using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;

namespace DynamicIsland;

public partial class MainWindow : Window
{
    // Geometria (em DIPs)
    private const double WindowSize = 520;    // janela transparente fixa; a ilha se move dentro dela
    private const double PillThickness = 8, PillLength = 80;
    private const double PillRadius = 4, CardRadius = 28;
    private const double EdgeGap = 10;          // distância do cartão aberto até a borda da tela
    private const double CornerInset = 48;      // distância do canto quando alinhada ao início/fim da borda
    private const double HoverPadding = 14;     // folga ao redor do cartão antes de recolher
    private const double ShadowPad = 40, ShadowCardW = 320, ShadowCardH = 140; // bitmap da sombra
    private static readonly TimeSpan CollapseDelay = TimeSpan.FromMilliseconds(320);
    private static readonly TimeSpan MovePreview = TimeSpan.FromSeconds(2.5);

    // Molas
    private const double Stiffness = 320;
    private const double DampingOpen = 23;      // subamortecida: passa um pouco do alvo e assenta
    private const double DampingClose = 30;     // quase crítica: fecha sem quicar
    private const double DampingResize = 25;
    private readonly Spring _open = new();      // 0 (pílula) → 1 (cartão)
    private readonly Spring _cardW = new();     // tamanho do cartão aberto = tamanho da tela ativa
    private readonly Spring _cardH = new();
    private bool _animating;
    private readonly Stopwatch _frameClock = new();

    private readonly AppSettings _settings;
    private readonly bool _demo; // modo de geração de imagens: sem timers, sem dados reais, fora da tela
    private readonly MediaService _media = new();
    private readonly DispatcherTimer _mouseTimer;
    private readonly DispatcherTimer _infoTimer;
    private readonly List<(Border Hit, Rectangle Dot, DockSide Dock, EdgeAlign Align)> _markers = new();
    private FrameworkElement _view;   // tela visível agora (página ou configurações)
    private FrameworkElement _page;   // última página usada
    private DateTime _lastWheel;
    private FrameworkElement[] _pages = Array.Empty<FrameworkElement>();
    private readonly Dictionary<string, VolumeRow> _volumeRows = new();
    private bool _updatingVolumeUi;
    private bool _masterMuted;
    private MediaState _mediaState = MediaState.Empty;
    private bool _updatingProgress;
    private double _dpi = 1;
    private bool _blurOn;
    private bool _updatingAppearanceUi;
    private (int, int, int, int, int) _lastRegion;
    private Action? _pendingMove;       // mudança de posição/monitor aguardando a ilha recolher
    private DateTime _holdOpenUntil;
    private DateTime? _mouseLeftAt;
    private DateTime? _enteredZoneAt;   // quando o mouse encostou na pílula (atraso de abertura)
    private int _mouseTick;
    private bool _suppressed;           // escondida porque há um app em tela cheia
    private readonly DispatcherTimer _trimTimer;
    private string? _lastTrackKey;
    private bool _glowOn;
    private int _nudgeIndex;
    private readonly List<(Border Chip, int Value)> _delayChips = new();
    private readonly List<(Border Chip, int Value)> _monitorChips = new();
    private readonly List<(Border Chip, int Value)> _presetChips = new();
    private readonly List<(TextBlock Name, TextBlock Cpu, TextBlock Mem)> _processRows = new();

    // Timer
    private TimeSpan _timerDuration = TimeSpan.FromMinutes(25);
    private TimeSpan _timerLeft = TimeSpan.FromMinutes(25);
    private DateTime _timerEndsAt;
    private bool _timerRunning;
    private bool _timerDone;
    private IntPtr _hwnd;
    private int _infoTick;
    private bool _infoBusy;

    public MainWindow(bool demo = false)
    {
        _demo = demo;
        _settings = demo ? new AppSettings { Transient = true } : AppSettings.Load();
        InitializeComponent();
        _view = _page = MainView;
        _cardW.Snap(MainView.Width);
        _cardH.Snap(140); // estimativa; o tamanho real chega pelo SizeChanged
        BuildPositionMarkers();
        BuildPageDots();
        BuildAppearanceControls();
        BuildBehaviorControls();
        BuildProcessRows();
        BuildTimerPresets();
        UpdateTimerUi();

        // Recolhida há alguns segundos: devolve memória ao sistema.
        _trimTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _trimTimer.Tick += (_, _) =>
        {
            _trimTimer.Stop();
            if (_open.Value == 0 && _open.Target == 0) Native.TrimWorkingSet();
        };

        // Qualquer tela que mude de tamanho faz o cartão acompanhar.
        MainView.SizeChanged += OnViewSizeChanged;
        SystemView.SizeChanged += OnViewSizeChanged;
        VolumeView.SizeChanged += OnViewSizeChanged;
        TimerView.SizeChanged += OnViewSizeChanged;
        SettingsView.SizeChanged += OnViewSizeChanged;

        _mouseTimer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(30) };
        _mouseTimer.Tick += (_, _) => TrackMouse();

        _infoTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _infoTimer.Tick += (_, _) => UpdateIndicators();

        _media.Changed += state => Dispatcher.BeginInvoke(() => ApplyMedia(state));

        SystemEvents.DisplaySettingsChanged += OnDisplayChanged;
        Closed += (_, _) => SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;
    }

    private void OnDisplayChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(AnchorWindow);

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        // Fora do Alt+Tab e sem roubar o foco ao clicar.
        _hwnd = new WindowInteropHelper(this).Handle;
        long style = GetWindowLongPtr(_hwnd, GWL_EXSTYLE).ToInt64();
        SetWindowLongPtr(_hwnd, GWL_EXSTYLE, new IntPtr(style | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE));

        _dpi = VisualTreeHelper.GetDpi(this).DpiScaleX; // caches nítidos em telas com escala
        MainCache.RenderAtScale = SystemCache.RenderAtScale = VolumeCache.RenderAtScale =
            TimerCache.RenderAtScale = SettingsCache.RenderAtScale = _dpi;

        if (_demo)
        {
            ApplyAppearance();
            return;
        }

        AnchorWindow();
        ApplyAppearance();
        UpdateIndicators();
        InitVideo();
        InitBrowser();

        _mouseTimer.Start();
        _infoTimer.Start();
        _trimTimer.Start(); // a inicialização deixa muita memória de trabalho sobrando
        _ = _media.StartAsync();
    }

    // ---------- Posição ----------

    private bool IsVerticalDock => _settings.Dock is DockSide.Left or DockSide.Right;

    /// <summary>Volta para a posição padrão (centro da borda direita).</summary>
    public void ResetPosition() => RequestPosition(DockSide.Right, EdgeAlign.Center);

    /// <summary>Recolhe no lugar atual, muda de borda e reabre no novo lugar como prévia.</summary>
    private void RequestPosition(DockSide dock, EdgeAlign align)
    {
        if (dock == _settings.Dock && align == _settings.Align)
        {
            AnchorWindow();
            return;
        }

        UpdateMarkers(dock, align);
        RequestMove(() =>
        {
            _settings.Dock = dock;
            _settings.Align = align;
        });
    }

    /// <summary>Agenda uma mudança de lugar: ela é aplicada quando a ilha terminar de recolher.</summary>
    private void RequestMove(Action apply)
    {
        _pendingMove = apply;
        SetExpanded(false);
    }

    /// <summary>Encosta a janela transparente na borda/alinhamento configurados do monitor escolhido.</summary>
    private void AnchorWindow()
    {
        if (_demo) return; // no modo de imagens a janela fica fora da tela

        Rect area = SystemParameters.WorkArea;
        var displays = Native.GetDisplays();
        if (displays.Count > 0)
        {
            // Coordenadas do Windows em pixels → unidades do WPF.
            Native.Rect32 work = displays[Math.Clamp(_settings.Monitor, 0, displays.Count - 1)].WorkArea;
            area = new Rect(work.Left / _dpi, work.Top / _dpi,
                (work.Right - work.Left) / _dpi, (work.Bottom - work.Top) / _dpi);
        }

        Point origin = WindowOrigin(area);
        Left = origin.X;
        Top = origin.Y;

        Topmost = false;
        Topmost = true;
    }

    /// <summary>Canto superior esquerdo da janela para a borda/alinhamento atuais dentro de uma área de trabalho.</summary>
    private Point WindowOrigin(Rect area)
    {
        double Along(double start, double length) => _settings.Align switch
        {
            EdgeAlign.Start => start,
            EdgeAlign.Center => start + (length - WindowSize) / 2,
            _ => start + length - WindowSize,
        };

        double x = _settings.Dock switch
        {
            DockSide.Left => area.Left,
            DockSide.Right => area.Right - WindowSize,
            _ => Along(area.Left, area.Width),
        };
        double y = _settings.Dock switch
        {
            DockSide.Top => area.Top,
            DockSide.Bottom => area.Bottom - WindowSize,
            _ => Along(area.Top, area.Height),
        };
        return new Point(x, y);
    }

    /// <summary>Retângulo da ilha dentro da janela para um dado tamanho e afastamento da borda.</summary>
    private Rect IslandRect(double w, double h, double gap)
    {
        double Along(double size) => _settings.Align switch
        {
            EdgeAlign.Start => CornerInset,
            EdgeAlign.Center => (WindowSize - size) / 2,
            _ => WindowSize - CornerInset - size,
        };

        return _settings.Dock switch
        {
            DockSide.Left => new Rect(gap, Along(h), w, h),
            DockSide.Right => new Rect(WindowSize - gap - w, Along(h), w, h),
            DockSide.Top => new Rect(Along(w), gap, w, h),
            _ => new Rect(Along(w), WindowSize - gap - h, w, h),
        };
    }

    /// <summary>Ponto da ilha que fica parado enquanto ela cresce (0 = início, 1 = fim de cada eixo).</summary>
    private (double X, double Y) AnchorFactors()
    {
        double along = _settings.Align switch { EdgeAlign.Start => 0, EdgeAlign.Center => 0.5, _ => 1 };
        return _settings.Dock switch
        {
            DockSide.Left => (0, along),
            DockSide.Right => (1, along),
            DockSide.Top => (along, 0),
            _ => (along, 1),
        };
    }

    // ---------- Proximidade do mouse ----------

    private void TrackMouse()
    {
        if (_pendingMove is not null) return; // no meio de uma troca de posição

        if (++_mouseTick % 16 == 0) // a cada ~0,5 s
        {
            UpdateFullscreenState();
            TickVideo();
        }
        if (_suppressed) return;

        if (!GetCursorPos(out POINT cursor) || !GetWindowRect(_hwnd, out RECT win)) return;

        double scale = (win.Right - win.Left) / WindowSize;   // pixels físicos por DIP
        var mouse = new Point((cursor.X - win.Left) / scale, (cursor.Y - win.Top) / scale);

        if (_open.Target == 0)
        {
            Rect pill = IsVerticalDock
                ? IslandRect(PillThickness, PillLength, 0)
                : IslandRect(PillLength, PillThickness, 0);
            if (IsVerticalDock) pill.Inflate(2, 10); else pill.Inflate(10, 2);

            if (!pill.Contains(mouse))
            {
                _enteredZoneAt = null;
                return;
            }

            // Só abre se o mouse ficar um instante na borda (quem está só de passagem não dispara).
            _enteredZoneAt ??= DateTime.UtcNow;
            if ((DateTime.UtcNow - _enteredZoneAt.Value).TotalMilliseconds >= _settings.OpenDelayMs)
            {
                _enteredZoneAt = null;
                SetExpanded(true);
            }
            return;
        }

        Rect card = IslandRect(_cardW.Target, _cardH.Target, EdgeGap);
        card.Inflate(HoverPadding + EdgeGap, HoverPadding + EdgeGap);

        if (card.Contains(mouse) || DateTime.UtcNow < _holdOpenUntil || VideoPinned)
        {
            _mouseLeftAt = null;
        }
        else if (_mouseLeftAt is null)
        {
            _mouseLeftAt = DateTime.UtcNow;
        }
        else if (DateTime.UtcNow - _mouseLeftAt > CollapseDelay)
        {
            SetExpanded(false);
        }
    }

    private void SetExpanded(bool expanded)
    {
        _mouseLeftAt = null;
        _open.Target = expanded ? 1 : 0;
        if (expanded)
        {
            _trimTimer.Stop();
            UpdateIndicators();
        }
        UpdatePillIndicators();
        UpdateVideoPlacement(); // ao recolher, o vídeo some já no primeiro instante
        StartAnimation();
    }

    /// <summary>Abre o cartão sozinho por alguns segundos em uma tela específica (fim do timer).</summary>
    private void Peek(FrameworkElement view, double seconds)
    {
        if (_suppressed || _pendingMove is not null) return;
        if (_open.Target == 0 && !ReferenceEquals(_view, view)) ShowView(view, animate: false);

        var until = DateTime.UtcNow + TimeSpan.FromSeconds(seconds);
        if (until > _holdOpenUntil) _holdOpenUntil = until;
        if (_open.Target == 0) SetExpanded(true);
    }

    /// <summary>Esconde a ilha enquanto um jogo, vídeo ou apresentação ocupa a tela inteira.</summary>
    private void UpdateFullscreenState()
    {
        bool fullscreen = Native.IsFullscreenForeground(_hwnd);
        if (fullscreen == _suppressed) return;

        _suppressed = fullscreen;
        if (fullscreen)
        {
            _holdOpenUntil = default;
            _enteredZoneAt = null;
            if (_open.Target != 0) SetExpanded(false);
        }
        Root.Visibility = fullscreen ? Visibility.Hidden : Visibility.Visible;
        UpdateVideoPlacement();
    }

    // ---------- Telas ----------

    private void OnOpenSettings(object sender, RoutedEventArgs e)
    {
        StartupToggle.IsChecked = StartupManager.IsEnabled; // pode ter mudado pelo menu da bandeja
        ShowView(SettingsView, animate: true);
    }

    private void OnStartupToggleClick(object sender, RoutedEventArgs e)
    {
        bool wanted = StartupToggle.IsChecked == true;
        if (!StartupManager.SetEnabled(wanted))
            StartupToggle.IsChecked = StartupManager.IsEnabled; // não conseguiu gravar: mostra o estado real
    }
    private void OnCloseSettings(object sender, RoutedEventArgs e) => ShowView(_page, animate: true);

    /// <summary>Páginas são as telas do dia a dia (mídia, sistema, volume); a última usada fica lembrada.</summary>
    private void ShowPage(FrameworkElement page)
    {
        _page = page;
        ShowView(page, animate: true);
        UpdateIndicators();
    }

    /// <summary>Pontinhos de navegação no rodapé de cada página.</summary>
    private void BuildPageDots()
    {
        _pages = new FrameworkElement[] { MainView, SystemView, VolumeView, TimerView };
        string[] names = { "Mídia", "Sistema", "Volume", "Timer" };
        StackPanel[] hosts = { MainDots, SystemDots, VolumeDots, TimerDots };

        for (int host = 0; host < hosts.Length; host++)
        {
            for (int i = 0; i < _pages.Length; i++)
            {
                FrameworkElement target = _pages[i];
                var dot = new Border
                {
                    Style = (Style)FindResource("PageDot"),
                    ToolTip = names[i],
                    Child = new Ellipse { Width = 6, Height = 6, Fill = i == host ? Brushes.White : MarkerIdle },
                };
                if (i != host) dot.MouseLeftButtonUp += (_, _) => ShowPage(target);
                hosts[host].Children.Add(dot);
            }
        }
    }

    // Rodinha do mouse sobre o cartão alterna entre as páginas.
    protected override void OnPreviewMouseWheel(MouseWheelEventArgs e)
    {
        base.OnPreviewMouseWheel(e);
        if (ReferenceEquals(_view, SettingsView) || _open.Target == 0) return;
        if (DateTime.UtcNow - _lastWheel < TimeSpan.FromMilliseconds(300)) return;

        _lastWheel = DateTime.UtcNow;
        int index = Array.IndexOf(_pages, _page);
        int next = (index + (e.Delta < 0 ? 1 : -1) + _pages.Length) % _pages.Length;
        ShowPage(_pages[next]);
    }

    private void ShowView(FrameworkElement view, bool animate)
    {
        if (ReferenceEquals(view, _view)) return;

        FrameworkElement old = _view;
        _view = view;
        old.IsHitTestVisible = false;
        view.IsHitTestVisible = true;

        if (animate)
        {
            if (_demo)
            {
                BeginDemoFade(old, view); // mesmo fade, mas avançado quadro a quadro
            }
            else
            {
                old.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(110)));
                view.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(200))
                {
                    BeginTime = TimeSpan.FromMilliseconds(90),
                });
            }
            _cardW.Target = view.ActualWidth;
            _cardH.Target = view.ActualHeight;
            StartAnimation();
        }
        else
        {
            _demoFades.Clear();
            old.BeginAnimation(OpacityProperty, null);
            view.BeginAnimation(OpacityProperty, null);
            old.Opacity = 0;
            view.Opacity = 1;
            _cardW.Snap(view.ActualWidth);
            _cardH.Snap(view.ActualHeight);
            ApplyProgress();
        }
    }

    private void OnViewSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!ReferenceEquals(sender, _view)) return;

        if (_open.Value == 0 && _open.Target == 0)
        {
            // Recolhida: não há o que animar, só guarda o tamanho para a próxima abertura.
            _cardW.Snap(e.NewSize.Width);
            _cardH.Snap(e.NewSize.Height);
            return;
        }

        _cardW.Target = e.NewSize.Width;
        _cardH.Target = e.NewSize.Height;
        StartAnimation();
    }

    // ---------- Animação de mola ----------

    private void StartAnimation()
    {
        if (_animating) return;
        _animating = true;
        if (_demo) return; // no modo de imagens os quadros são avançados manualmente (Advance)
        _frameClock.Restart();
        CompositionTarget.Rendering += OnFrame;
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        double dt = Math.Min(_frameClock.Elapsed.TotalSeconds, 0.05);
        _frameClock.Restart();
        Advance(dt);
    }

    /// <summary>Avança as molas em <paramref name="dt"/> segundos e reposiciona tudo.</summary>
    private void Advance(double dt)
    {
        double openDamping = _open.Target > 0.5 ? DampingOpen : DampingClose;
        const double step = 1.0 / 240;
        for (double t = 0; t < dt; t += step)
        {
            double h = Math.Min(step, dt - t);
            _open.Step(h, Stiffness, openDamping);
            _cardW.Step(h, Stiffness, DampingResize);
            _cardH.Step(h, Stiffness, DampingResize);
        }

        bool settled = _open.TrySettle(0.0005) & _cardW.TrySettle(0.05) & _cardH.TrySettle(0.05);
        if (settled)
        {
            _animating = false;
            if (!_demo) CompositionTarget.Rendering -= OnFrame;
        }

        ApplyProgress();
        if (settled) OnSettled();
    }

    private void OnSettled()
    {
        if (_open.Value != 0) return;

        if (_pendingMove is { } applyMove)
        {
            // Totalmente recolhida: troca de lugar e reabre lá por alguns segundos.
            _pendingMove = null;
            applyMove();
            _settings.Save();
            AnchorWindow();
            UpdateMarkers(_settings.Dock, _settings.Align);
            UpdateBehaviorControls();
            ApplyProgress();
            _holdOpenUntil = DateTime.UtcNow + MovePreview;
            SetExpanded(true);
        }
        else
        {
            ShowView(_page, animate: false); // da próxima vez abre na última página, não nas configurações
            if (_timerDone)
            {
                _timerDone = false;
                UpdateTimerUi();
            }
            UpdatePillIndicators();
            _trimTimer.Stop();
            _trimTimer.Start();
        }
    }

    private void ApplyProgress()
    {
        double p = _open.Value;
        double clamped = Math.Clamp(p, 0, 1);

        // Tamanho usa o valor "cru" da mola para permitir o overshoot.
        (double pillW, double pillH) = IsVerticalDock ? (PillThickness, PillLength) : (PillLength, PillThickness);
        double width = Math.Max(4, pillW + (_cardW.Value - pillW) * p);
        double height = Math.Max(4, pillH + (_cardH.Value - pillH) * p);
        Rect rect = IslandRect(width, height, EdgeGap * clamped);

        Island.Width = width;
        Island.Height = height;
        Island.Margin = new Thickness(rect.X, rect.Y, 0, 0);
        double radius = PillRadius + (CardRadius - PillRadius) * clamped;
        IslandBg.CornerRadius = IslandSheen.CornerRadius = IslandStroke.CornerRadius = new CornerRadius(radius);
        if (_blurOn) UpdateBlurRegion(rect, radius);

        // A sombra é um bitmap em cache: só transformações, sem refazer o blur.
        double sx = width / ShadowCardW, sy = height / ShadowCardH;
        ShadowScale.ScaleX = sx;
        ShadowScale.ScaleY = sy;
        ShadowShift.X = rect.X - ShadowPad * sx;
        ShadowShift.Y = rect.Y - ShadowPad * sy;
        ShadowHost.Opacity = clamped;

        // O conteúdo fica preso ao mesmo ponto de âncora da ilha, então parece ser "revelado".
        (double fx, double fy) = AnchorFactors();
        PlaceView(MainView, width, height, fx, fy);
        PlaceView(SystemView, width, height, fx, fy);
        PlaceView(VolumeView, width, height, fx, fy);
        PlaceView(TimerView, width, height, fx, fy);
        PlaceView(SettingsView, width, height, fx, fy);
        PillLayer.Opacity = 1 - Math.Clamp(p * 4, 0, 1); // some logo no começo da abertura
        ViewHost.Opacity = Math.Clamp((p - 0.35) / 0.5, 0, 1);
        ViewHost.IsHitTestVisible = p > 0.9;
        UpdateVideoPlacement();
    }

    private static void PlaceView(FrameworkElement view, double width, double height, double fx, double fy)
    {
        var shift = (TranslateTransform)view.RenderTransform;
        shift.X = (width - view.ActualWidth) * fx;
        shift.Y = (height - view.ActualHeight) * fy;
    }

    // ---------- Configurações: seletor de posição ----------

    private void BuildPositionMarkers()
    {
        // Miniatura do monitor ocupa (12,12)–(168,100) dentro do PositionCanvas (180×112).
        const double left = 12, top = 12, w = 156, h = 88, inset = 7, hit = 22;
        double[] fractions = { 0.2, 0.5, 0.8 };

        foreach (DockSide dock in Enum.GetValues<DockSide>())
        {
            bool vertical = dock is DockSide.Left or DockSide.Right;
            for (int i = 0; i < 3; i++)
            {
                var align = (EdgeAlign)i;
                double cx = dock switch
                {
                    DockSide.Left => left + inset,
                    DockSide.Right => left + w - inset,
                    _ => left + w * fractions[i],
                };
                double cy = dock switch
                {
                    DockSide.Top => top + inset,
                    DockSide.Bottom => top + h - inset,
                    _ => top + h * fractions[i],
                };

                var dot = new Rectangle
                {
                    Width = vertical ? 5 : 16,
                    Height = vertical ? 16 : 5,
                    RadiusX = 2.5,
                    RadiusY = 2.5,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                var area = new Border
                {
                    Width = hit,
                    Height = hit,
                    Background = Brushes.Transparent,
                    Cursor = Cursors.Hand,
                    Child = dot,
                };
                Canvas.SetLeft(area, cx - hit / 2);
                Canvas.SetTop(area, cy - hit / 2);

                area.MouseEnter += (_, _) => { if (!IsSelected(dock, align)) dot.Fill = MarkerHover; };
                area.MouseLeave += (_, _) => { if (!IsSelected(dock, align)) dot.Fill = MarkerIdle; };
                area.MouseLeftButtonUp += (_, _) => RequestPosition(dock, align);

                PositionCanvas.Children.Add(area);
                _markers.Add((area, dot, dock, align));
            }
        }

        UpdateMarkers(_settings.Dock, _settings.Align);
    }

    private static readonly Brush MarkerIdle = Frozen("#555555");
    private static readonly Brush MarkerHover = Frozen("#A0A0A0");
    private static readonly Brush MarkerSelected = Brushes.White;
    private (DockSide Dock, EdgeAlign Align) _selectedMarker;

    private static Brush Frozen(string color)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
        brush.Freeze();
        return brush;
    }

    private bool IsSelected(DockSide dock, EdgeAlign align) => _selectedMarker == (dock, align);

    private void UpdateMarkers(DockSide dock, EdgeAlign align)
    {
        _selectedMarker = (dock, align);
        foreach (var marker in _markers)
            marker.Dot.Fill = IsSelected(marker.Dock, marker.Align) ? MarkerSelected : MarkerIdle;

        bool vertical = dock is DockSide.Left or DockSide.Right;
        string edge = dock switch
        {
            DockSide.Left => "Borda esquerda",
            DockSide.Right => "Borda direita",
            DockSide.Top => "Topo",
            _ => "Base",
        };
        string where = align switch
        {
            EdgeAlign.Start => vertical ? "em cima" : "à esquerda",
            EdgeAlign.Center => "centro",
            _ => vertical ? "embaixo" : "à direita",
        };
        PositionLabel.Text = $"{edge} · {where}";
    }

    // ---------- Pílula viva ----------

    /// <summary>Com a ilha recolhida: pulsa em verde se há música tocando; mostra o tempo restante se há timer.</summary>
    private void UpdatePillIndicators()
    {
        bool collapsed = _open.Target == 0;
        bool glow = collapsed && !_timerRunning && _mediaState.HasSession && _mediaState.IsPlaying;

        if (glow != _glowOn)
        {
            _glowOn = glow;
            if (glow && _demo)
            {
                PillGlow.Visibility = Visibility.Visible; // a opacidade é definida quadro a quadro
            }
            else if (glow)
            {
                // Poucos quadros por segundo: é um app de fundo, a pulsação não pode custar CPU.
                var pulse = new DoubleAnimation(0.3, 0.95, TimeSpan.FromSeconds(2))
                {
                    AutoReverse = true,
                    RepeatBehavior = RepeatBehavior.Forever,
                    EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
                };
                // Cada quadro redesenha a janela transparente inteira, então a taxa fica baixa de propósito:
                // medido, a pulsação custa cerca de 1% de um núcleo com música tocando.
                Timeline.SetDesiredFrameRate(pulse, 5);
                PillGlow.Visibility = Visibility.Visible;
                PillGlow.BeginAnimation(OpacityProperty, pulse);
            }
            else
            {
                PillGlow.BeginAnimation(OpacityProperty, null);
                PillGlow.Visibility = Visibility.Collapsed;
            }
        }

        PillTimer.Visibility = _timerRunning ? Visibility.Visible : Visibility.Collapsed;
        if (!_timerRunning) return;

        // A barra amarela encolhe conforme o tempo passa, ao longo do comprimento da pílula.
        double fraction = _timerDuration > TimeSpan.Zero
            ? Math.Clamp(_timerLeft.TotalSeconds / _timerDuration.TotalSeconds, 0, 1)
            : 0;
        double length = (PillLength - 3) * fraction;
        if (IsVerticalDock)
        {
            PillTimer.HorizontalAlignment = HorizontalAlignment.Stretch;
            PillTimer.VerticalAlignment = VerticalAlignment.Bottom;
            PillTimer.Width = double.NaN;
            PillTimer.Height = length;
        }
        else
        {
            PillTimer.HorizontalAlignment = HorizontalAlignment.Left;
            PillTimer.VerticalAlignment = VerticalAlignment.Stretch;
            PillTimer.Width = length;
            PillTimer.Height = double.NaN;
        }
    }

    // ---------- Timer ----------

    private void BuildTimerPresets()
    {
        foreach (int minutes in new[] { 5, 15, 25, 50 })
        {
            Border chip = MakeChip($"{minutes} min", () =>
            {
                _timerDuration = _timerLeft = TimeSpan.FromMinutes(minutes);
                _timerRunning = false;
                _timerDone = false;
                UpdateTimerUi();
            });
            TimerPresets.Children.Add(chip);
            _presetChips.Add((chip, minutes));
        }
    }

    private void OnTimerToggle(object sender, RoutedEventArgs e)
    {
        if (_timerRunning)
        {
            _timerLeft = _timerEndsAt - DateTime.UtcNow;
            _timerRunning = false;
        }
        else
        {
            if (_timerLeft <= TimeSpan.Zero) _timerLeft = _timerDuration;
            _timerEndsAt = DateTime.UtcNow + _timerLeft;
            _timerRunning = true;
        }
        _timerDone = false;
        UpdateTimerUi();
    }

    private void OnTimerReset(object sender, RoutedEventArgs e)
    {
        _timerRunning = false;
        _timerDone = false;
        _timerLeft = _timerDuration;
        UpdateTimerUi();
    }

    /// <summary>Chamado uma vez por segundo.</summary>
    private void TickTimer()
    {
        if (!_timerRunning) return;

        _timerLeft = _timerEndsAt - DateTime.UtcNow;
        if (_timerLeft <= TimeSpan.Zero)
        {
            _timerRunning = false;
            _timerDone = true;
            _timerLeft = _timerDuration;
            UpdateTimerUi();
            Native.PlayAlert();
            Peek(TimerView, 6);
            return;
        }
        UpdateTimerUi();
    }

    private void UpdateTimerUi()
    {
        var shown = TimeSpan.FromSeconds(Math.Ceiling(Math.Max(0, _timerLeft.TotalSeconds)));
        SetText(TimerText, _timerDone ? "00:00" : shown.ToString(shown.TotalHours >= 1 ? @"h\:mm\:ss" : @"mm\:ss"));
        SetText(TimerTitle, _timerDone ? "Tempo esgotado" : "Timer");
        TimerStartButton.Content = _timerRunning ? "" : "";

        foreach (var (chip, minutes) in _presetChips)
            StyleChip(chip, Math.Abs(_timerDuration.TotalMinutes - minutes) < 0.01);

        UpdatePillIndicators();
    }

    // ---------- Configurações: comportamento ----------

    private Border MakeChip(string text, Action onClick)
    {
        var chip = new Border
        {
            Height = 24,
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(10, 0, 10, 0),
            Margin = new Thickness(4, 0, 0, 0),
            Cursor = Cursors.Hand,
            Child = new TextBlock { Text = text, FontSize = 11, VerticalAlignment = VerticalAlignment.Center },
        };
        chip.MouseLeftButtonUp += (_, _) => onClick();
        return chip;
    }

    private static void StyleChip(Border chip, bool selected)
    {
        chip.Background = selected ? Brushes.White : ChipIdle;
        var label = (TextBlock)chip.Child;
        label.Foreground = selected ? Brushes.Black : Brushes.White;
        label.FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal;
    }

    private void BuildBehaviorControls()
    {
        foreach (var (label, ms) in new[] { ("Imediata", 0), ("Curta", 150), ("Longa", 400) })
        {
            Border chip = MakeChip(label, () =>
            {
                _settings.OpenDelayMs = ms;
                _settings.Save();
                UpdateBehaviorControls();
            });
            DelayChips.Children.Add(chip);
            _delayChips.Add((chip, ms));
        }

        int monitors = Native.GetDisplays().Count;
        MonitorRow.Visibility = monitors > 1 ? Visibility.Visible : Visibility.Collapsed;
        for (int i = 0; i < monitors && monitors > 1; i++)
        {
            int index = i;
            Border chip = MakeChip(i == 0 ? "Principal" : (i + 1).ToString(), () =>
            {
                if (index != _settings.Monitor) RequestMove(() => _settings.Monitor = index);
            });
            MonitorChips.Children.Add(chip);
            _monitorChips.Add((chip, i));
        }

        UpdateBehaviorControls();
    }

    private void UpdateBehaviorControls()
    {
        // Valores gravados que não batem com nenhum botão caem no mais próximo.
        int delay = _settings.OpenDelayMs <= 75 ? 0 : _settings.OpenDelayMs <= 275 ? 150 : 400;
        foreach (var (chip, ms) in _delayChips) StyleChip(chip, ms == delay);
        foreach (var (chip, index) in _monitorChips) StyleChip(chip, index == _settings.Monitor);
        PeekToggle.IsChecked = _settings.NudgeOnTrackChange;
        VideoToggle.IsChecked = _settings.VideoInIsland;
    }

    private void OnPeekToggleClick(object sender, RoutedEventArgs e)
    {
        _settings.NudgeOnTrackChange = PeekToggle.IsChecked == true;
        _settings.Save();
    }

    // ---------- Configurações: aparência ----------

    // Vidro/Fosco estão desligados: no teste, o desfoque do DWM cobriu o quadrado inteiro da janela
    // (480×480) em vez de seguir o formato da ilha — o recorte por SetWindowRgn não é respeitado
    // em janelas com AllowsTransparency. Reativar só depois de corrigir isso.
    private static readonly bool BlurEffectsEnabled = false;

    private static readonly (IslandEffect Effect, string Label)[] Effects = BlurEffectsEnabled
        ? new[]
        {
            (IslandEffect.Solid, "Sólido"),
            (IslandEffect.Glass, "Vidro"),
            (IslandEffect.Frosted, "Fosco"),
        }
        : Array.Empty<(IslandEffect, string)>();

    private static readonly (string Hex, string Name)[] Palette =
    {
        ("#121212", "Preto"),
        ("#262A33", "Grafite"),
        ("#12243F", "Azul"),
        ("#2A1B45", "Roxo"),
        ("#10352B", "Verde"),
        ("#3D1620", "Vinho"),
    };

    private readonly List<(Border Chip, TextBlock Label, IslandEffect Effect)> _effectChips = new();
    private readonly List<(Ellipse Dot, string Hex)> _swatches = new();
    private static readonly Brush ChipIdle = Frozen("#1FFFFFFF");

    private void BuildAppearanceControls()
    {
        EffectChips.Visibility = Effects.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        foreach (var (effect, label) in Effects)
        {
            var text = new TextBlock
            {
                Text = label,
                FontSize = 11,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var chip = new Border
            {
                Height = 26,
                CornerRadius = new CornerRadius(13),
                Margin = new Thickness(2, 0, 2, 0),
                Cursor = Cursors.Hand,
                Child = text,
            };
            chip.MouseLeftButtonUp += (_, _) =>
            {
                // Vidro/Fosco só aparecem com o fundo transparente: sugere um valor ao trocar de efeito.
                bool glass = effect is IslandEffect.Glass or IslandEffect.Frosted;
                if (glass && _settings.Transparency < 0.3)
                    _settings.Transparency = effect == IslandEffect.Glass ? 0.65 : 0.5;
                else if (!glass && _settings.Effect != IslandEffect.Solid)
                    _settings.Transparency = 0.06;

                _settings.Effect = effect;
                _settings.Save();
                ApplyAppearance();
            };
            EffectChips.Children.Add(chip);
            _effectChips.Add((chip, text, effect));
        }

        foreach (var (hex, name) in Palette)
        {
            var dot = new Ellipse { Width = 20, Height = 20, Fill = Frozen(hex) };
            var area = new Border
            {
                Width = 28,
                Height = 28,
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand,
                ToolTip = name,
                Child = dot,
            };
            area.MouseLeftButtonUp += (_, _) =>
            {
                _settings.Color = hex;
                _settings.Save();
                ApplyAppearance();
            };
            ColorSwatches.Children.Add(area);
            _swatches.Add((dot, hex));
        }
    }

    /// <summary>Aplica efeito e cor de fundo escolhidos e atualiza a seleção nas configurações.</summary>
    private void ApplyAppearance()
    {
        Color color;
        try { color = (Color)ColorConverter.ConvertFromString(_settings.Color); }
        catch { color = Color.FromRgb(0x12, 0x12, 0x12); }

        IslandEffect effect = BlurEffectsEnabled ? _settings.Effect : IslandEffect.Solid;
        double transparency = Math.Clamp(_settings.Transparency, 0, 0.85);
        byte alpha = (byte)Math.Round(255 * (1 - transparency));
        IslandBg.Background = new SolidColorBrush(Color.FromArgb(alpha, color.R, color.G, color.B));

        _updatingAppearanceUi = true;
        TransparencySlider.Value = transparency * 100;
        _updatingAppearanceUi = false;
        TransparencyText.Text = $"{transparency * 100:0}%";

        bool glassy = effect is IslandEffect.Glass or IslandEffect.Frosted;
        IslandStroke.BorderBrush = (Brush)FindResource(glassy ? "GlassStroke" : "PlainStroke");
        IslandSheen.Visibility = glassy ? Visibility.Visible : Visibility.Collapsed;

        // A sombra é um bloco opaco atrás do cartão; apareceria através de um fundo transparente.
        ShadowHost.Visibility = effect == IslandEffect.Solid && transparency <= 0.1
            ? Visibility.Visible
            : Visibility.Collapsed;

        SetBlur(effect switch
        {
            IslandEffect.Glass => AccentBlurBehind,
            IslandEffect.Frosted => AccentAcrylic,
            _ => AccentDisabled,
        });

        foreach (var (chip, label, chipEffect) in _effectChips)
        {
            bool selected = chipEffect == effect;
            chip.Background = selected ? Brushes.White : ChipIdle;
            label.Foreground = selected ? Brushes.Black : Brushes.White;
            label.FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal;
        }
        foreach (var (dot, hex) in _swatches)
        {
            bool selected = string.Equals(hex, _settings.Color, StringComparison.OrdinalIgnoreCase);
            dot.Stroke = selected ? Brushes.White : MarkerIdle;
            dot.StrokeThickness = selected ? 2 : 1;
        }

        ApplyProgress();
    }

    private void OnTransparencyChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_updatingAppearanceUi) return;
        _settings.Transparency = e.NewValue / 100;
        ApplyAppearance(); // ao vivo enquanto arrasta; grava no disco só ao soltar
    }

    private void OnTransparencyReleased(object sender, MouseButtonEventArgs e) => _settings.Save();

    /// <summary>
    /// Liga/desliga o desfoque do DWM atrás da janela. Ele vale para a janela inteira,
    /// então a região da janela é recortada no formato da ilha a cada quadro (UpdateBlurRegion).
    /// </summary>
    private void SetBlur(int accentState)
    {
        if (_hwnd == IntPtr.Zero) return;

        var policy = new AccentPolicy { AccentState = accentState, GradientColor = 0x01000000 };
        IntPtr buffer = Marshal.AllocHGlobal(Marshal.SizeOf<AccentPolicy>());
        try
        {
            Marshal.StructureToPtr(policy, buffer, false);
            var data = new WindowCompositionAttributeData
            {
                Attribute = WCA_ACCENT_POLICY,
                Data = buffer,
                SizeOfData = Marshal.SizeOf<AccentPolicy>(),
            };
            SetWindowCompositionAttribute(_hwnd, ref data);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }

        _blurOn = accentState != AccentDisabled;
        _lastRegion = default;
        if (!_blurOn) SetWindowRgn(_hwnd, IntPtr.Zero, true);
    }

    private void UpdateBlurRegion(Rect island, double radius)
    {
        int left = (int)Math.Round(island.X * _dpi);
        int top = (int)Math.Round(island.Y * _dpi);
        int right = (int)Math.Round(island.Right * _dpi);
        int bottom = (int)Math.Round(island.Bottom * _dpi);
        int diameter = (int)Math.Round(radius * 2 * _dpi);

        var region = (left, top, right, bottom, diameter);
        if (region == _lastRegion) return;
        _lastRegion = region;

        // O sistema passa a ser dono da região após SetWindowRgn (não liberar aqui).
        SetWindowRgn(_hwnd, CreateRoundRectRgn(left, top, right + 1, bottom + 1, diameter, diameter), true);
    }

    // ---------- Conteúdo ----------

    private void UpdateIndicators()
    {
        if (_demo) return; // o modo de imagens usa só dados de exemplo

        SetText(ClockText, DateTime.Now.ToString("HH:mm"));
        if (_open.Target != 0 && ReferenceEquals(_view, MainView)) UpdateProgress();
        TickTimer();

        // Recolhido: consulta o sistema só a cada 5 s. A leitura roda fora da thread
        // da interface para nunca travar a animação.
        bool due = _open.Target != 0 || _infoTick++ % 5 == 0;
        if (!due || _infoBusy) return;

        _infoBusy = true;
        bool wantMixer = _open.Target != 0 && ReferenceEquals(_view, VolumeView);
        bool wantDetails = _open.Target != 0 && ReferenceEquals(_view, SystemView);
        Task.Run(() =>
        {
            var battery = SystemInfo.GetBattery();
            var volume = SystemInfo.GetVolume();
            var metrics = SystemInfo.GetMetrics(wantDetails);
            var mixer = wantMixer ? AudioMixer.GetSnapshot() : null;
            Dispatcher.BeginInvoke(() =>
            {
                _infoBusy = false;
                ApplyIndicators(battery, volume);
                ApplyMetrics(metrics);
                if (mixer is not null) ApplyMixer(mixer);
            });
        });
    }

    // ---------- Página de volume ----------

    private sealed record VolumeRow(Grid Root, Slider Slider, TextBlock Percent)
    {
        public bool Muted { get; set; }
    }

    private void ApplyMixer(MixerSnapshot mixer)
    {
        _updatingVolumeUi = true;
        try
        {
            _masterMuted = mixer.MasterMuted;
            MasterMuteButton.Content = _masterMuted ? "" : "";
            if (!MasterSlider.IsMouseCaptureWithin) MasterSlider.Value = mixer.MasterLevel * 100;
            SetText(MasterPercent, _masterMuted ? "Mudo" : $"{MasterSlider.Value:0}%");

            // Remove apps que pararam de emitir áudio e cria linhas para os novos.
            var keys = new HashSet<string>();
            foreach (var app in mixer.Apps) keys.Add(app.Key);
            foreach (string gone in new List<string>(_volumeRows.Keys))
                if (!keys.Contains(gone)) _volumeRows.Remove(gone);

            bool orderChanged = AppVolumeList.Children.Count != mixer.Apps.Count;
            for (int i = 0; i < mixer.Apps.Count; i++)
            {
                AppVolume app = mixer.Apps[i];
                if (!_volumeRows.TryGetValue(app.Key, out VolumeRow? row))
                {
                    row = CreateVolumeRow(app);
                    _volumeRows[app.Key] = row;
                    orderChanged = true;
                }
                else if (!orderChanged && !ReferenceEquals(AppVolumeList.Children[i], row.Root))
                {
                    orderChanged = true;
                }

                row.Muted = app.Muted;
                row.Root.Opacity = app.Muted ? 0.4 : 1;
                if (!row.Slider.IsMouseCaptureWithin) row.Slider.Value = app.Level * 100;
                SetText(row.Percent, app.Muted ? "Mudo" : $"{row.Slider.Value:0}%");
            }

            if (orderChanged)
            {
                AppVolumeList.Children.Clear();
                foreach (var app in mixer.Apps) AppVolumeList.Children.Add(_volumeRows[app.Key].Root);
            }

            NoAppsText.Visibility = mixer.Apps.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        finally
        {
            _updatingVolumeUi = false;
        }
    }

    private VolumeRow CreateVolumeRow(AppVolume app)
    {
        var root = new Grid { Height = 28 };
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(112) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(38) });

        // Ícone do app (ou um alto-falante genérico); clicar silencia só esse app.
        UIElement glyph = app.Icon is not null
            ? new Image { Source = app.Icon, Width = 18, Height = 18 }
            : new TextBlock
            {
                Text = "",
                FontFamily = (FontFamily)FindResource("IconFont"),
                FontSize = 14,
                Foreground = (Brush)FindResource("Muted"),
                VerticalAlignment = VerticalAlignment.Center,
            };
        var iconArea = new Border
        {
            Width = 24,
            Height = 26,
            Background = Brushes.Transparent,
            Cursor = Cursors.Hand,
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(-3, 0, 0, 0),
            ToolTip = "Silenciar / reativar",
            Child = glyph,
        };

        var name = new TextBlock
        {
            Text = app.Name,
            ToolTip = app.Name,
            Foreground = Brushes.White,
            FontSize = 12,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0),
        };
        var slider = new Slider { Style = (Style)FindResource("VolumeSlider") };
        var percent = new TextBlock
        {
            Foreground = (Brush)FindResource("Muted"),
            FontSize = 11,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
        };

        Grid.SetColumn(name, 1);
        Grid.SetColumn(slider, 2);
        Grid.SetColumn(percent, 3);
        root.Children.Add(iconArea);
        root.Children.Add(name);
        root.Children.Add(slider);
        root.Children.Add(percent);

        var row = new VolumeRow(root, slider, percent);
        string key = app.Key;

        slider.ValueChanged += (_, e) =>
        {
            if (_updatingVolumeUi) return;
            if (!row.Muted) percent.Text = $"{e.NewValue:0}%";
            AudioMixer.SetApp(key, e.NewValue / 100);
        };
        iconArea.MouseLeftButtonUp += (_, _) =>
        {
            row.Muted = !row.Muted;
            root.Opacity = row.Muted ? 0.4 : 1;
            percent.Text = row.Muted ? "Mudo" : $"{slider.Value:0}%";
            AudioMixer.SetAppMute(key, row.Muted);
        };

        return row;
    }

    private void OnMasterSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_updatingVolumeUi) return;
        if (!_masterMuted) MasterPercent.Text = $"{e.NewValue:0}%";
        AudioMixer.SetMaster(e.NewValue / 100);
    }

    private void OnMasterMuteClick(object sender, RoutedEventArgs e)
    {
        _masterMuted = !_masterMuted;
        MasterMuteButton.Content = _masterMuted ? "" : "";
        MasterPercent.Text = _masterMuted ? "Mudo" : $"{MasterSlider.Value:0}%";
        AudioMixer.SetMasterMute(_masterMuted);
    }

    private void ApplyMetrics(SystemMetrics m)
    {
        SetRing(CpuRing, CpuText, m.CpuPercent);
        SetText(CpuDetail, $"{Environment.ProcessorCount} núcleos");

        double memPercent = m.MemTotalGb > 0 ? 100 * m.MemUsedGb / m.MemTotalGb : 0;
        SetRing(MemRing, MemText, memPercent);
        SetText(MemDetail, $"{m.MemUsedGb:0.0} / {m.MemTotalGb:0} GB");

        double diskPercent = m.DiskTotalGb > 0 ? 100 * (m.DiskTotalGb - m.DiskFreeGb) / m.DiskTotalGb : 0;
        SetRing(DiskRing, DiskText, diskPercent);
        SetText(DiskLabel, string.IsNullOrEmpty(m.DiskName) ? "Disco" : $"Disco {m.DiskName}");
        SetText(DiskDetail, $"{m.DiskFreeGb:0} GB livres");

        if (m.TemperatureC is double temp)
        {
            SetText(TempText, $"{temp:0} °C");
            TempPanel.Visibility = Visibility.Visible;
        }
        else
        {
            TempPanel.Visibility = Visibility.Collapsed;
        }

        if (!m.HasDetails) return;

        SetText(NetDownText, FormatRate(m.DownloadBytesPerSecond));
        SetText(NetUpText, FormatRate(m.UploadBytesPerSecond));
        for (int i = 0; i < _processRows.Count; i++)
        {
            var (name, cpu, mem) = _processRows[i];
            bool has = i < m.TopProcesses.Count;
            SetText(name, has ? m.TopProcesses[i].Name : "");
            SetText(cpu, has ? $"{m.TopProcesses[i].CpuPercent:0.0}%" : "");
            SetText(mem, has ? FormatMemory(m.TopProcesses[i].MemoryMb) : "");
        }
    }

    private static string FormatRate(double bytesPerSecond) => bytesPerSecond >= 1024 * 1024
        ? $"{bytesPerSecond / (1024 * 1024):0.0} MB/s"
        : $"{bytesPerSecond / 1024:0} KB/s";

    private static string FormatMemory(double megabytes) =>
        megabytes >= 1024 ? $"{megabytes / 1024:0.0} GB" : $"{megabytes:0} MB";

    /// <summary>Três linhas fixas (nome | CPU | memória) para os processos mais pesados.</summary>
    private void BuildProcessRows()
    {
        var muted = (Brush)FindResource("Muted");
        for (int i = 0; i < 3; i++)
        {
            var row = new Grid { Height = 20 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(52) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(62) });

            var name = new TextBlock
            {
                Foreground = Brushes.White,
                FontSize = 11.5,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var cpu = new TextBlock
            {
                Foreground = muted,
                FontSize = 11,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var mem = new TextBlock
            {
                Foreground = muted,
                FontSize = 11,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(cpu, 1);
            Grid.SetColumn(mem, 2);
            row.Children.Add(name);
            row.Children.Add(cpu);
            row.Children.Add(mem);

            ProcessList.Children.Add(row);
            _processRows.Add((name, cpu, mem));
        }
    }

    /// <summary>Preenche o anel (traço tracejado: um único traço com o comprimento do percentual).</summary>
    private static void SetRing(Ellipse ring, TextBlock label, double percent)
    {
        string text = $"{percent:0}%";
        if (label.Text == text) return;
        label.Text = text;

        // Comprimentos em unidades de espessura do traço; as pontas arredondadas somam 1 unidade.
        double circumference = Math.PI * (54 - ring.StrokeThickness) / ring.StrokeThickness;
        double length = circumference * Math.Clamp(percent, 0, 100) / 100 - 1;
        ring.Visibility = length > 0 ? Visibility.Visible : Visibility.Hidden;
        if (length > 0) ring.StrokeDashArray = new DoubleCollection { length, 1000 };
    }

    private void ApplyIndicators((int Percent, bool Charging)? battery, (int Percent, bool Muted)? volumeInfo)
    {
        if (battery is var (percent, charging))
        {
            int level = Math.Clamp((int)Math.Round(percent / 10.0), 0, 10);
            int glyph = level == 10
                ? (charging ? 0xEA93 : 0xE83F)
                : (charging ? 0xE85A : 0xE850) + level;
            SetText(BatteryIcon, ((char)glyph).ToString());
            SetText(BatteryText, $"{percent}%");
            BatteryPanel.Visibility = Visibility.Visible;
        }
        else
        {
            BatteryPanel.Visibility = Visibility.Collapsed;
        }

        if (volumeInfo is var (volume, muted))
        {
            SetText(VolumeIcon, muted ? "" : "");
            SetText(VolumeText, muted ? "Mudo" : $"{volume}%");
            VolumePanel.Visibility = Visibility.Visible;
        }
        else
        {
            VolumePanel.Visibility = Visibility.Collapsed;
        }
    }

    // Evita invalidar o cache do conteúdo quando o valor não mudou.
    private static void SetText(TextBlock block, string text)
    {
        if (block.Text != text) block.Text = text;
    }

    private void ApplyMedia(MediaState state)
    {
        PrevButton.IsEnabled = PlayButton.IsEnabled = NextButton.IsEnabled = state.HasSession;
        PlayButton.Content = state.IsPlaying ? "" : "";

        if (state.HasSession)
        {
            TitleText.Text = string.IsNullOrWhiteSpace(state.Title) ? "Mídia sem título" : state.Title;
            ArtistText.Text = state.Artist;
            ArtistText.Visibility = string.IsNullOrWhiteSpace(state.Artist) ? Visibility.Collapsed : Visibility.Visible;
        }
        else
        {
            TitleText.Text = "Nada tocando";
            ArtistText.Text = "Inicie uma música ou vídeo";
            ArtistText.Visibility = Visibility.Visible;
        }

        if (!ReferenceEquals(ArtBrush.ImageSource, state.Art)) ArtBrush.ImageSource = state.Art;
        ArtBorder.Visibility = state.Art is null ? Visibility.Collapsed : Visibility.Visible;

        // Com mais de uma fonte aberta, mostra de qual app vem e oferece a troca.
        bool manySources = state.HasSession && state.SourceCount > 1;
        SourceButton.Visibility = manySources ? Visibility.Visible : Visibility.Collapsed;
        SourceButton.ToolTip = $"Fonte: {state.SourceName} (clique para trocar)";
        if (manySources && state.SourceName.Length > 0)
        {
            ArtistText.Text = string.IsNullOrWhiteSpace(state.Artist)
                ? state.SourceName
                : $"{state.Artist} · {state.SourceName}";
            ArtistText.Visibility = Visibility.Visible;
        }

        _mediaState = state;
        UpdateProgress();
        UpdatePillIndicators();

        // Faixa nova tocando: a pílula dá um aviso discreto, sem abrir o cartão
        // (não vale para a primeira leitura ao iniciar o app).
        string trackKey = state.HasSession ? $"{state.Title}\n{state.Artist}" : "";
        bool newTrack = _lastTrackKey is not null && trackKey != _lastTrackKey
                        && state.IsPlaying && !string.IsNullOrWhiteSpace(state.Title);
        _lastTrackKey = trackKey;
        if (newTrack && _settings.NudgeOnTrackChange) NudgePill();
    }

    /// <summary>
    /// Aviso sutil com a ilha recolhida: alterna entre pulinho, vibrada e esticada, com um flash rápido.
    /// Nada abre e nada recebe foco; são só transformações visuais na pílula.
    /// </summary>
    private void NudgePill()
    {
        if (_suppressed || _open.Target != 0 || _open.Value != 0) return;

        bool vertical = IsVerticalDock;
        double inward = _settings.Dock is DockSide.Right or DockSide.Bottom ? -1 : 1; // para dentro da tela
        static KeyTime At(double ms) => KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(ms));

        var frames = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
        switch (_nudgeIndex++ % 3)
        {
            case 0: // pulinho: afasta da borda e volta quicando
                frames.KeyFrames.Add(new EasingDoubleKeyFrame(12 * inward, At(110), new CubicEase { EasingMode = EasingMode.EaseOut }));
                frames.KeyFrames.Add(new EasingDoubleKeyFrame(0, At(700), new BounceEase { Bounces = 2, Bounciness = 2.2, EasingMode = EasingMode.EaseOut }));
                NudgeShift.BeginAnimation(vertical ? TranslateTransform.XProperty : TranslateTransform.YProperty, frames);
                break;

            case 1: // vibrada: treme ao longo da borda, perdendo força
                double[] offsets = { -4, 4, -3, 3, -1.5, 0 };
                for (int i = 0; i < offsets.Length; i++)
                    frames.KeyFrames.Add(new LinearDoubleKeyFrame(offsets[i], At(70 * (i + 1))));
                NudgeShift.BeginAnimation(vertical ? TranslateTransform.YProperty : TranslateTransform.XProperty, frames);
                break;

            default: // esticada: cresce no comprimento e volta como elástico
                frames.KeyFrames.Add(new EasingDoubleKeyFrame(1.35, At(140), new CubicEase { EasingMode = EasingMode.EaseOut }));
                frames.KeyFrames.Add(new EasingDoubleKeyFrame(1, At(750), new ElasticEase { Oscillations = 2, Springiness = 4, EasingMode = EasingMode.EaseOut }));
                NudgeScale.BeginAnimation(vertical ? ScaleTransform.ScaleYProperty : ScaleTransform.ScaleXProperty, frames);
                break;
        }

        var flash = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
        flash.KeyFrames.Add(new LinearDoubleKeyFrame(0.9, At(100)));
        flash.KeyFrames.Add(new EasingDoubleKeyFrame(0, At(750), new CubicEase { EasingMode = EasingMode.EaseOut }));
        PillFlash.BeginAnimation(OpacityProperty, flash);
    }

    private void OnCycleSource(object sender, RoutedEventArgs e) => _media.CycleSource();

    // ---------- Progresso da faixa ----------

    private void UpdateProgress()
    {
        MediaState state = _mediaState;
        bool hasTimeline = state.HasSession && state.Duration > TimeSpan.FromSeconds(1);
        ProgressPanel.Visibility = hasTimeline ? Visibility.Visible : Visibility.Collapsed;
        if (!hasTimeline) return;

        ProgressSlider.IsHitTestVisible = state.CanSeek;
        SetText(DurationText, FormatTime(state.Duration));
        if (ProgressSlider.IsMouseCaptureWithin) return; // usuário arrastando

        _updatingProgress = true;
        ProgressSlider.Maximum = state.Duration.TotalSeconds;
        ProgressSlider.Value = state.CurrentPosition().TotalSeconds;
        _updatingProgress = false;
        SetText(ElapsedText, FormatTime(TimeSpan.FromSeconds(ProgressSlider.Value)));
    }

    private void OnProgressSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_updatingProgress) return;
        ElapsedText.Text = FormatTime(TimeSpan.FromSeconds(e.NewValue)); // prévia enquanto arrasta
    }

    private void OnProgressSliderReleased(object sender, MouseButtonEventArgs e)
    {
        if (!_mediaState.CanSeek) return;

        var target = TimeSpan.FromSeconds(ProgressSlider.Value);
        _media.Seek(target);

        // Assume a nova posição até o app de mídia confirmar, para a barra não voltar por um instante.
        _mediaState = _mediaState with
        {
            Position = _mediaState.Start + target,
            LastUpdated = DateTimeOffset.UtcNow,
        };
    }

    private static string FormatTime(TimeSpan time) =>
        time.TotalHours >= 1 ? time.ToString(@"h\:mm\:ss") : time.ToString(@"m\:ss");

    private void OnPrevious(object sender, RoutedEventArgs e) => _media.Previous();
    private void OnPlayPause(object sender, RoutedEventArgs e) => _media.TogglePlayPause();
    private void OnNext(object sender, RoutedEventArgs e) => _media.Next();

    // ---------- Mola ----------

    private sealed class Spring
    {
        public double Value, Velocity, Target;

        public void Snap(double value)
        {
            Value = Target = value;
            Velocity = 0;
        }

        public void Step(double dt, double stiffness, double damping)
        {
            Velocity += (stiffness * (Target - Value) - damping * Velocity) * dt;
            Value += Velocity * dt;
        }

        public bool TrySettle(double epsilon)
        {
            if (Math.Abs(Target - Value) >= epsilon || Math.Abs(Velocity) >= epsilon * 10) return false;
            Value = Target;
            Velocity = 0;
            return true;
        }
    }

    // ---------- Win32 ----------

    private const int GWL_EXSTYLE = -20;
    private const long WS_EX_TOOLWINDOW = 0x00000080;
    private const long WS_EX_NOACTIVATE = 0x08000000;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    private const int WCA_ACCENT_POLICY = 19;
    private const int AccentDisabled = 0, AccentBlurBehind = 3, AccentAcrylic = 4;

    [StructLayout(LayoutKind.Sequential)]
    private struct AccentPolicy
    {
        public int AccentState, AccentFlags;
        public uint GradientColor;
        public int AnimationId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowCompositionAttributeData
    {
        public int Attribute;
        public IntPtr Data;
        public int SizeOfData;
    }

    [DllImport("user32.dll")]
    private static extern int SetWindowCompositionAttribute(IntPtr hwnd, ref WindowCompositionAttributeData data);

    [DllImport("user32.dll")]
    private static extern int SetWindowRgn(IntPtr hwnd, IntPtr region, bool redraw);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateRoundRectRgn(int left, int top, int right, int bottom, int width, int height);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT point);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value);
}
