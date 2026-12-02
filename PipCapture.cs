using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace DynamicIsland;

/// <summary>
/// Traz o picture-in-picture do navegador para dentro da ilha: acha a janela de PiP, espelha a imagem
/// com uma miniatura do DWM (composição na GPU, sem copiar quadros) e tira a janela original da vista.
/// O vídeo continua tocando na aba; nada é instalado no navegador.
/// </summary>
public sealed class PipCapture : IDisposable
{
    // Fora de qualquer monitor: medido, o navegador continua desenhando o vídeo nessa posição.
    private const int Offscreen = -16000;

    private readonly IntPtr _owner;
    private HwndSource? _host;          // janelinha comum sobre o cartão (miniatura do DWM não desenha em janela transparente)
    private IntPtr _source, _thumb;
    private IntPtr _ignored;            // PiP que o usuário devolveu ao navegador: não recapturar
    private RECT _saved;
    private (int X, int Y, int W, int H, bool Show) _placed;
    private bool _roundedByDwm;

    public PipCapture(IntPtr owner) => _owner = owner;

    public bool Active => _source != IntPtr.Zero;

    /// <summary>Largura ÷ altura do vídeo capturado.</summary>
    public double Aspect { get; private set; } = 16.0 / 9;

    /// <summary>Clique sobre o vídeo.</summary>
    public event Action? Clicked;

    /// <summary>Procura/acompanha o PiP. Devolve true quando algo mudou (capturou, perdeu ou mudou de proporção).</summary>
    public bool Poll()
    {
        if (_source != IntPtr.Zero)
        {
            if (!IsWindow(_source) || !IsWindowVisible(_source))
            {
                Drop();
                return true;
            }

            // O navegador pode reposicionar a janela (troca de monitor, por exemplo).
            if (GetWindowRect(_source, out RECT now) && now.Left > Offscreen / 2) MoveAway();
            return ReadAspect();
        }

        if (_ignored != IntPtr.Zero && (!IsWindow(_ignored) || !IsWindowVisible(_ignored)))
            _ignored = IntPtr.Zero;

        IntPtr found = Find(_ignored);
        return found != IntPtr.Zero && Capture(found);
    }

    /// <summary>Posiciona o vídeo (pixels físicos da tela) ou o esconde.</summary>
    public void Place(int x, int y, int width, int height, bool show)
    {
        if (_host is null) return;

        (int X, int Y, int W, int H, bool Show) next = default;
        if (show && Active && width > 0 && height > 0) next = (x, y, width, height, true);
        if (next == _placed) return;

        bool resized = next.W != _placed.W || next.H != _placed.H;
        _placed = next;

        if (!next.Show)
        {
            ShowWindow(_host.Handle, 0 /* SW_HIDE */);
            return;
        }

        SetWindowPos(_host.Handle, IntPtr.Zero, x, y, width, height,
            SWP_NOZORDER | SWP_NOACTIVATE | 0x40 /* SWP_SHOWWINDOW */);

        if (!resized) return;

        var props = new DWM_THUMBNAIL_PROPERTIES
        {
            dwFlags = 0x1 | 0x4 | 0x8 | 0x10, // destino, opacidade, visível, só a área do vídeo
            rcDestination = new RECT { Right = width, Bottom = height },
            opacity = 255,
            fVisible = true,
            fSourceClientAreaOnly = true,
        };
        DwmUpdateThumbnailProperties(_thumb, ref props);

        // Sem cantos arredondados do sistema (Windows 10): recorta a janela.
        if (!_roundedByDwm)
            SetWindowRgn(_host.Handle, CreateRoundRectRgn(0, 0, width + 1, height + 1, 16, 16), true);
    }

