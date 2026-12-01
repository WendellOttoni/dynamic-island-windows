using System;
using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace DynamicIsland;

/// <summary>
/// Ícone na bandeja do sistema com o menu do aplicativo, direto pela API do Windows
/// (evita carregar o Windows Forms inteiro só para isso).
/// </summary>
public sealed class TrayIcon : IDisposable
{
    private const int CallbackMessage = 0x8000 + 1; // WM_APP + 1
    private const int IdReset = 1, IdStartup = 2, IdExit = 3;

    private readonly HwndSource _window;
    private readonly Action _resetPosition;
    private readonly Action _exit;
    private readonly int _taskbarCreated;
    private IntPtr _icon;

    public TrayIcon(Action resetPosition, Action exit)
    {
        _resetPosition = resetPosition;
        _exit = exit;

        // Janela invisível que recebe os cliques no ícone.
        _window = new HwndSource(new HwndSourceParameters("DynamicIslandTray")
        {
            Width = 0,
            Height = 0,
            WindowStyle = unchecked((int)0x80000000), // WS_POPUP
            ExtendedWindowStyle = 0x80,               // WS_EX_TOOLWINDOW
        });
        _window.AddHook(WndProc);

        // O ícone é o do próprio executável (app.ico).
        string? exe = Environment.ProcessPath;
        if (exe is not null) ExtractIconEx(exe, 0, out _, out _icon, 1);
        if (_icon == IntPtr.Zero) _icon = LoadIcon(IntPtr.Zero, new IntPtr(32512)); // ícone genérico

        _taskbarCreated = RegisterWindowMessage("TaskbarCreated");
        Notify(0 /* NIM_ADD */);
    }

    private void Notify(int message)
    {
        var data = new NOTIFYICONDATA
        {
            Size = Marshal.SizeOf<NOTIFYICONDATA>(),
            Window = _window.Handle,
            Id = 1,
            Flags = 1 | 2 | 4, // mensagem, ícone, dica
            CallbackMessage = CallbackMessage,
            Icon = _icon,
            Tip = "Dynamic Island",
            Info = "",
            InfoTitle = "",
        };
        Shell_NotifyIcon(message, ref data);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == CallbackMessage)
        {
            int mouse = lParam.ToInt32() & 0xFFFF;
            if (mouse is 0x0205 or 0x0202) ShowMenu(); // botão direito ou esquerdo solto
            handled = true;
        }
        else if (msg == _taskbarCreated)
        {
            Notify(0); // o Explorer reiniciou: recoloca o ícone
        }
        return IntPtr.Zero;
    }

    private void ShowMenu()
    {
        IntPtr menu = CreatePopupMenu();
        try
        {
            AppendMenu(menu, 0, IdReset, "Reiniciar Posição");
            AppendMenu(menu, StartupManager.IsEnabled ? 8 /* MF_CHECKED */ : 0, IdStartup, "Iniciar com o Windows");
            AppendMenu(menu, 0x800 /* MF_SEPARATOR */, 0, null);
            AppendMenu(menu, 0, IdExit, "Fechar Aplicativo");

            GetCursorPos(out POINT cursor);
            SetForegroundWindow(_window.Handle); // necessário para o menu fechar ao clicar fora
            int command = TrackPopupMenuEx(menu, 0x100 | 0x80 | 0x2, cursor.X, cursor.Y, _window.Handle, IntPtr.Zero);
            PostMessage(_window.Handle, 0, IntPtr.Zero, IntPtr.Zero);

            switch (command)
            {
                case IdReset: _resetPosition(); break;
                case IdStartup: StartupManager.SetEnabled(!StartupManager.IsEnabled); break;
                case IdExit: _exit(); break;
            }
        }
        finally
        {
            DestroyMenu(menu);
        }
    }

    public void Dispose()
    {
        Notify(2 /* NIM_DELETE */);
        if (_icon != IntPtr.Zero) DestroyIcon(_icon);
        _window.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATA
    {
        public int Size;
        public IntPtr Window;
        public int Id;
        public int Flags;
        public int CallbackMessage;
        public IntPtr Icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Tip;
        public int State;
        public int StateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Info;
        public int Version;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string InfoTitle;
        public int InfoFlags;
        public Guid GuidItem;
        public IntPtr BalloonIcon;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "Shell_NotifyIconW")]
    private static extern bool Shell_NotifyIcon(int message, ref NOTIFYICONDATA data);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int ExtractIconEx(string file, int index, out IntPtr large, out IntPtr small, int count);

    [DllImport("user32.dll")]
    private static extern IntPtr LoadIcon(IntPtr instance, IntPtr name);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr icon);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int RegisterWindowMessage(string name);

    [DllImport("user32.dll")]
    private static extern IntPtr CreatePopupMenu();

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "AppendMenuW")]
    private static extern bool AppendMenu(IntPtr menu, int flags, nint id, string? text);

    [DllImport("user32.dll")]
    private static extern bool DestroyMenu(IntPtr menu);

    [DllImport("user32.dll")]
    private static extern int TrackPopupMenuEx(IntPtr menu, int flags, int x, int y, IntPtr hwnd, IntPtr parameters);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT point);
}
