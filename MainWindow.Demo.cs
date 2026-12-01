using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DynamicIsland;

/// <summary>
/// Gera os quadros da animação de demonstração do README (<c>DynamicIsland.exe --demo pasta</c>).
/// Um roteiro conduz a interface de verdade — as mesmas molas e telas do app — fora da tela, com dados
/// de exemplo, e compõe cada quadro sobre uma área de trabalho fictícia com um cursor desenhado.
/// Nenhuma ação do roteiro altera o sistema: volume, preferências e posição real não são tocados.
/// </summary>
public partial class MainWindow
{
    private const double DeskW = 800, DeskH = 520, TaskbarH = 40; // área de trabalho fictícia (DIPs)
    private const double DemoScale = 1.2;
    private const int DemoFps = 20;

    private readonly List<(UIElement Element, double From, double To, double Start, double Duration)> _demoFades = new();
    private string _demoDirectory = "";
    private int _demoFrame;
    private double _demoTime;
    private Point _cursor = new(330, 300);
    private double _clickAge = -1;
    private string _caption = "";

    private static readonly Typeface DemoFont = new("Segoe UI Variable Display, Segoe UI");

    // ---------- Roteiro ----------

    public void RenderDemo(string directory)
    {
        _demoDirectory = directory;
        Directory.CreateDirectory(directory);
        MainCache.RenderAtScale = SystemCache.RenderAtScale = VolumeCache.RenderAtScale =
            TimerCache.RenderAtScale = SettingsCache.RenderAtScale = DemoScale;

        FillDemoData();
        _mediaState = _mediaState with { LastUpdated = default }; // posição da faixa controlada pelo roteiro
        ApplyProgress();
        UpdatePillIndicators();
        UpdateLayout();

        // 1. Recolhida na borda; o mouse encosta e o cartão abre.
        _caption = "Fica escondida na borda da tela";
        Run(1.0);
        MoveCursor(PillPoint(), 0.9);
        _caption = "Encoste o mouse para abrir";
        SetExpanded(true);
        Run(2.0, _ => AdvanceTrack(1.0 / DemoFps));

        // 2. Sistema.
        MoveCursor(At((FrameworkElement)MainDots.Children[1]), 0.6);
        Click(() => ShowPage(SystemView));
        _caption = "Sistema: CPU, memória, disco, rede e processos";
        double[] cpu = { 23, 31, 27, 42, 35, 29 };
        Run(2.2, t => ApplyMetrics(DemoMetrics(cpu[(int)(t * (cpu.Length - 1))])));

        // 3. Volume: arrasta o controle de um aplicativo.
        MoveCursor(At((FrameworkElement)SystemDots.Children[2]), 0.5);
        Click(() => ShowPage(VolumeView));
        _caption = "Volume geral e por aplicativo";
        Run(0.9);
        VolumeRow chrome = _volumeRows["chrome"];
        MoveCursor(ThumbPoint(chrome.Slider), 0.6);
        _clickAge = 0;
        Run(1.0, t =>
        {
            _updatingVolumeUi = true; // só visual: não altera o volume do sistema
            chrome.Slider.Value = 80 - 50 * Ease(t);
            _updatingVolumeUi = false;
            chrome.Percent.Text = $"{chrome.Slider.Value:0}%";
            _cursor = ThumbPoint(chrome.Slider);
        });
        Run(0.5);

        // 4. Timer.
        MoveCursor(At((FrameworkElement)VolumeDots.Children[3]), 0.5);
        Click(() => ShowPage(TimerView));
        _caption = "Timer com durações prontas";
        Run(0.8);
        MoveCursor(At(_presetChips[0].Chip), 0.5);
        Click(() =>
        {
            _timerDuration = _timerLeft = TimeSpan.FromMinutes(5);
            UpdateTimerUi();
        });
        Run(0.4);
        MoveCursor(At(TimerStartButton), 0.5);
        Click(() =>
        {
            _timerRunning = true;
            UpdateTimerUi();
        });
        Run(2.2, t =>
        {
            _timerLeft = TimeSpan.FromMinutes(5) - TimeSpan.FromSeconds(2.2 * t);
            UpdateTimerUi();
        });

        // 5. Configurações: cor e transparência.
        MoveCursor(At(GearOf(TimerDots)), 0.6);
        Click(() =>
        {
            _timerRunning = false;
            _timerLeft = _timerDuration;
            UpdateTimerUi();
            OnOpenSettings(this, new RoutedEventArgs());
            StartupToggle.IsChecked = true;
        });
        _caption = "Cor e transparência";
        Run(1.3);
        foreach (int swatch in new[] { 2, 3 })
        {
            MoveCursor(At(_swatches[swatch].Dot), 0.5);
            Click(() => SetDemoColor(swatch));
            Run(0.7);
        }
        MoveCursor(ThumbPoint(TransparencySlider), 0.5);
        _clickAge = 0;
        Run(1.0, t =>
        {
            _settings.Transparency = 0.06 + 0.34 * Ease(t);
            ApplyAppearance();
            _cursor = ThumbPoint(TransparencySlider);
        });
        Run(0.8);
        Run(0.7, t => // volta a ficar opaco, para as próximas cenas ficarem legíveis
        {
            _settings.Transparency = 0.40 - 0.34 * Ease(t);
            ApplyAppearance();
            _cursor = ThumbPoint(TransparencySlider);
        });
        Run(0.3);

        // 6. Qualquer borda: a ilha recolhe, muda de lugar e reabre lá.
        _caption = "Funciona em qualquer borda da tela";
        foreach (var (dock, hold) in new[] { (DockSide.Top, 2.6), (DockSide.Left, 2.6), (DockSide.Right, 2.4) })
        {
            MoveCursor(At(_markers.First(m => m.Dock == dock && m.Align == EdgeAlign.Center).Hit), 0.7);
            Click(() => RequestPosition(dock, EdgeAlign.Center));
            Run(hold);
        }

        // 7. Volta ao visual padrão e recolhe.
        MoveCursor(At(_swatches[0].Dot), 0.5);
        Click(() =>
        {
            _settings.Transparency = 0.06;
            SetDemoColor(0);
        });
        Run(0.6);
        _caption = "";
        MoveCursor(new Point(360, 300), 0.7);
        SetExpanded(false);
        Run(1.8);
    }

