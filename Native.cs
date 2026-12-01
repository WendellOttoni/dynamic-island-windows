using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DynamicIsland;

/// <summary>Chamadas diretas ao Windows que não pertencem a uma tela específica.</summary>
public static class Native
{
    [StructLayout(LayoutKind.Sequential)]
    public struct Rect32
    {
        public int Left, Top, Right, Bottom;
    }

    public sealed record Display(IntPtr Handle, Rect32 Bounds, Rect32 WorkArea, bool IsPrimary);

    // ---------- Monitores ----------

    /// <summary>Monitores conectados: o principal primeiro, depois da esquerda para a direita.</summary>
    public static List<Display> GetDisplays()
    {
        var displays = new List<Display>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr monitor, IntPtr _, ref Rect32 _, IntPtr _) =>
        {
            var info = new MONITORINFO { Size = Marshal.SizeOf<MONITORINFO>() };
            if (GetMonitorInfo(monitor, ref info))
                displays.Add(new Display(monitor, info.Monitor, info.Work, (info.Flags & 1) != 0));
            return true;
        }, IntPtr.Zero);

        displays.Sort((a, b) =>
        {
            if (a.IsPrimary != b.IsPrimary) return a.IsPrimary ? -1 : 1;
            int byLeft = a.Bounds.Left.CompareTo(b.Bounds.Left);
            return byLeft != 0 ? byLeft : a.Bounds.Top.CompareTo(b.Bounds.Top);
        });
        return displays;
    }

    // ---------- Tela cheia ----------

    /// <summary>
    /// Verdadeiro quando a janela em primeiro plano ocupa o monitor inteiro onde <paramref name="own"/> está
    /// (jogo, vídeo em tela cheia, apresentação). Janelas apenas maximizadas não contam.
    /// </summary>
    public static bool IsFullscreenForeground(IntPtr own)
    {
        IntPtr foreground = GetForegroundWindow();
        if (foreground == IntPtr.Zero || foreground == own) return false;

        var name = new StringBuilder(64);
        GetClassName(foreground, name, name.Capacity);
        string cls = name.ToString();
        if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd") return false; // área de trabalho / barra de tarefas

        IntPtr monitor = MonitorFromWindow(own, 2 /* NEAREST */);
        if (MonitorFromWindow(foreground, 2) != monitor) return false;

        var info = new MONITORINFO { Size = Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfo(monitor, ref info) || !GetWindowRect(foreground, out Rect32 rect)) return false;

        bool covers = rect.Left <= info.Monitor.Left && rect.Top <= info.Monitor.Top
                      && rect.Right >= info.Monitor.Right && rect.Bottom >= info.Monitor.Bottom;
        if (!covers) return false;

        // Com a barra de tarefas em ocultar automaticamente, uma janela maximizada comum também cobre
        // o monitor; ela se distingue por ainda ter barra de título e estar no estado "maximizada".
        const long caption = 0x00C00000;
        bool hasCaption = (GetWindowLongPtr(foreground, -16 /* GWL_STYLE */).ToInt64() & caption) == caption;
        return !(hasCaption && IsZoomed(foreground));
    }

    // ---------- Memória ----------

    /// <summary>Devolve ao sistema a memória de trabalho que o app não está usando (ele passa quase todo o tempo recolhido).</summary>
    public static void TrimWorkingSet()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        SetProcessWorkingSetSize(GetCurrentProcess(), new IntPtr(-1), new IntPtr(-1));
    }

    // ---------- Ícones e som ----------

    /// <summary>Ícone de um executável como imagem WPF (null se não for possível ler).</summary>
    public static ImageSource? GetFileIcon(string path)
    {
        var info = new SHFILEINFO();
        IntPtr result = SHGetFileInfo(path, 0, ref info, Marshal.SizeOf<SHFILEINFO>(), 0x100 /* SHGFI_ICON */);
        if (result == IntPtr.Zero || info.Icon == IntPtr.Zero) return null;

        try
        {
            var bitmap = Imaging.CreateBitmapSourceFromHIcon(info.Icon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            bitmap.Freeze();
            return bitmap;
        }
        catch
        {
            return null;
        }
        finally
        {
            DestroyIcon(info.Icon);
        }
    }

    /// <summary>Som de aviso padrão do Windows.</summary>
    public static void PlayAlert() => MessageBeep(0x30 /* MB_ICONEXCLAMATION */);

    // ---------- P/Invoke ----------

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int Size;
        public Rect32 Monitor, Work;
        public int Flags;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEINFO
    {
        public IntPtr Icon;
        public int IconIndex;
        public uint Attributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string DisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string TypeName;
    }

    private delegate bool MonitorEnumProc(IntPtr monitor, IntPtr hdc, ref Rect32 rect, IntPtr data);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc callback, IntPtr data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, int flags);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hwnd, StringBuilder name, int max);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out Rect32 rect);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);

    [DllImport("user32.dll")]
    private static extern bool IsZoomed(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr icon);

    [DllImport("user32.dll")]
    private static extern bool MessageBeep(uint type);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll")]
    private static extern bool SetProcessWorkingSetSize(IntPtr process, IntPtr min, IntPtr max);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SHGetFileInfo(string path, uint attributes, ref SHFILEINFO info, int size, uint flags);
}