    /// <summary>Solta o vídeo: devolve a janela de PiP ao lugar original ou a fecha.</summary>
    public void Release(bool close)
    {
        if (!Active) return;

        IntPtr source = _source;
        Drop();

        if (close)
        {
            PostMessage(source, 0x0010 /* WM_CLOSE */, IntPtr.Zero, IntPtr.Zero);
        }
        else
        {
            SetWindowPos(source, IntPtr.Zero, _saved.Left, _saved.Top, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
            _ignored = source;
        }
    }

    /// <summary>Volta a aceitar um PiP que tinha sido devolvido ao navegador.</summary>
    public void ClearIgnored() => _ignored = IntPtr.Zero;

    public void Dispose()
    {
        Release(close: false);
        _host?.Dispose();
        _host = null;
    }

    private bool Capture(IntPtr window)
    {
        if (!GetWindowRect(window, out RECT rect)) return false;

        EnsureHost();
        if (DwmRegisterThumbnail(_host!.Handle, window, out _thumb) != 0)
        {
            _thumb = IntPtr.Zero;
            return false;
        }

        // Já estava escondida (o app fechou sem devolver): escolhe um lugar visível para a devolução.
        if (rect.Left <= Offscreen / 2)
        {
            int w = rect.Right - rect.Left, h = rect.Bottom - rect.Top;
            int left = GetSystemMetrics(0) - w - 40, top = GetSystemMetrics(1) - h - 100;
            rect = new RECT { Left = left, Top = top, Right = left + w, Bottom = top + h };
        }

        _saved = rect;
        _source = window;
        _placed = default;
        MoveAway();
        ReadAspect();
        return true;
    }

    private void Drop()
    {
        if (_thumb != IntPtr.Zero) DwmUnregisterThumbnail(_thumb);
        _thumb = IntPtr.Zero;
        _source = IntPtr.Zero;
        _placed = default;
        if (_host is not null) ShowWindow(_host.Handle, 0);
    }

    private void MoveAway() =>
        SetWindowPos(_source, IntPtr.Zero, Offscreen, Offscreen, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);

    private bool ReadAspect()
    {
        if (DwmQueryThumbnailSourceSize(_thumb, out SIZE size) != 0 || size.cx <= 0 || size.cy <= 0) return false;

        double aspect = (double)size.cx / size.cy;
        if (Math.Abs(aspect - Aspect) < 0.01) return false;
        Aspect = aspect;
        return true;
    }

    private void EnsureHost()
    {
        if (_host is not null) return;

        var parameters = new HwndSourceParameters("DynamicIslandVideo")
        {
            WindowStyle = unchecked((int)0x80000000),            // WS_POPUP, começa escondida
            ExtendedWindowStyle = 0x80 | 0x08000000 | 0x8,       // fora do Alt+Tab, sem foco, sempre no topo
            ParentWindow = _owner,                                // fica sempre acima da ilha
            PositionX = Offscreen,
            PositionY = Offscreen,
            Width = 1,
            Height = 1,
        };
        _host = new HwndSource(parameters) { RootVisual = new Border { Background = Brushes.Black } };
        _host.AddHook(HostHook);

        // Windows 11: cantos arredondados suaves e sem a borda fina do sistema.
        int round = 2;
        _roundedByDwm = DwmSetWindowAttribute(_host.Handle, 33 /* CORNER_PREFERENCE */, ref round, sizeof(int)) == 0;
        int noBorder = unchecked((int)0xFFFFFFFE);
        DwmSetWindowAttribute(_host.Handle, 34 /* BORDER_COLOR */, ref noBorder, sizeof(int));
    }

    private IntPtr HostHook(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        switch (message)
        {
            case 0x0021: // WM_MOUSEACTIVATE: clicar no vídeo não rouba o foco
                handled = true;
                return new IntPtr(3 /* MA_NOACTIVATE */);
            case 0x0202: // WM_LBUTTONUP
                Clicked?.Invoke();
                break;
        }
        return IntPtr.Zero;
    }

    /// <summary>Janela de PiP do Chrome/Edge/Brave/Opera (Chromium) ou do Firefox.</summary>
    private static IntPtr Find(IntPtr ignore)
    {
        IntPtr found = IntPtr.Zero;
        var text = new StringBuilder(256);

        EnumWindows((hwnd, _) =>
        {
            if (hwnd == ignore || !IsWindowVisible(hwnd)) return true;

            text.Clear();
            GetClassName(hwnd, text, text.Capacity);
            string cls = text.ToString();
            if (!cls.StartsWith("Chrome_WidgetWin", StringComparison.Ordinal)
                && !cls.StartsWith("Mozilla", StringComparison.Ordinal)) return true;

            text.Clear();
            GetWindowText(hwnd, text, text.Capacity);
            if (text.Length == 0) return true;
            string title = text.ToString().ToLowerInvariant().Replace("-", "").Replace(" ", "");
            if (!title.Contains("pictureinpicture") && !LooksLikeBrowserPip(hwnd)) return true;

            found = hwnd;
            return false;
        }, IntPtr.Zero);

        return found;
    }

    private static readonly string[] Browsers =
        { "chrome", "msedge", "brave", "opera", "vivaldi", "chromium", "thorium", "arc" };

    /// <summary>
    /// O título do PiP muda com o idioma do navegador ("Ecrã no ecrã" em pt-PT), então a janela também é
    /// reconhecida pelo formato: sempre no topo, sem dona, redimensionável e sem minimizar/maximizar,
    /// pertencente a um navegador (apps Electron usam a mesma classe de janela).
    /// </summary>
    private static bool LooksLikeBrowserPip(IntPtr hwnd)
    {
        const long topmost = 0x8, thickFrame = 0x40000, minMaxBoxes = 0x30000;
        long style = GetWindowLongPtr(hwnd, -16).ToInt64();
        long exStyle = GetWindowLongPtr(hwnd, -20).ToInt64();
        if ((exStyle & topmost) == 0 || (style & thickFrame) == 0 || (style & minMaxBoxes) != 0) return false;
        if (GetWindow(hwnd, 4 /* GW_OWNER */) != IntPtr.Zero) return false;

        try
        {
            GetWindowThreadProcessId(hwnd, out uint pid);
            using var process = System.Diagnostics.Process.GetProcessById((int)pid);
            return Array.IndexOf(Browsers, process.ProcessName.ToLowerInvariant()) >= 0;
        }
        catch
        {
            return false;
        }
    }

    // ---------- P/Invoke ----------

    private const uint SWP_NOSIZE = 0x1, SWP_NOZORDER = 0x4, SWP_NOACTIVATE = 0x10;

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct SIZE { public int cx, cy; }

    [StructLayout(LayoutKind.Sequential)]
    private struct DWM_THUMBNAIL_PROPERTIES
    {
        public int dwFlags;
        public RECT rcDestination;
        public RECT rcSource;
        public byte opacity;
        [MarshalAs(UnmanagedType.Bool)] public bool fVisible;
        [MarshalAs(UnmanagedType.Bool)] public bool fSourceClientAreaOnly;
    }

    private delegate bool EnumProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc callback, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, StringBuilder text, int max);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int max);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hwnd, int command);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hwnd, uint command);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);
    [DllImport("user32.dll")] private static extern int SetWindowRgn(IntPtr hwnd, IntPtr region, bool redraw);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateRoundRectRgn(int left, int top, int right, int bottom, int width, int height);
    [DllImport("dwmapi.dll")] private static extern int DwmRegisterThumbnail(IntPtr destination, IntPtr source, out IntPtr thumbnail);
    [DllImport("dwmapi.dll")] private static extern int DwmUnregisterThumbnail(IntPtr thumbnail);
    [DllImport("dwmapi.dll")] private static extern int DwmUpdateThumbnailProperties(IntPtr thumbnail, ref DWM_THUMBNAIL_PROPERTIES properties);
    [DllImport("dwmapi.dll")] private static extern int DwmQueryThumbnailSourceSize(IntPtr thumbnail, out SIZE size);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
