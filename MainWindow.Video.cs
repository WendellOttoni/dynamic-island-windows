using System;
using System.Windows;
using System.Windows.Media;

namespace DynamicIsland;

// Vídeo do navegador dentro do cartão (picture-in-picture capturado por PipCapture).
public partial class MainWindow
{
    private const double VideoWidth = 284; // largura útil da tela principal (320 − margens)
    private PipCapture? _pip;              // null no modo de geração de imagens

    /// <summary>Há vídeo na ilha e o usuário pediu para o cartão ficar aberto enquanto isso.</summary>
    private bool VideoPinned => _pip is { Active: true } && _settings.PinVideo;

    private void InitVideo()
    {
        var pip = new PipCapture(_hwnd);
        pip.Clicked += () => _media.TogglePlayPause();
        Closed += (_, _) => pip.Dispose(); // devolve a janela de PiP ao navegador ao sair
        _pip = pip;
        UpdateVideoUi();
    }

    /// <summary>Chamado a cada ~0,5 s: procura um PiP novo e acompanha o que já foi capturado.</summary>
    private void TickVideo()
    {
        if (_pip is null) return;

        bool was = _pip.Active;
        bool changed;
        if (_settings.VideoInIsland)
        {
            changed = _pip.Poll();
        }
        else
        {
            changed = was;
            _pip.Release(close: false);
        }

        if (changed)
        {
            UpdateVideoUi();
            if (!was && _pip.Active) RevealVideo(4); // vídeo novo: mostra por alguns segundos
        }

        // Fixado: reabre depois de algo que recolhe o cartão à força (tela cheia, troca de posição).
        if (VideoPinned && _open.Target == 0) RevealVideo(0.5);
    }

    private void RevealVideo(double seconds)
    {
        if (_suppressed || _pendingMove is not null) return;
        if (_open.Target == 0) _page = MainView;
        Peek(MainView, seconds);
    }

    private void UpdateVideoUi()
    {
        bool active = _pip is { Active: true };
        VideoPanel.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        if (active) VideoSlot.Height = Math.Round(Math.Clamp(VideoWidth / _pip!.Aspect, 90, 230));

        VideoPinButton.Content = _settings.PinVideo ? "" : "";
        VideoPinButton.Foreground = _settings.PinVideo ? Brushes.White : (Brush)FindResource("Muted");
        VideoToggle.IsChecked = _settings.VideoInIsland;
        UpdateVideoPlacement();
        UpdateBrowserUi(); // o botão de trazer o vídeo depende de já haver um na ilha
    }

    /// <summary>Mantém a janelinha do vídeo exatamente sobre o espaço reservado no cartão (ou escondida).</summary>
    private void UpdateVideoPlacement()
    {
        if (_pip is null) return;

        // Só com o cartão aberto e já do tamanho da tela: a janelinha não é recortada pela ilha.
        bool show = _pip.Active && !_suppressed && ReferenceEquals(_view, MainView)
                    && _open.Target != 0 && _open.Value > 0.92
                    && Island.Height >= MainView.ActualHeight - 3
                    && VideoSlot.IsVisible && VideoSlot.ActualWidth > 0
                    && PresentationSource.FromVisual(VideoSlot) is not null;
        if (!show)
        {
            _pip.Place(0, 0, 0, 0, show: false);
            return;
        }

        Point origin = VideoSlot.PointToScreen(new Point(0, 0));
        _pip.Place(
            (int)Math.Round(origin.X), (int)Math.Round(origin.Y),
            (int)Math.Round(VideoSlot.ActualWidth * _dpi), (int)Math.Round(VideoSlot.ActualHeight * _dpi),
            show: true);
    }

    private void OnVideoPin(object sender, RoutedEventArgs e)
    {
        _settings.PinVideo = !_settings.PinVideo;
        _settings.Save();
        UpdateVideoUi();
    }

    private void OnVideoReturn(object sender, RoutedEventArgs e)
    {
        _pip?.Release(close: false);
        UpdateVideoUi();
    }

    private void OnVideoClose(object sender, RoutedEventArgs e)
    {
        // Pela extensão o vídeo continua tocando na aba; fechar a janela direto costuma pausá-lo.
        if (!ExitPipThroughBrowser()) _pip?.Release(close: true);
        UpdateVideoUi();
    }

    private void OnVideoToggleClick(object sender, RoutedEventArgs e)
    {
        _settings.VideoInIsland = VideoToggle.IsChecked == true;
        _settings.Save();
        if (_settings.VideoInIsland) _pip?.ClearIgnored();
        TickVideo();
    }
}
