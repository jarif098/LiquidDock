using System;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LiquidDock.Models;
using LiquidDock.Services;
using LiquidDock.Views;

namespace LiquidDock;

public partial class App : System.Windows.Application
{
    private const int HotkeyToggleTaskbarId = 9001;
    private const int HotkeyOpenSettingsId = 9002;

    private Mutex? _singleInstanceMutex;
    private TaskbarManager? _taskbarManager;
    private SettingsService? _settingsService;
    private ShellIconService? _iconService;
    private WallpaperBlurService? _wallpaperService;
    private WindowTrackerService? _windowTracker;
    private MediaService? _mediaService;
    private AudioVolumeService? _audioService;
    private SystemStatsService? _statsService;
    private TrayIconService? _trayIconService;

    private DockWindow? _dockWindow;
    private NotchWindow? _notchWindow;
    private SettingsWindow? _settingsWindow;
    private HwndSource? _hotkeyHwndSource;
    private bool _exiting;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _settingsService = new SettingsService();
        _taskbarManager = new TaskbarManager();
        _iconService = new ShellIconService();
        _wallpaperService = new WallpaperBlurService();
        _windowTracker = new WindowTrackerService(_iconService, _settingsService);
        _mediaService = new MediaService();
        _audioService = new AudioVolumeService();
        _statsService = new SystemStatsService();

        int verifyIdx = Array.IndexOf(e.Args, "--verify-render");
        if (verifyIdx >= 0 && verifyIdx + 1 < e.Args.Length)
        {
            RunVerifyRender(e.Args[verifyIdx + 1]);
            Shutdown();
            return;
        }

        _singleInstanceMutex = new Mutex(true, "Global\\LiquidDock_SingleInstance_Mutex", out bool createdNew);
        if (!createdNew)
        {
            Shutdown();
            return;
        }

        AppDomain.CurrentDomain.ProcessExit += (_, _) => TaskbarManager.EnsureVisibleEmergency();
        AppDomain.CurrentDomain.UnhandledException += (_, _) => TaskbarManager.EnsureVisibleEmergency();
        DispatcherUnhandledException += (_, args) =>
        {
            TaskbarManager.EnsureVisibleEmergency();
            args.Handled = false;
        };
        SessionEnding += (_, _) => _taskbarManager?.RestoreTaskbar(force: true);

        _dockWindow = new DockWindow(
            _settingsService,
            _windowTracker,
            _wallpaperService,
            _mediaService,
            _audioService,
            _statsService,
            _taskbarManager,
            OpenSettings,
            ToggleNotch,
            QuitCleanly);

        _notchWindow = new NotchWindow(
            _settingsService,
            _mediaService,
            _audioService,
            _windowTracker,
            _statsService,
            _taskbarManager,
            OpenSettings,
            () => TaskbarManager.OpenQuickSettings());

        _trayIconService = new TrayIconService(
            OpenSettings,
            () => TaskbarManager.OpenQuickSettings(),
            ToggleDock,
            ToggleNotch,
            ToggleWindowsTaskbar,
            QuitCleanly);

        _dockWindow.Show();
        _notchWindow.Show();

        if (_settingsService.Current.AutoHideWindowsTaskbar)
        {
            _taskbarManager.HideTaskbar();
        }

        RegisterGlobalHotkeys();

        if (Array.Exists(e.Args, a => a.Equals("--settings", StringComparison.OrdinalIgnoreCase)))
        {
            OpenSettings();
        }