    private void SetDemoColor(int index)
    {
        _settings.Color = Palette[index].Hex;
        ApplyAppearance();
    }

    private void AdvanceTrack(double seconds)
    {
        _mediaState = _mediaState with { Position = _mediaState.Position + TimeSpan.FromSeconds(seconds) };
        UpdateProgress();
    }

    private static SystemMetrics DemoMetrics(double cpu) => new(cpu, 9.8, 16, "C:", 212, 476, null)
    {
        HasDetails = true,
        DownloadBytesPerSecond = (3.2 + cpu / 20) * 1024 * 1024,
        UploadBytesPerSecond = (300 + cpu * 4) * 1024,
        TopProcesses = new List<ProcessUsage>
        {
            new("chrome", cpu * 0.27, 1340),
            new("Code", cpu * 0.13, 820),
            new("Spotify", 1.4, 310),
        },
    };

    // ---------- Motor do roteiro ----------

    private static double Ease(double t) => t * t * (3 - 2 * t);

    /// <summary>Avança a simulação e grava um quadro por passo.</summary>
    private void Run(double seconds, Action<double>? each = null)
    {
        int frames = Math.Max(1, (int)Math.Round(seconds * DemoFps));
        double dt = 1.0 / DemoFps;
        for (int i = 1; i <= frames; i++)
        {
            _demoTime += dt;
            if (_animating) Advance(dt);
            StepDemoFades();
            PillGlow.Opacity = 0.62 + 0.33 * Math.Sin(_demoTime * Math.PI / 2);
            if (_clickAge >= 0 && (_clickAge += dt) > 0.4) _clickAge = -1;

            each?.Invoke(i / (double)frames);
            RenderDemoFrame();
        }
    }

