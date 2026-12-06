using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace LiquidDock.Services;

public sealed class TrayIconService : IDisposable
{
    private readonly NotifyIcon _notifyIcon;
    private readonly Icon _trayIconBitmap;
    private IntPtr _rawIconHandle;

    public TrayIconService(
        Action openSettings,
        Action openControlCenter,
        Action toggleDock,
        Action toggleNotch,
        Action toggleTaskbar,
        Action quitApp)
    {
        _trayIconBitmap = CreateCustomIcon(out _rawIconHandle);

        var menu = new ContextMenuStrip();
        menu.Items.Add("LiquidDock Settings...", null, (_, _) => openSettings());
        menu.Items.Add("Windows Quick Settings (Win + A)", null, (_, _) => openControlCenter());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Toggle Bottom Dock", null, (_, _) => toggleDock());
        menu.Items.Add("Toggle Top Media Notch", null, (_, _) => toggleNotch());
        menu.Items.Add("Show / Hide Windows Taskbar", null, (_, _) => toggleTaskbar());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Quit & Restore Windows Taskbar", null, (_, _) => quitApp());

        _notifyIcon = new NotifyIcon
        {
            Icon = _trayIconBitmap,
            Text = "LiquidDock — Mac-style Dock & Media Notch",
            ContextMenuStrip = menu,
            Visible = true
        };

        _notifyIcon.DoubleClick += (_, _) => openSettings();
    }

    private static Icon CreateCustomIcon(out IntPtr hIcon)
    {
        hIcon = IntPtr.Zero;
        try
        {
            var asm = typeof(TrayIconService).Assembly;
            using var stream = asm.GetManifestResourceStream("LiquidDock.Assets.app.ico");
            if (stream != null)
            {
                return new Icon(stream, 32, 32);
            }
        }
        catch { }

        using var bmp = new Bitmap(32, 32);
        using (Graphics g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);
            using var bgBrush = new SolidBrush(Color.FromArgb(255, 114, 102, 186));
            g.FillEllipse(bgBrush, 2, 2, 28, 28);
        }

        hIcon = bmp.GetHicon();
        return Icon.FromHandle(hIcon);
    }

    public void Dispose()
    {
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _trayIconBitmap.Dispose();
        if (_rawIconHandle != IntPtr.Zero)
        {
            Win32Interop.DestroyIcon(_rawIconHandle);
            _rawIconHandle = IntPtr.Zero;
        }
    }
}
