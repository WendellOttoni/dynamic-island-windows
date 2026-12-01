using System.Threading;
using System.Windows;

namespace DynamicIsland;

public partial class App : Application
{
    private Mutex? _mutex;
    private TrayIcon? _tray;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // "--screenshots <pasta>": gera as imagens do README sem mostrar nada na tela e encerra.
        int shots = System.Array.IndexOf(e.Args, "--screenshots");
        if (shots >= 0)
        {
            string directory = shots + 1 < e.Args.Length ? e.Args[shots + 1] : "screenshots";
            var demo = new MainWindow(demo: true) { Left = -20000, Top = -20000 };
            demo.Show();
            demo.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, () =>
            {
                try
                {
                    demo.RenderScreenshots(directory);
                }
                catch (System.Exception error)
                {
                    System.IO.Directory.CreateDirectory(directory);
                    System.IO.File.WriteAllText(System.IO.Path.Combine(directory, "erro.txt"), error.ToString());
                }
                finally
                {
                    Shutdown();
                }
            });
            return;
        }

        // Garante uma única instância em execução.
        _mutex = new Mutex(true, "DynamicIsland.SingleInstance", out bool isFirst);
        if (!isFirst)
        {
            Shutdown();
            return;
        }

        var window = new MainWindow();
        window.Show();

        _tray = new TrayIcon(
            resetPosition: window.ResetPosition,
            exit: Shutdown);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _tray?.Dispose();
        _mutex?.Dispose();
        base.OnExit(e);
    }
}