    private void MoveCursor(Point target, double seconds)
    {
        Point from = _cursor;
        Run(seconds, t => _cursor = from + (target - from) * Ease(t));
    }

    private void Click(Action action)
    {
        _clickAge = 0;
        Run(0.15);
        action();
    }

    private void BeginDemoFade(UIElement old, UIElement view)
    {
        _demoFades.Add((old, old.Opacity, 0, _demoTime, 0.11));
        _demoFades.Add((view, 0, 1, _demoTime + 0.09, 0.2));
    }

    private void StepDemoFades()
    {
        for (int i = _demoFades.Count - 1; i >= 0; i--)
        {
            var (element, from, to, start, duration) = _demoFades[i];
            double t = Math.Clamp((_demoTime - start) / duration, 0, 1);
            element.Opacity = from + (to - from) * t;
            if (t >= 1) _demoFades.RemoveAt(i);
        }
    }

    // ---------- Onde ficam as coisas na área de trabalho fictícia ----------

    private Vector DemoOffset => (Vector)WindowOrigin(new Rect(0, 0, DeskW, DeskH - TaskbarH));

    private Point At(FrameworkElement element, double fx = 0.5, double fy = 0.5)
    {
        UpdateLayout();
        Point local = new(element.ActualWidth * fx, element.ActualHeight * fy);
        return element.TransformToAncestor(Root).Transform(local) + DemoOffset;
    }

    private Point ThumbPoint(Slider slider)
    {
        double fraction = (slider.Value - slider.Minimum) / (slider.Maximum - slider.Minimum);
        UpdateLayout();
        Point local = new(6 + (slider.ActualWidth - 12) * fraction, slider.ActualHeight / 2);
        return slider.TransformToAncestor(Root).Transform(local) + DemoOffset;
    }

    private Point PillPoint()
    {
        Rect pill = IsVerticalDock ? IslandRect(PillThickness, PillLength, 0) : IslandRect(PillLength, PillThickness, 0);
        // Um pouco para dentro da tela, para a seta do cursor não ficar cortada pela borda.
        return new Point(pill.X + pill.Width / 2 - 9, pill.Y + pill.Height / 2) + DemoOffset;
    }

    /// <summary>Botão de engrenagem que divide o rodapé com os pontinhos de uma página.</summary>
    private static Button GearOf(Panel dots) => ((Panel)dots.Parent).Children.OfType<Button>().Last();

    // ---------- Desenho dos quadros ----------

    private void RenderDemoFrame()
    {
        UpdateLayout();
        int windowPixels = (int)(WindowSize * DemoScale);
        var window = new RenderTargetBitmap(windowPixels, windowPixels, 96 * DemoScale, 96 * DemoScale, PixelFormats.Pbgra32);
        window.Render(Root);

        var visual = new DrawingVisual();
        using (DrawingContext dc = visual.RenderOpen())
        {
            DrawDesktop(dc);
            Vector offset = DemoOffset;
            dc.DrawImage(window, new Rect(offset.X, offset.Y, WindowSize, WindowSize));
            DrawCaption(dc);
            DrawCursor(dc);
        }

        var frame = new RenderTargetBitmap((int)(DeskW * DemoScale), (int)(DeskH * DemoScale),
            96 * DemoScale, 96 * DemoScale, PixelFormats.Pbgra32);
        frame.Render(visual);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(frame));
        using (FileStream file = File.Create(Path.Combine(_demoDirectory, $"f_{_demoFrame++:00000}.png")))
            encoder.Save(file);

