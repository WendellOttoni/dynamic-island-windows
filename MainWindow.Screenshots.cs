using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DynamicIsland;

/// <summary>
/// Gera as imagens do README (<c>DynamicIsland.exe --screenshots pasta</c>).
/// Nada aparece na tela: a janela fica fora da área visível, é preenchida com dados de exemplo
/// e cada página é desenhada direto em um arquivo PNG. Não lê mídia, processos nem preferências reais.
/// </summary>
public partial class MainWindow
{
    private const double ShotScale = 2;    // imagens em 2x para ficarem nítidas
    private const double ShotPadding = 44; // fundo ao redor do cartão

    public void RenderScreenshots(string directory)
    {
        Directory.CreateDirectory(directory);
        MainCache.RenderAtScale = SystemCache.RenderAtScale = VolumeCache.RenderAtScale =
            TimerCache.RenderAtScale = SettingsCache.RenderAtScale = ShotScale;

        FillDemoData();
        UpdateLayout();

        var views = new (FrameworkElement View, string Name)[]
        {
            (MainView, "midia"), (SystemView, "sistema"), (VolumeView, "volume"),
            (TimerView, "timer"), (SettingsView, "configuracoes"),
        };

        _open.Snap(1);
        foreach (var (view, name) in views)
        {
            ShowView(view, animate: false);
            UpdateLayout();
            _cardW.Snap(view.ActualWidth);
            _cardH.Snap(view.ActualHeight);
            ApplyProgress();
            UpdateLayout();

            Rect card = IslandRect(view.ActualWidth, view.ActualHeight, EdgeGap);
            card.Inflate(ShotPadding, ShotPadding);
            SaveShot(card, Path.Combine(directory, name + ".png"));
        }

        // Pílula recolhida na borda, com o indicador de música aceso.
        ShowView(MainView, animate: false);
        _open.Snap(0);
        ApplyProgress();
        PillGlow.BeginAnimation(OpacityProperty, null);
        PillGlow.Visibility = Visibility.Visible;
        PillGlow.Opacity = 0.9;
        UpdateLayout();

        Rect pill = IslandRect(PillThickness, PillLength, 0);
        SaveShot(new Rect(pill.Right - 240, pill.Y - 40, 240, pill.Height + 80), Path.Combine(directory, "pilula.png"));
    }

    private void FillDemoData()
    {
        SetText(ClockText, "09:41");
        ApplyIndicators((82, false), (45, false));

        ApplyMedia(new MediaState(true, "Luzes da Cidade", "Banda Exemplo", true, DemoAlbumArt())
        {
            Start = TimeSpan.Zero,
            End = new TimeSpan(0, 3, 42),
            Position = new TimeSpan(0, 1, 17),
            LastUpdated = DateTimeOffset.UtcNow,
            CanSeek = true,
            SourceName = "Spotify",
            SourceCount = 1,
        });

        ApplyMetrics(new SystemMetrics(23, 9.8, 16, "C:", 212, 476, null)
        {
            HasDetails = true,
            DownloadBytesPerSecond = 4.6 * 1024 * 1024,
            UploadBytesPerSecond = 380 * 1024,
            TopProcesses = new List<ProcessUsage>
            {
                new("chrome", 6.2, 1340),
                new("Code", 3.1, 820),
                new("Spotify", 1.4, 310),
            },
        });

        ApplyMixer(new MixerSnapshot(0.45, false, new List<AppVolume>
        {
            new("chrome", "Google Chrome", IconIfExists(@"C:\Program Files\Google\Chrome\Application\chrome.exe"), 0.8, false),
            new("msedge", "Microsoft Edge", IconIfExists(@"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe"), 0.35, false),
            new("system", "Sons do sistema", null, 1, false),
        }));

        StartupToggle.IsChecked = true;
    }

    private static ImageSource? IconIfExists(string path) => File.Exists(path) ? Native.GetFileIcon(path) : null;

    /// <summary>Capa de álbum fictícia (um degradê), para não usar arte de terceiros.</summary>
    private static ImageSource DemoAlbumArt()
    {
        var visual = new DrawingVisual();
        using (DrawingContext dc = visual.RenderOpen())
        {
            var brush = new LinearGradientBrush(Color.FromRgb(0xFF, 0x8A, 0x5B), Color.FromRgb(0x7B, 0x4B, 0xD9), 45);
            dc.DrawRectangle(brush, null, new Rect(0, 0, 96, 96));
            dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF)), null, new Point(66, 30), 22, 22);
        }

        var bitmap = new RenderTargetBitmap(96, 96, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }

    /// <summary>Desenha a região pedida da janela sobre um fundo em degradê e grava em PNG.</summary>
    private void SaveShot(Rect region, string path)
    {
        int full = (int)(WindowSize * ShotScale);
        var window = new RenderTargetBitmap(full, full, 96 * ShotScale, 96 * ShotScale, PixelFormats.Pbgra32);
        window.Render(Root);

        region.Intersect(new Rect(0, 0, WindowSize, WindowSize));
        var pixels = new Int32Rect(
            (int)Math.Round(region.X * ShotScale), (int)Math.Round(region.Y * ShotScale),
            (int)Math.Round(region.Width * ShotScale), (int)Math.Round(region.Height * ShotScale));
        var crop = new CroppedBitmap(window, pixels);

        // Fundo que lembra um papel de parede, para o cartão escuro aparecer bem em qualquer tema do GitHub.
        var visual = new DrawingVisual();
        using (DrawingContext dc = visual.RenderOpen())
        {
            var background = new LinearGradientBrush(new GradientStopCollection
            {
                new(Color.FromRgb(0x24, 0x33, 0x5C), 0),
                new(Color.FromRgb(0x5F, 0x44, 0x94), 0.55),
                new(Color.FromRgb(0xC2, 0x5C, 0x82), 1),
            }, new Point(0, 0), new Point(1, 1));
            var bounds = new Rect(0, 0, pixels.Width, pixels.Height);
            dc.DrawRoundedRectangle(background, null, bounds, 28, 28);
            dc.DrawImage(crop, bounds);
        }

        var output = new RenderTargetBitmap(pixels.Width, pixels.Height, 96, 96, PixelFormats.Pbgra32);
        output.Render(visual);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(output));
        using FileStream file = File.Create(path);
        encoder.Save(file);
    }
}
