using System;
using System.Collections.Generic;

namespace LiquidDock.Models;

public class PinnedAppEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = string.Empty;
    public string TargetPath { get; set; } = string.Empty;
    public string ShortcutPath { get; set; } = string.Empty;
    public string Arguments { get; set; } = string.Empty;
    public string AppUserModelId { get; set; } = string.Empty;
}

public class DockSettings
{
    // Core toggles
    public bool EnableBottomDock { get; set; } = true;
    public bool EnableTopNotch { get; set; } = true;
    public bool AutoHideWindowsTaskbar { get; set; } = true;
    public bool AutoHideInFullscreen { get; set; } = true;
    public bool DockAutoHide { get; set; } = false;
    public double DockHideDelaySeconds { get; set; } = 0.6;
    public double DockHideSmoothness { get; set; } = 0.65;
    public bool StartWithWindows { get; set; } = false;

    // Theme & Design Styles
    public int SettingsVersion { get; set; } = 5;
    public string ThemeId { get; set; } = "apple-clear-glass";
    public DockDesignStyle DockDesign { get; set; } = DockDesignStyle.LiquidWave;
    public NotchDesignStyle NotchDesign { get; set; } = NotchDesignStyle.DynamicNotch;
    public PerformanceMode PerformanceMode { get; set; } = PerformanceMode.Smooth120Hz;

    // Desktop PC / Battery behavior
    public bool HideBatteryIndicators { get; set; } = true;
    public bool ShowDesktopStatsInDock { get; set; } = true;

    // Bottom Dock layout & animation
    public double BaseIconSize { get; set; } = 30.0;
    public double MagnificationScale { get; set; } = 1.60;
    public double WaveBulgeStrength { get; set; } = 16.0;
    public double MagnificationRadius { get; set; } = 74.0;
    public double DockBottomMargin { get; set; } = 10.0;
    public double DockPaddingHorizontal { get; set; } = 14.0;
    public double DockPaddingVertical { get; set; } = 7.0;
    public double DockCornerRadius { get; set; } = 22.0;
    public double DockGlassOpacity { get; set; } = 0.38;
    public bool UseWallpaperBlurGlass { get; set; } = true;

    // Bottom Dock elements
    public bool ShowStartButton { get; set; } = true;
    public bool ShowSystemTrayInDock { get; set; } = true;
    public bool ShowClockInDock { get; set; } = true;
    public bool ShowActiveIndicators { get; set; } = true;
    public bool ShowUnpinnedRunningApps { get; set; } = true;
    public bool ShowExtraControlBar { get; set; } = true;

    // Top Dynamic Notch
    public bool NotchAutoExpandOnTrackChange { get; set; } = true;
    public bool NotchHideWhenIdle { get; set; } = false;
    public double NotchCompactWidth { get; set; } = 216.0;
    public double NotchExpandedWidth { get; set; } = 416.0;

    // Pinned apps list
    public bool HasImportedWindowsPinned { get; set; } = false;
    public List<PinnedAppEntry> PinnedApps { get; set; } = new();
}