        if (_demoFrame % 30 == 0)
        {
            GC.Collect(); // os bitmaps de cada quadro seguram memória nativa
            GC.WaitForPendingFinalizers();
        }
    }

    private static Brush Solid(string color) => Frozen(color);

    private void DrawDesktop(DrawingContext dc)
    {
        var wallpaper = new LinearGradientBrush(new GradientStopCollection
        {
            new(Color.FromRgb(0x1B, 0x25, 0x45), 0),
            new(Color.FromRgb(0x4B, 0x3A, 0x82), 0.55),
            new(Color.FromRgb(0xB4, 0x52, 0x7A), 1),
        }, new Point(0, 0), new Point(1, 1));
        dc.DrawRectangle(wallpaper, null, new Rect(0, 0, DeskW, DeskH));

        // Duas janelas genéricas, para parecer uma área de trabalho em uso.
        DrawFakeWindow(dc, new Rect(70, 56, 430, 290), "#F01B1E2B");
        DrawFakeWindow(dc, new Rect(300, 196, 330, 210), "#F0242838");

        // Barra de tarefas.
        dc.DrawRectangle(Solid("#EE15161E"), null, new Rect(0, DeskH - TaskbarH, DeskW, TaskbarH));
        string[] icons = { "#5BB8FF", "#B69CFF", "#5FD6A2", "#FFC857", "#FF8A5B", "#E5E7EB" };
        double x = (DeskW - icons.Length * 34) / 2;
        foreach (string color in icons)
        {
            dc.DrawRoundedRectangle(Solid(color), null, new Rect(x + 6, DeskH - TaskbarH + 9, 22, 22), 6, 6);
            x += 34;
        }
        var clock = Text("09:41", 12, Brushes.White);
        dc.DrawText(clock, new Point(DeskW - clock.Width - 16, DeskH - TaskbarH + (TaskbarH - clock.Height) / 2));
    }

    private static void DrawFakeWindow(DrawingContext dc, Rect bounds, string color)
    {
        dc.DrawRoundedRectangle(Solid(color), new Pen(Solid("#22FFFFFF"), 1), bounds, 10, 10);
        for (int i = 0; i < 3; i++)
            dc.DrawEllipse(Solid("#40FFFFFF"), null, new Point(bounds.X + 18 + i * 16, bounds.Y + 17), 4.5, 4.5);

        double[] lines = { 0.55, 0.8, 0.7, 0.4, 0.75, 0.6 };
        for (int i = 0; i < lines.Length; i++)
        {
            double y = bounds.Y + 52 + i * 26;
            if (y > bounds.Bottom - 24) break;
            dc.DrawRoundedRectangle(Solid("#16FFFFFF"), null,
                new Rect(bounds.X + 22, y, (bounds.Width - 44) * lines[i], 9), 4.5, 4.5);
        }
    }

    private void DrawCaption(DrawingContext dc)
    {
        if (_caption.Length == 0) return;

        var text = Text(_caption, 13.5, Brushes.White);
        var box = new Rect((DeskW - text.Width) / 2 - 14, DeskH - TaskbarH - 46, text.Width + 28, 30);
        dc.DrawRoundedRectangle(Solid("#D0101018"), null, box, 15, 15);
        dc.DrawText(text, new Point(box.X + 14, box.Y + (box.Height - text.Height) / 2));
    }

    private void DrawCursor(DrawingContext dc)
    {
        if (_clickAge >= 0)
        {
            double t = _clickAge / 0.4;
            var ring = new SolidColorBrush(Color.FromArgb((byte)(150 * (1 - t)), 255, 255, 255));
            dc.DrawEllipse(ring, null, _cursor, 6 + 14 * t, 6 + 14 * t);
        }

        var arrow = new StreamGeometry();
        using (StreamGeometryContext g = arrow.Open())
        {
            g.BeginFigure(new Point(0, 0), true, true);
            g.PolyLineTo(new[]
            {
                new Point(0, 16.5), new Point(4.6, 12.6), new Point(7.6, 19), new Point(10.2, 17.8),
                new Point(7.3, 11.6), new Point(12.6, 11.6),
            }, true, true);
        }
        dc.PushTransform(new TranslateTransform(_cursor.X, _cursor.Y));
        dc.DrawGeometry(Brushes.White, new Pen(Brushes.Black, 1.1) { LineJoin = PenLineJoin.Round }, arrow);
        dc.Pop();
    }

    private static FormattedText Text(string text, double size, Brush brush) => new(
        text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, DemoFont, size, brush, DemoScale);
}
