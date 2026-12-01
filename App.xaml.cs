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
