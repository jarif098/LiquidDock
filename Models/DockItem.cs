using System;
using System.Collections.Generic;
using System.Windows.Media;

namespace LiquidDock.Models;

public class WindowInfo
{
    public IntPtr Handle { get; set; }
    public string Title { get; set; } = string.Empty;
    public string ProcessName { get; set; } = string.Empty;
    public string ExecutablePath { get; set; } = string.Empty;
    public bool IsFocused { get; set; }
    public bool IsMinimized { get; set; }
}

public class DockItem
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string TargetPath { get; set; } = string.Empty;
    public string ShortcutPath { get; set; } = string.Empty;
    public string Arguments { get; set; } = string.Empty;
    public string AppUserModelId { get; set; } = string.Empty;

    public bool IsStartButton { get; set; }
    public bool IsPinned { get; set; }
    public bool IsRunning => Windows.Count > 0;
    public bool IsFocused { get; set; }

    public List<WindowInfo> Windows { get; set; } = new();
    public ImageSource? Icon { get; set; }

    // Real-time spring/magnification animation state
    public double CurrentScale { get; set; } = 1.0;
    public double CurrentOffsetY { get; set; } = 0.0;
    public double CurrentBounceY { get; set; } = 0.0;
    public double BounceVelocity { get; set; } = 0.0;
    public double HoverAmount { get; set; } = 0.0;

    // Computed layout center X within the dock pill (relative to dock center or pill left)
    public double BaseCenterX { get; set; }
    public double AnimatedCenterX { get; set; }
    public double RenderedSize { get; set; }
}
