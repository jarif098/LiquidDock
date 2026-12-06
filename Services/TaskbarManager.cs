using System;
using System.Collections.Generic;
using System.IO;
using System.Windows.Threading;

namespace LiquidDock.Services;

public sealed class TaskbarManager : IDisposable
{
    private readonly string _flagFilePath;
    private readonly List<IntPtr> _hiddenHandles = new();
    private readonly DispatcherTimer _enforceTimer;
    private readonly DispatcherTimer _qsAnchorTimer;
    private Win32Interop.WinEventDelegate? _winEventDelegate;
    private IntPtr _showHook = IntPtr.Zero;
    private bool _isHiddenByUs;
    private bool _disposed;

    private IntPtr _trackedQsHwnd = IntPtr.Zero;
    private IntPtr _qsPrevForeground = IntPtr.Zero;
    private DateTime _qsSearchDeadlineUtc = DateTime.MinValue;
    private int _qsAnchorCenterPx;
    private int _qsAnchorTopPx;
    private int _qsScreenLeftPx;
    private int _qsScreenTopPx;
    private int _qsScreenWidthPx;
    private int _qsScreenHeightPx;
    private readonly HashSet<uint> _shellHostPids = new();
    private DateTime _shellHostPidsUpdatedUtc = DateTime.MinValue;

    public bool IsTaskbarHidden => _isHiddenByUs;

    public TaskbarManager()
    {
        string appData = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "LiquidDock");
        Directory.CreateDirectory(appData);
        _flagFilePath = Path.Combine(appData, "taskbar_hidden.flag");