        // Trim startup working set once initial UI/icons settle, then gently every 45s if bloated
        var trimTimer = new System.Windows.Threading.DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(2.0)
        };
        trimTimer.Tick += (_, _) =>
        {
            if (trimTimer.Interval.TotalSeconds < 10)
            {
                Win32Interop.TrimMemory();
                trimTimer.Interval = TimeSpan.FromSeconds(45);
            }
            else
            {
                try
                {
                    using var p = System.Diagnostics.Process.GetCurrentProcess();
                    if (p.WorkingSet64 > 52L * 1024 * 1024)
                    {
                        Win32Interop.TrimMemory();
                    }
                }
                catch { }
            }
        };
        trimTimer.Start();
    }

    private void RegisterGlobalHotkeys()
    {
        if (_dockWindow == null) return;
        IntPtr hwnd = new WindowInteropHelper(_dockWindow).Handle;
        _hotkeyHwndSource = HwndSource.FromHwnd(hwnd);
        _hotkeyHwndSource?.AddHook(HotkeyWndProc);

        Win32Interop.RegisterHotKey(
            hwnd,
            HotkeyToggleTaskbarId,
            Win32Interop.MOD_CONTROL | Win32Interop.MOD_ALT | Win32Interop.MOD_SHIFT | Win32Interop.MOD_NOREPEAT,
            0x54); // 'T'

        Win32Interop.RegisterHotKey(
            hwnd,
            HotkeyOpenSettingsId,
            Win32Interop.MOD_CONTROL | Win32Interop.MOD_ALT | Win32Interop.MOD_SHIFT | Win32Interop.MOD_NOREPEAT,
            0x53); // 'S'
    }

    private IntPtr HotkeyWndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == Win32Interop.WM_HOTKEY)
        {
            int id = wParam.ToInt32();
            if (id == HotkeyToggleTaskbarId)
            {
                ToggleWindowsTaskbar();
                handled = true;
            }
            else if (id == HotkeyOpenSettingsId)
            {
                OpenSettings();
                handled = true;
            }
        }
        return IntPtr.Zero;
    }

    private void OpenSettings()
    {
        if (_settingsService == null || _taskbarManager == null) return;
        if (_settingsWindow == null)
        {
            _settingsWindow = new SettingsWindow(_settingsService, _taskbarManager, QuitCleanly);
            _settingsWindow.Closed += (_, _) =>
            {
                _settingsWindow = null;
                Win32Interop.TrimMemory();
            };
        }
        _settingsWindow.Show();
        if (_settingsWindow.WindowState == WindowState.Minimized)
        {
            _settingsWindow.WindowState = WindowState.Normal;
        }
        _settingsWindow.Activate();
    }

    private void ToggleDock()
    {
        if (_settingsService == null) return;
        _settingsService.Current.EnableBottomDock = !_settingsService.Current.EnableBottomDock;
        _settingsService.Save();
    }

    private void ToggleNotch()
    {
        if (_settingsService == null) return;
        _settingsService.Current.EnableTopNotch = !_settingsService.Current.EnableTopNotch;
        _settingsService.Save();
    }

    private void ToggleWindowsTaskbar()
    {
        if (_taskbarManager == null || _settingsService == null) return;
        bool nextHide = !_taskbarManager.IsTaskbarHidden;
        _settingsService.Current.AutoHideWindowsTaskbar = nextHide;
        _taskbarManager.SetTaskbarHidden(nextHide);
        _settingsService.Save();
    }

    private void QuitCleanly()
    {
        if (_exiting) return;
        _exiting = true;

        try
        {
            if (_dockWindow != null)
            {
                IntPtr hwnd = new WindowInteropHelper(_dockWindow).Handle;
                Win32Interop.UnregisterHotKey(hwnd, HotkeyToggleTaskbarId);
                Win32Interop.UnregisterHotKey(hwnd, HotkeyOpenSettingsId);
            }
        }
        catch { }

        _taskbarManager?.Dispose();
        _trayIconService?.Dispose();
        _mediaService?.Dispose();
        _wallpaperService?.Dispose();
        _dockWindow?.Close();
        _notchWindow?.Close();
        _singleInstanceMutex?.Dispose();

        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _taskbarManager?.RestoreTaskbar(force: true);
        base.OnExit(e);
    }

    private void RunVerifyRender(string outputDir)
    {
        Directory.CreateDirectory(outputDir);
        string origTheme = _settingsService!.Current.ThemeId;
        double origOpacity = _settingsService.Current.DockGlassOpacity;
        DockDesignStyle origDesign = _settingsService.Current.DockDesign;
        NotchDesignStyle origNotch = _settingsService.Current.NotchDesign;

        var dock = new DockWindow(
            _settingsService,
            _windowTracker!,
            _wallpaperService!,
            _mediaService!,
            _audioService!,
            _statsService!,
            _taskbarManager!,
            () => { },
            () => { },
            () => { });

        var notch = new NotchWindow(
            _settingsService,
            _mediaService!,
            _audioService!,
            _windowTracker!,
            _statsService!,
            _taskbarManager!,
            () => { },
            () => { });

        // 1. Clean Apple Clear Glass + Apple Ocean Glass + macOS Sequoia Light
        _settingsService.Current.ThemeId = "apple-clear-glass";
        _settingsService.Current.DockGlassOpacity = 0.38;
        _settingsService.Current.DockDesign = DockDesignStyle.LiquidWave;
        dock.RenderPreviewToPng(Path.Combine(outputDir, "v4_apple_clear_glass.png"), 2);

        _settingsService.Current.ThemeId = "apple-ocean-glass";
        _settingsService.Current.DockGlassOpacity = 0.44;
        _settingsService.Current.DockDesign = DockDesignStyle.LiquidWave;
        dock.RenderPreviewToPng(Path.Combine(outputDir, "v4_apple_ocean_glass.png"), 0);

        _settingsService.Current.ThemeId = "apple-sequoia-light";
        _settingsService.Current.DockGlassOpacity = 0.56;
        _settingsService.Current.DockDesign = DockDesignStyle.MacClassicPill;
        dock.RenderPreviewToPng(Path.Combine(outputDir, "v4_apple_light_pill.png"), null);

        // 2. Render Multi-Window Switcher Popup preview
        _settingsService.Current.ThemeId = "apple-sequoia-dark";
        var previewPop = new WindowPreviewPopup(_settingsService);
        var sampleMulti = new DockItem
        {
            Id = "pin:google chrome",
            Name = "Google Chrome",
            Icon = _iconService!.GetIcon(null, @"C:\Program Files\Google\Chrome\Application\chrome.exe", null, 64),
            Windows = new System.Collections.Generic.List<WindowInfo>
            {
                new() { Title = "YouTube — Google Chrome", IsFocused = true, IsMinimized = false },
                new() { Title = "Facebook — Google Chrome", IsFocused = false, IsMinimized = true }
            }
        };
        previewPop.ShowForItem(sampleMulti, 400, 300, 1920);
        RenderWindowToPng(previewPop, Path.Combine(outputDir, "v4_window_switcher.png"), 462, 174);
        previewPop.Close();

        // 3. Render SettingsWindow preview
        _settingsService.Current.ThemeId = "apple-clear-glass";
        var sw = new SettingsWindow(_settingsService, _taskbarManager!, () => { });
        RenderWindowToPng(sw, Path.Combine(outputDir, "v4_settings.png"), 930, 680);
        sw.Close();

        // Restore user's settings
        _settingsService.Current.ThemeId = origTheme;
        _settingsService.Current.DockGlassOpacity = origOpacity;
        _settingsService.Current.DockDesign = origDesign;
        _settingsService.Current.NotchDesign = origNotch;

        dock.Close();
        notch.Close();
        _mediaService?.Dispose();
        _wallpaperService?.Dispose();
    }

    private static void RenderWindowToPng(Window win, string path, double w, double h)
    {
        if (win.Content is not FrameworkElement fe) return;
        fe.Measure(new Size(w, h));
        fe.Arrange(new Rect(0, 0, w, h));
        fe.UpdateLayout();

        var dv = new DrawingVisual();
        using (DrawingContext dc = dv.RenderOpen())
        {
            Brush bg = win.Background ?? Brushes.Transparent;
            dc.DrawRectangle(bg, null, new Rect(0, 0, w, h));
            dc.DrawRectangle(new VisualBrush(fe) { Stretch = Stretch.None }, null, new Rect(0, 0, w, h));
        }

        var rtb = new RenderTargetBitmap((int)(w * 1.5), (int)(h * 1.5), 144, 144, PixelFormats.Pbgra32);
        rtb.Render(dv);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(path);
        enc.Save(fs);
    }
}
