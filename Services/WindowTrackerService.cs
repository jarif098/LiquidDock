using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using LiquidDock.Models;

namespace LiquidDock.Services;

public sealed class WindowTrackerService
{
    private readonly ShellIconService _iconService;
    private readonly SettingsService _settingsService;
    private readonly int _ownProcessId = Environment.ProcessId;
    private readonly Dictionary<uint, (string ProcName, string ExePath, DateTime CachedAtUtc)> _pidCache = new();
    private DateTime _lastCachePruneUtc = DateTime.UtcNow;

    private static readonly HashSet<string> IgnoredClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Progman",
        "WorkerW",
        "Shell_TrayWnd",
        "Shell_SecondaryTrayWnd",
        "Windows.UI.Core.CoreWindow",
        "NotifyIconOverflowWindow",
        "TopLevelWindowForOverflowXamlIsland",
        "Xaml_WindowedPopupClass",
        "SearchHost",
        "EdgeUiInputTopWndClass",
        "ForegroundStaging"
    };

    private static readonly HashSet<string> IgnoredProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "SearchHost",
        "StartMenuExperienceHost",
        "ShellExperienceHost",
        "TextInputHost",
        "LockApp",
        "SearchApp"
    };

    public WindowTrackerService(ShellIconService iconService, SettingsService settingsService)
    {
        _iconService = iconService;
        _settingsService = settingsService;
    }

    public List<DockItem> BuildDockItems()
    {
        var settings = _settingsService.Current;
        var items = new List<DockItem>();

        if (settings.ShowStartButton)
        {
            items.Add(new DockItem
            {
                Id = "system:start",
                Name = "Start",
                IsStartButton = true,
                IsPinned = true
            });
        }

        // 1. Add pinned apps
        foreach (var pin in settings.PinnedApps)
        {
            var item = new DockItem
            {
                Id = pin.Id,
                Name = pin.Name,
                TargetPath = pin.TargetPath,
                ShortcutPath = pin.ShortcutPath,
                Arguments = pin.Arguments,
                AppUserModelId = pin.AppUserModelId,
                IsPinned = true,
                Icon = _iconService.GetIcon(pin.ShortcutPath, pin.TargetPath, pin.AppUserModelId, 64)
            };
            items.Add(item);
        }

        // 2. Enumerate live open windows
        var openWindows = EnumerateOpenWindows();
        IntPtr fg = Win32Interop.GetForegroundWindow();

        foreach (var win in openWindows)
        {
            win.IsFocused = win.Handle == fg;

            DockItem? match = FindMatchingPinnedItem(items, win);
            if (match != null)
            {
                match.Windows.Add(win);
                if (win.IsFocused) match.IsFocused = true;
            }
            else if (settings.ShowUnpinnedRunningApps)
            {
                string key = !string.IsNullOrWhiteSpace(win.ExecutablePath)
                    ? $"run:{win.ExecutablePath.ToLowerInvariant()}"
                    : $"run:{win.ProcessName.ToLowerInvariant()}";

                DockItem? existingUnpinned = items.FirstOrDefault(i => i.Id == key);
                if (existingUnpinned == null)
                {
                    var icon = _iconService.GetIcon(null, win.ExecutablePath, null, 64)
                               ?? _iconService.GetWindowIcon(win.Handle);
                    existingUnpinned = new DockItem
                    {
                        Id = key,
                        Name = FormatAppName(win.ProcessName, win.Title),
                        TargetPath = win.ExecutablePath,
                        IsPinned = false,
                        Icon = icon
                    };
                    items.Add(existingUnpinned);
                }

                existingUnpinned.Windows.Add(win);
                if (win.IsFocused) existingUnpinned.IsFocused = true;
            }
        }

        return items;
    }

    private DockItem? FindMatchingPinnedItem(List<DockItem> items, WindowInfo win)
    {
        foreach (var item in items)
        {
            if (item.IsStartButton || !item.IsPinned) continue;

            // Match exact executable path
            if (!string.IsNullOrWhiteSpace(item.TargetPath) && !string.IsNullOrWhiteSpace(win.ExecutablePath))
            {
                if (string.Equals(
                    Path.GetFullPath(item.TargetPath),
                    Path.GetFullPath(win.ExecutablePath),
                    StringComparison.OrdinalIgnoreCase))
                {
                    return item;
                }

                string targetExeName = Path.GetFileNameWithoutExtension(item.TargetPath);
                if (!string.IsNullOrWhiteSpace(targetExeName) &&
                    string.Equals(targetExeName, win.ProcessName, StringComparison.OrdinalIgnoreCase))
                {
                    return item;
                }
            }

            // Match friendly name against process name (handles Discord Update.exe launcher shortcuts, Steam, Godot, Blender, etc.)
            string compactPinName = item.Name.Replace(" ", "", StringComparison.OrdinalIgnoreCase);
            string compactProc = win.ProcessName.Replace(" ", "", StringComparison.OrdinalIgnoreCase);
            if (!string.IsNullOrWhiteSpace(compactProc) &&
                (compactPinName.Contains(compactProc, StringComparison.OrdinalIgnoreCase) ||
                 compactProc.Contains(compactPinName, StringComparison.OrdinalIgnoreCase)))
            {
                // Avoid accidental partial hits for tiny names
                if (compactProc.Length >= 4 || string.Equals(compactPinName, compactProc, StringComparison.OrdinalIgnoreCase))
                {
                    return item;
                }
            }
        }

        return null;
    }

    public List<WindowInfo> EnumerateOpenWindows()
    {
        var results = new List<WindowInfo>();
        DateTime now = DateTime.UtcNow;
        if ((now - _lastCachePruneUtc).TotalSeconds > 30)
        {
            _pidCache.Clear();
            _lastCachePruneUtc = now;
        }

        Win32Interop.EnumWindows((hWnd, _) =>
        {
            if (!IsTaskbarCandidateWindow(hWnd)) return true;

            Win32Interop.GetWindowThreadProcessId(hWnd, out uint pid);
            if (pid == 0 || pid == _ownProcessId) return true;

            string title = Win32Interop.GetWindowTitle(hWnd);
            if (string.IsNullOrWhiteSpace(title)) return true;

            if (!TryGetProcessDetails(pid, out string procName, out string exePath))
            {
                return true;
            }
            if (IgnoredProcessNames.Contains(procName)) return true;

            // Special handling for UWP ApplicationFrameWindow
            if (string.Equals(procName, "ApplicationFrameHost", StringComparison.OrdinalIgnoreCase))
            {
                IntPtr coreChild = Win32Interop.FindWindowEx(hWnd, IntPtr.Zero, "Windows.UI.Core.CoreWindow", null);
                if (coreChild != IntPtr.Zero)
                {
                    Win32Interop.GetWindowThreadProcessId(coreChild, out uint childPid);
                    if (childPid != 0 && TryGetProcessDetails(childPid, out string childProc, out string childExe))
                    {
                        procName = childProc;
                        if (!string.IsNullOrWhiteSpace(childExe)) exePath = childExe;
                    }
                }
            }

            results.Add(new WindowInfo
            {
                Handle = hWnd,
                Title = title,
                ProcessName = procName,
                ExecutablePath = exePath,
                IsMinimized = Win32Interop.IsIconic(hWnd)
            });

            return true;
        }, IntPtr.Zero);

        return results;
    }

    private bool TryGetProcessDetails(uint pid, out string procName, out string exePath)
    {
        if (_pidCache.TryGetValue(pid, out var cached) && (DateTime.UtcNow - cached.CachedAtUtc).TotalSeconds < 20)
        {
            procName = cached.ProcName;
            exePath = cached.ExePath;
            return true;
        }

        procName = string.Empty;
        exePath = string.Empty;
        try
        {
            using Process proc = Process.GetProcessById((int)pid);
            procName = proc.ProcessName;
            try
            {
                exePath = proc.MainModule?.FileName ?? string.Empty;
            }
            catch
            {
                // Protected/elevated process MainModule might not be accessible
            }
            _pidCache[pid] = (procName, exePath, DateTime.UtcNow);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool IsTaskbarCandidateWindow(IntPtr hWnd)
    {
        if (!Win32Interop.IsWindowVisible(hWnd)) return false;

        string cls = Win32Interop.GetWindowClassName(hWnd);
        if (IgnoredClasses.Contains(cls)) return false;

        long exStyle = Win32Interop.GetWindowLongPtr(hWnd, Win32Interop.GWL_EXSTYLE).ToInt64();
        bool isAppWindow = (exStyle & Win32Interop.WS_EX_APPWINDOW) != 0;
        bool isToolWindow = (exStyle & Win32Interop.WS_EX_TOOLWINDOW) != 0;
        if (isToolWindow && !isAppWindow) return false;

        IntPtr owner = Win32Interop.GetWindow(hWnd, Win32Interop.GW_OWNER);
        if (owner != IntPtr.Zero && !isAppWindow) return false;

        if (Win32Interop.DwmGetWindowAttribute(hWnd, Win32Interop.DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
        {
            return false;
        }

        if (!Win32Interop.GetWindowRect(hWnd, out Win32Interop.RECT rect)) return false;
        if (rect.Width <= 1 || rect.Height <= 1) return false;

        return true;
    }

    public bool IsFullscreenAppActive()
    {
        try
        {
            if (Win32Interop.SHQueryUserNotificationState(out var state) == 0)
            {
                if (state == Win32Interop.QUERY_USER_NOTIFICATION_STATE.QUNS_RUNNING_D3D_FULL_SCREEN ||
                    state == Win32Interop.QUERY_USER_NOTIFICATION_STATE.QUNS_PRESENTATION_MODE)
                {
                    return true;
                }
            }

            IntPtr fg = Win32Interop.GetForegroundWindow();
            if (fg == IntPtr.Zero) return false;

            Win32Interop.GetWindowThreadProcessId(fg, out uint pid);
            if (pid == _ownProcessId) return false;

            string cls = Win32Interop.GetWindowClassName(fg);
            if (IgnoredClasses.Contains(cls)) return false;

            long style = Win32Interop.GetWindowLongPtr(fg, Win32Interop.GWL_STYLE).ToInt64();
            // Borderless fullscreen or video fullscreen typically lacks WS_CAPTION
            bool hasCaption = (style & Win32Interop.WS_CAPTION) == Win32Interop.WS_CAPTION;
            if (hasCaption && !cls.Contains("Chrome", StringComparison.OrdinalIgnoreCase)) return false;

            if (!Win32Interop.GetWindowRect(fg, out var rect)) return false;
            var screen = System.Windows.Forms.Screen.FromHandle(fg);
            bool coversMonitor =
                rect.Left <= screen.Bounds.Left &&
                rect.Top <= screen.Bounds.Top &&
                rect.Right >= screen.Bounds.Right &&
                rect.Bottom >= screen.Bounds.Bottom;

            return coversMonitor && !hasCaption;
        }
        catch
        {
            return false;
        }
    }

    public void HandleItemClick(DockItem item)
    {
        if (item.IsStartButton)
        {
            TaskbarManager.OpenStartMenu();
            return;
        }

        if (item.Windows.Count == 0)
        {
            LaunchItem(item);
            return;
        }

        if (item.Windows.Count == 1)
        {
            WindowInfo w = item.Windows[0];
            IntPtr fg = Win32Interop.GetForegroundWindow();
            if (fg == w.Handle && !Win32Interop.IsIconic(w.Handle))
            {
                Win32Interop.ShowWindow(w.Handle, Win32Interop.SW_MINIMIZE);
            }
            else
            {
                Win32Interop.ForceForegroundWindow(w.Handle);
            }
            return;
        }

        // Multiple windows: cycle to the next non-focused window or restore minimized one
        IntPtr curFg = Win32Interop.GetForegroundWindow();
        int idx = item.Windows.FindIndex(w => w.Handle == curFg);
        int nextIdx = (idx + 1) % item.Windows.Count;
        Win32Interop.ForceForegroundWindow(item.Windows[nextIdx].Handle);
    }

    public void LaunchItem(DockItem item)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(item.ShortcutPath) && File.Exists(item.ShortcutPath))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = item.ShortcutPath,
                    UseShellExecute = true
                });
                return;
            }

            if (!string.IsNullOrWhiteSpace(item.AppUserModelId))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = $@"shell:AppsFolder\{item.AppUserModelId}",
                    UseShellExecute = true
                });
                return;
            }

            if (!string.IsNullOrWhiteSpace(item.TargetPath))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = item.TargetPath,
                    Arguments = item.Arguments ?? string.Empty,
                    UseShellExecute = true
                });
            }
        }
        catch
        {
            // Ignore failed launch gracefully
        }
    }

    public static void CloseWindow(IntPtr hWnd)
    {
        if (hWnd != IntPtr.Zero)
        {
            Win32Interop.PostMessage(hWnd, Win32Interop.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
        }
    }

    private static string FormatAppName(string processName, string windowTitle)
    {
        if (string.IsNullOrWhiteSpace(processName)) return windowTitle;
        if (string.Equals(processName, "explorer", StringComparison.OrdinalIgnoreCase)) return "File Explorer";
        if (string.Equals(processName, "Code", StringComparison.OrdinalIgnoreCase)) return "VS Code";
        if (string.Equals(processName, "chrome", StringComparison.OrdinalIgnoreCase)) return "Google Chrome";
        if (string.Equals(processName, "msedge", StringComparison.OrdinalIgnoreCase)) return "Microsoft Edge";
        if (string.Equals(processName, "WindowsTerminal", StringComparison.OrdinalIgnoreCase)) return "Terminal";
        return char.ToUpperInvariant(processName[0]) + processName[1..];
    }
}
