using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Windows;

namespace DynamicIsland;

// Recursos que só existem com a extensão do navegador instalada (ver BrowserBridge e a pasta "extension").
public partial class MainWindow
{
    private BrowserBridge? _browser; // null no modo de geração de imagens
    private List<BrowserVideo> _browserVideos = new();

    // Fora da pasta do executável: o navegador carrega a extensão daqui, e o caminho não muda se o app for movido.
    private static string ExtensionFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DynamicIsland", "extension");

    /// <summary>Grava na pasta os arquivos da extensão que vêm dentro do executável.</summary>
    private static void ExtractExtension()
    {
        const string prefix = "extension/";
        var assembly = typeof(MainWindow).Assembly;
        Directory.CreateDirectory(ExtensionFolder);

        foreach (string name in assembly.GetManifestResourceNames())
        {
            if (!name.StartsWith(prefix, StringComparison.Ordinal)) continue;
            using Stream? source = assembly.GetManifestResourceStream(name);
            if (source is null) continue;
            using FileStream target = File.Create(Path.Combine(ExtensionFolder, name[prefix.Length..]));
            source.CopyTo(target);
        }
    }

    private void InitBrowser()
    {
        // Quem já instalou a extensão recebe os arquivos da versão nova do app (basta recarregá-la no navegador).
        try
        {
            if (Directory.Exists(ExtensionFolder)) ExtractExtension();
        }
        catch
        {
            // Pasta em uso ou sem permissão: fica a versão anterior.
        }

        var bridge = new BrowserBridge();
        bridge.Changed += () => Dispatcher.BeginInvoke(UpdateBrowserUi);
        bridge.Start();
        Closed += (_, _) => bridge.Dispose();
        _browser = bridge;
        UpdateBrowserUi();
    }

    private void UpdateBrowserUi()
    {
        _browserVideos = _browser?.Videos() ?? new List<BrowserVideo>();

        // O botão de trazer o vídeo para a ilha só aparece quando há o que trazer.
        bool canBring = _pip is { Active: false } && _settings.VideoInIsland && PickVideoForPip() is not null;
        PipButton.Visibility = canBring ? Visibility.Visible : Visibility.Collapsed;

        SetText(ExtensionStatus, _browser is { Connected: true } ? "Conectada" : "Não conectada");
    }

    /// <summary>Vídeo que o botão de PiP abre: o da faixa mostrada no cartão, senão o que está tocando.</summary>
    private BrowserVideo? PickVideoForPip()
    {
        string shown = _mediaState.HasSession ? _mediaState.Title : "";
        BrowserVideo? playing = null, any = null;

        foreach (BrowserVideo video in _browserVideos)
        {
            if (!video.CanPip) continue;
            if (shown.Length > 0 && video.Title.Length > 0
                && (video.Title.Contains(shown, StringComparison.OrdinalIgnoreCase)
                    || shown.Contains(video.Title, StringComparison.OrdinalIgnoreCase)))
                return video;

            if (video.Playing) playing ??= video;
            any ??= video;
        }
        return playing ?? any;
    }

    private void OnBringVideo(object sender, RoutedEventArgs e)
    {
        if (PickVideoForPip() is not { } video) return;
        _browser?.EnterPip(video);

        // Segura o cartão aberto enquanto o navegador abre o PiP e a ilha o captura.
        var until = DateTime.UtcNow + TimeSpan.FromSeconds(3);
        if (until > _holdOpenUntil) _holdOpenUntil = until;
    }

    /// <summary>Pede à extensão para encerrar o PiP (o vídeo continua tocando na aba). False se não foi possível.</summary>
    private bool ExitPipThroughBrowser()
    {
        foreach (BrowserVideo video in _browserVideos)
        {
            if (!video.InPip) continue;
            _browser?.ExitPip(video);
            return true;
        }
        return false;
    }

    private void OnOpenExtensionFolder(object sender, RoutedEventArgs e)
    {
        try
        {
            ExtractExtension();
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{ExtensionFolder}\"") { UseShellExecute = true });
        }
        catch
        {
            // Sem permissão de escrita ou sem o Explorer: nada a fazer.
        }
    }
}
