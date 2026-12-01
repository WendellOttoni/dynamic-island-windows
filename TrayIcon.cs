using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace DynamicIsland;

/// <summary>Ícone na bandeja do sistema com as opções do aplicativo.</summary>
public sealed class TrayIcon : IDisposable
{
    private readonly NotifyIcon _icon;
    private readonly Icon _image;

    public TrayIcon(Action resetPosition, Action exit)
    {
        _image = CreateIcon();

        var startup = new ToolStripMenuItem("Iniciar com o Windows")
        {
            CheckOnClick = true,
            Checked = StartupManager.IsEnabled,
        };
        startup.Click += (_, _) => StartupManager.SetEnabled(startup.Checked);

        var menu = new ContextMenuStrip();
        // A opção também existe nas configurações do cartão: relê o estado real ao abrir o menu.
        menu.Opening += (_, _) => startup.Checked = StartupManager.IsEnabled;
        menu.Items.Add("Reiniciar Posição", null, (_, _) => resetPosition());
        menu.Items.Add(startup);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Fechar Aplicativo", null, (_, _) => exit());

        _icon = new NotifyIcon
        {
            Icon = _image,
            Text = "Dynamic Island",
            ContextMenuStrip = menu,
            Visible = true,
        };
    }

    /// <summary>Desenha uma pílula escura com contorno claro (visível em barras claras e escuras).</summary>
    private static Icon CreateIcon()
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);

            var rect = new RectangleF(3, 9, 26, 14);
            using var path = new GraphicsPath();
            float d = rect.Height;
            path.AddArc(rect.Left, rect.Top, d, d, 90, 180);
            path.AddArc(rect.Right - d, rect.Top, d, d, 270, 180);
            path.CloseFigure();

            using var fill = new SolidBrush(Color.FromArgb(0x12, 0x12, 0x12));
            using var pen = new Pen(Color.White, 2f);
            g.FillPath(fill, path);
            g.DrawPath(pen, path);
        }

        IntPtr handle = bmp.GetHicon();
        try
        {
            using var temp = Icon.FromHandle(handle);
            return (Icon)temp.Clone();
        }
        finally
        {
            DestroyIcon(handle);
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr handle);

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
        _image.Dispose();
    }
}
