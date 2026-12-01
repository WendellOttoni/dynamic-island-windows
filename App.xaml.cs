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

        // "--screenshots <pasta>" gera as imagens do README e "--demo <pasta>" os quadros da animação,
        // sem mostrar nada na tela; depois o processo encerra.
        int shots = System.Array.IndexOf(e.Args, "--screenshots");
        int frames = System.Array.IndexOf(e.Args, "--demo");
        if (shots >= 0 || frames >= 0)
        {
            int flag = shots >= 0 ? shots : frames;
            string directory = flag + 1 < e.Args.Length ? e.Args[flag + 1] : "screenshots";
            var demo = new MainWindow(demo: true) { Left = -20000, Top = -20000 };
            demo.Show();
            demo.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, () =>
            {
                try
                {
                    if (shots >= 0) demo.RenderScreenshots(directory);
                    else demo.RenderDemo(directory);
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