        _enforceTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(80)
        };
        _enforceTimer.Tick += (_, _) => EnforceHiddenTick();

        _qsAnchorTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(16)
        };
        _qsAnchorTimer.Tick += (_, _) => QuickSettingsAnchorTick();

        if (File.Exists(_flagFilePath))
        {
            RestoreTaskbar(force: true);
        }
    }

    public void SetTaskbarHidden(bool hide)
    {
        if (hide)
        {
            HideTaskbar();
        }
        else
        {
            RestoreTaskbar(force: true);
        }
    }

    public void HideTaskbar()
    {
        _isHiddenByUs = true;
        InstallInstantWinEventHook();
        EnforceHiddenTick();
        _enforceTimer.Start();

        try { File.WriteAllText(_flagFilePath, DateTime.UtcNow.ToString("O")); } catch { }
    }

    private void InstallInstantWinEventHook()
    {
        if (_showHook != IntPtr.Zero) return;

        IntPtr primary = Win32Interop.FindWindow("Shell_TrayWnd", null);
        if (primary == IntPtr.Zero) return;

        uint tid = Win32Interop.GetWindowThreadProcessId(primary, out uint pid);
        if (pid == 0) return;

        // Keep delegate rooted in field so GC never collects callback while hooked
        _winEventDelegate = OnExplorerWinEvent;
        _showHook = Win32Interop.SetWinEventHook(
            Win32Interop.EVENT_OBJECT_SHOW,
            Win32Interop.EVENT_OBJECT_LOCATIONCHANGE,
            IntPtr.Zero,
            _winEventDelegate,
            pid,
            tid,
            Win32Interop.WINEVENT_OUTOFCONTEXT | Win32Interop.WINEVENT_SKIPOWNPROCESS);
    }

    private void UninstallWinEventHook()
    {
        if (_showHook != IntPtr.Zero)
        {
            Win32Interop.UnhookWinEvent(_showHook);
            _showHook = IntPtr.Zero;
        }
        _winEventDelegate = null;
    }

    private void OnExplorerWinEvent(
        IntPtr hWinEventHook,
        uint eventType,
        IntPtr hwnd,
        int idObject,
        int idChild,
        uint dwEventThread,
        uint dwmsEventTime)
    {
        if (!_isHiddenByUs || _disposed || hwnd == IntPtr.Zero || idObject != 0) return;

        if (_hiddenHandles.Contains(hwnd))
        {
            HideHandleImmediately(hwnd);
            return;
        }

        string cls = Win32Interop.GetWindowClassName(hwnd);
        if (cls == "Shell_TrayWnd" || cls == "Shell_SecondaryTrayWnd")
        {
            if (!_hiddenHandles.Contains(hwnd)) _hiddenHandles.Add(hwnd);
            HideHandleImmediately(hwnd);
        }
    }

    private void EnforceHiddenTick()
    {
        if (!_isHiddenByUs || _disposed) return;

        if (_showHook == IntPtr.Zero)
        {
            InstallInstantWinEventHook();
        }

        var handles = FindAllTaskbarHandles();
        foreach (IntPtr hWnd in handles)
        {
            if (hWnd == IntPtr.Zero) continue;
            if (!_hiddenHandles.Contains(hWnd))
            {
                _hiddenHandles.Add(hWnd);
            }

            if (Win32Interop.IsWindowVisible(hWnd))
            {
                HideHandleImmediately(hWnd);
            }
        }
    }

    private static void HideHandleImmediately(IntPtr hWnd)
    {
        Win32Interop.ShowWindow(hWnd, Win32Interop.SW_HIDE);
        Win32Interop.SetWindowPos(
            hWnd,
            IntPtr.Zero,
            0, 0, 0, 0,
            Win32Interop.SWP_HIDEWINDOW | Win32Interop.SWP_NOMOVE | Win32Interop.SWP_NOSIZE | Win32Interop.SWP_NOZORDER | Win32Interop.SWP_NOACTIVATE);
    }

    public void RestoreTaskbar(bool force = false)
    {
        _enforceTimer.Stop();
        UninstallWinEventHook();

        if (!force && !_isHiddenByUs && _hiddenHandles.Count == 0)
        {
            return;
        }

        _isHiddenByUs = false;

        foreach (IntPtr hWnd in _hiddenHandles)
        {
            if (hWnd != IntPtr.Zero)
            {
                Win32Interop.ShowWindow(hWnd, Win32Interop.SW_SHOW);
                Win32Interop.SetWindowPos(
                    hWnd,
                    IntPtr.Zero,
                    0, 0, 0, 0,
                    Win32Interop.SWP_SHOWWINDOW | Win32Interop.SWP_NOMOVE | Win32Interop.SWP_NOSIZE | Win32Interop.SWP_NOZORDER | Win32Interop.SWP_NOACTIVATE);
            }
        }

        foreach (IntPtr hWnd in FindAllTaskbarHandles())
        {
            Win32Interop.ShowWindow(hWnd, Win32Interop.SW_SHOW);
        }

        _hiddenHandles.Clear();

        try
        {
            if (File.Exists(_flagFilePath))
            {
                File.Delete(_flagFilePath);
            }
        }
        catch { }
    }

    public static void EnsureVisibleEmergency()
    {
        foreach (IntPtr hWnd in FindAllTaskbarHandles())
        {
            Win32Interop.ShowWindow(hWnd, Win32Interop.SW_SHOW);
        }
    }

    public static void OpenStartMenu() => Win32Interop.SendKeyCombo(Win32Interop.VK_LWIN);
    public static void OpenNotifications() => Win32Interop.SendKeyCombo(Win32Interop.VK_LWIN, Win32Interop.VK_N);
    public static void OpenQuickSettings() => Win32Interop.SendKeyCombo(Win32Interop.VK_LWIN, Win32Interop.VK_A);
    public static void OpenTaskView() => Win32Interop.SendKeyCombo(Win32Interop.VK_LWIN, Win32Interop.VK_TAB);
    public static void OpenCastAndAudio() => Win32Interop.SendKeyCombo(Win32Interop.VK_LWIN, Win32Interop.VK_K);

    public void OpenQuickSettingsAboveDock(
        int anchorCenterPx,
        int anchorTopPx,
        int screenLeftPx,
        int screenTopPx,
        int screenWidthPx,
        int screenHeightPx)
    {
        _qsAnchorCenterPx = anchorCenterPx;
        _qsAnchorTopPx = anchorTopPx;
        _qsScreenLeftPx = screenLeftPx;
        _qsScreenTopPx = screenTopPx;
        _qsScreenWidthPx = screenWidthPx;
        _qsScreenHeightPx = screenHeightPx;

        // If already open & visible, Win+A toggles it closed cleanly
        IntPtr existing = FindVisibleQuickSettingsWindow();
        if (existing != IntPtr.Zero)
        {
            _trackedQsHwnd = IntPtr.Zero;
            _qsAnchorTimer.Stop();
            OpenQuickSettings();
            return;
        }

        _trackedQsHwnd = IntPtr.Zero;
        _qsPrevForeground = Win32Interop.GetForegroundWindow();
        _qsSearchDeadlineUtc = DateTime.UtcNow.AddMilliseconds(1800);
        _qsAnchorTimer.Interval = TimeSpan.FromMilliseconds(15);
        _qsAnchorTimer.Start();

        OpenQuickSettings();
    }

    private void QuickSettingsAnchorTick()
    {
        if (_disposed)
        {
            _qsAnchorTimer.Stop();
            return;
        }

        if (_trackedQsHwnd == IntPtr.Zero)
        {
            _trackedQsHwnd = FindVisibleQuickSettingsWindow();
            if (_trackedQsHwnd == IntPtr.Zero)
            {
                if (DateTime.UtcNow > _qsSearchDeadlineUtc)
                {
                    _qsAnchorTimer.Stop();
                }
                return;
            }
        }

        if (!IsWindowUncloakedVisible(_trackedQsHwnd))
        {
            _trackedQsHwnd = IntPtr.Zero;
            _qsAnchorTimer.Stop();
            return;
        }

        if (Win32Interop.GetWindowRect(_trackedQsHwnd, out var rect))
        {
            int w = rect.Width;
            int h = rect.Height;
            if (w > 120 && w < (int)(_qsScreenWidthPx * 0.65) &&
                h > 120 && h < (int)(_qsScreenHeightPx * 0.95))
            {
                int targetX = Math.Clamp(
                    _qsAnchorCenterPx - w / 2,
                    _qsScreenLeftPx + 12,
                    _qsScreenLeftPx + _qsScreenWidthPx - w - 12);
                int targetY = Math.Max(_qsScreenTopPx + 12, _qsAnchorTopPx - h - 12);

                if (Math.Abs(rect.Left - targetX) > 2 || Math.Abs(rect.Top - targetY) > 2)
                {
                    Win32Interop.SetWindowPos(
                        _trackedQsHwnd,
                        IntPtr.Zero,
                        targetX,
                        targetY,
                        0,
                        0,
                        Win32Interop.SWP_NOSIZE | Win32Interop.SWP_NOZORDER | Win32Interop.SWP_NOACTIVATE);
                }
            }
        }

        // After initial fast positioning, drop to light 55ms tracking in case height resizes (e.g. Wi-Fi list)
        if (_qsAnchorTimer.Interval.TotalMilliseconds < 40 && DateTime.UtcNow > _qsSearchDeadlineUtc.AddMilliseconds(-950))
        {
            _qsAnchorTimer.Interval = TimeSpan.FromMilliseconds(55);
        }
    }

    private IntPtr FindVisibleQuickSettingsWindow()
    {
        RefreshShellHostPids();
        if (_shellHostPids.Count == 0) return IntPtr.Zero;

        // 1. Prefer the newly foregrounded Quick Settings window
        IntPtr fg = Win32Interop.GetForegroundWindow();
        if (fg != IntPtr.Zero && fg != _qsPrevForeground && IsQuickSettingsCandidate(fg))
        {
            return fg;
        }

        // 2. Scan top-level windows belonging to ShellHost / ShellExperienceHost
        IntPtr found = IntPtr.Zero;
        Win32Interop.EnumWindows((hWnd, _) =>
        {
            if (IsQuickSettingsCandidate(hWnd))
            {
                found = hWnd;
                return false;
            }
            return true;
        }, IntPtr.Zero);

        return found;
    }

    private bool IsQuickSettingsCandidate(IntPtr hWnd)
    {
        if (!IsWindowUncloakedVisible(hWnd)) return false;

        string cls = Win32Interop.GetWindowClassName(hWnd);
        if (cls == "Shell_TrayWnd" || cls == "Shell_SecondaryTrayWnd" ||
            cls == "Progman" || cls == "WorkerW" || cls == "CabinetWClass")
            return false;

        Win32Interop.GetWindowThreadProcessId(hWnd, out uint pid);
        if (!_shellHostPids.Contains(pid)) return false;

        if (!Win32Interop.GetWindowRect(hWnd, out var r)) return false;
        int maxW = Math.Max(700, (int)(_qsScreenWidthPx * 0.55));
        int maxH = Math.Max(1000, (int)(_qsScreenHeightPx * 0.95));
        if (r.Width < 200 || r.Width > maxW || r.Height < 150 || r.Height > maxH)
            return false;

        string title = Win32Interop.GetWindowTitle(hWnd);
        if (!string.IsNullOrEmpty(title) &&
            (title.Contains("Control Center", StringComparison.OrdinalIgnoreCase) ||
             title.Contains("Quick settings", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        return cls == "Windows.UI.Core.CoreWindow"
            || cls == "ControlCenterWindow"
            || cls == "WinUIDesktopWin32WindowClass"
            || cls == "Xaml_WindowedPopupClass"
            || cls == "TopLevelWindowForOverflowXamlIsland";
    }

    private static bool IsWindowUncloakedVisible(IntPtr hWnd)
    {
        if (hWnd == IntPtr.Zero || !Win32Interop.IsWindowVisible(hWnd)) return false;
        if (Win32Interop.DwmGetWindowAttribute(hWnd, Win32Interop.DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
            return false;
        return true;
    }

    private void RefreshShellHostPids()
    {
        if (_shellHostPids.Count > 0 && (DateTime.UtcNow - _shellHostPidsUpdatedUtc).TotalSeconds < 10)
            return;

        _shellHostPids.Clear();
        foreach (string name in new[] { "ShellHost", "ShellExperienceHost", "explorer" })
        {
            try
            {
                var procs = System.Diagnostics.Process.GetProcessesByName(name);
                foreach (var p in procs)
                {
                    _shellHostPids.Add((uint)p.Id);
                    p.Dispose();
                }
            }
            catch { }
        }
        _shellHostPidsUpdatedUtc = DateTime.UtcNow;
    }

    public static void OpenTaskManager()
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = "taskmgr.exe",
                UseShellExecute = true
            });
        }
        catch { }
    }

    public static void ShowDesktop() => Win32Interop.SendKeyCombo(Win32Interop.VK_LWIN, 0x44);
    public static void OpenSnippingTool() => Win32Interop.SendKeyCombo(Win32Interop.VK_LWIN, 0x10, 0x53); // Win+Shift+S

    private static List<IntPtr> FindAllTaskbarHandles()
    {
        var result = new List<IntPtr>();
        IntPtr primary = Win32Interop.FindWindow("Shell_TrayWnd", null);
        if (primary != IntPtr.Zero) result.Add(primary);

        IntPtr sec = IntPtr.Zero;
        while ((sec = Win32Interop.FindWindowEx(IntPtr.Zero, sec, "Shell_SecondaryTrayWnd", null)) != IntPtr.Zero)
        {
            result.Add(sec);
        }
        return result;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _enforceTimer.Stop();
        _qsAnchorTimer.Stop();
        UninstallWinEventHook();
        RestoreTaskbar(force: true);
    }
}
