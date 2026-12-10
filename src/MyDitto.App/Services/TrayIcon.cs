using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace MyDitto.App.Services;

/// <summary>System tray icon and menu (APP-1, CAP-8).</summary>
public sealed class TrayIcon : IDisposable
{
    private readonly NotifyIcon _icon;
    private readonly ToolStripMenuItem _pauseItem;
    private readonly Icon _normalIcon = CreateIcon(Color.FromArgb(0x2D, 0x6C, 0xDF));
    private readonly Icon _pausedIcon = CreateIcon(Color.FromArgb(0x8A, 0x8A, 0x8A));

    public TrayIcon(AppHost host)
    {
        var menu = new ContextMenuStrip();
        var show = new ToolStripMenuItem("Show history", null, (_, _) => host.ShowPopup(IntPtr.Zero));
        show.Font = new Font(show.Font, System.Drawing.FontStyle.Bold);
        _pauseItem = new ToolStripMenuItem("Pause monitoring", null, (_, _) => host.TogglePause());
        menu.Items.Add(show);
        menu.Items.Add(_pauseItem);
        menu.Items.Add(new ToolStripMenuItem("Settings…", null, (_, _) => host.ShowSettings()));
        menu.Items.Add(new ToolStripMenuItem("Clear history…", null, (_, _) => host.ConfirmClearHistory()));
        menu.Items.Add(new ToolStripMenuItem("About", null, (_, _) => host.ShowAbout()));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem("Exit", null, (_, _) => host.Exit()));

        _icon = new NotifyIcon
        {
            Icon = _normalIcon,
            Text = "myDitto",
            ContextMenuStrip = menu,
            Visible = true,
        };
        _icon.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left) host.ShowPopup(IntPtr.Zero);
        };
    }

    public void SetPaused(bool paused)
    {
        _pauseItem.Text = paused ? "Resume monitoring" : "Pause monitoring";
        _icon.Icon = paused ? _pausedIcon : _normalIcon;
        _icon.Text = paused ? "myDitto (paused)" : "myDitto";
    }

    public void Notify(string title, string text, ToolTipIcon icon = ToolTipIcon.Info) =>
        _icon.ShowBalloonTip(4000, title, text, icon);

    private static Icon CreateIcon(Color color)
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);
            using var path = new GraphicsPath();
            var r = new Rectangle(3, 2, 26, 28);
            const int radius = 6;
            path.AddArc(r.Left, r.Top, radius, radius, 180, 90);
            path.AddArc(r.Right - radius, r.Top, radius, radius, 270, 90);
            path.AddArc(r.Right - radius, r.Bottom - radius, radius, radius, 0, 90);
            path.AddArc(r.Left, r.Bottom - radius, radius, radius, 90, 90);
            path.CloseFigure();
            using var fill = new SolidBrush(color);
            g.FillPath(fill, path);
            using var pen = new Pen(Color.White, 2.5f);
            g.DrawLine(pen, 9, 11, 23, 11);
            g.DrawLine(pen, 9, 16, 23, 16);
            g.DrawLine(pen, 9, 21, 18, 21);
        }
        var handle = bmp.GetHicon();
        try
        {
            return (Icon)Icon.FromHandle(handle).Clone();
        }
        finally
        {
            DestroyIcon(handle);
        }
    }

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr hIcon);

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
        _normalIcon.Dispose();
        _pausedIcon.Dispose();
    }
}
