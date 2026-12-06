using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using LiquidDock.Models;
using LiquidDock.Services;

namespace LiquidDock.Views;

public partial class DockWindow : Window
{
    private sealed class IconVisualSlot
    {
        public required DockItem Item { get; init; }
        public required Canvas Container { get; init; }
        public required FrameworkElement IconVisual { get; init; }
        public required ScaleTransform Scale { get; init; }
        public required Border IndicatorBar { get; init; }
        public required Border ClickHitBox { get; init; }
    }

    private readonly SettingsService _settingsService;
    private readonly WindowTrackerService _windowTracker;
    private readonly WallpaperBlurService _wallpaperService;
    private readonly MediaService _mediaService;
    private readonly AudioVolumeService _audioService;
    private readonly SystemStatsService _statsService;
    private readonly TaskbarManager _taskbarManager;
    private readonly Action _openSettingsAction;
    private readonly Action _toggleNotchAction;
    private readonly Action _quitAction;

    private readonly WindowPreviewPopup _windowPreview;
    private readonly DispatcherTimer _syncTimer;
    private readonly DispatcherTimer _wakeTimer;
    private readonly DispatcherTimer _previewHoverTimer;

    private List<DockItem> _items = new();
    private readonly List<IconVisualSlot> _slots = new();

    private double _screenWidthDip = 1920;
    private double _screenHeightDip = 1080;
    private double _dpiScaleX = 1.0;
    private double _dpiScaleY = 1.0;

    private DateTime _lastRenderTime = DateTime.UtcNow;
    private DateTime _lastBalancedFrameTime = DateTime.MinValue;
    private double _hoverIntensity = 0.0;
    private double _smoothedCursorX = 0.0;
    private bool _cursorInitialized = false;
    private double _hideProgress = 0.0; // 0 = visible, 1 = smoothly tucked away
    private double _hideVelocity = 0.0;
    private bool _manualHidden = false;
    private bool _isFullscreenHidden = false;
    private DateTime _lastDockTouchUtc = DateTime.UtcNow;

    private double _lastPillLeft = 0.0;
    private double _lastPillRight = 0.0;
    private double _lastPillBottom = 0.0;
    private double _lastPillBaseTop = 0.0;
    private bool _contextMenuOpen = false;
    private bool _isRenderingHooked = false;
    private int _settledFrames = 0;
    private double _lastWakeCursorX = -1;
    private double _lastWakeCursorY = -1;

    private DockItem? _pendingPreviewItem;
    private double _pendingPreviewAnchorX;
    private string _lastHoveredItemId = string.Empty;

    private bool _previewOverride = false;
    private double _previewHoverIntensity = 0.0;
    private double _previewCursorX = 0.0;

    private ImageBrush? _wallpaperBrush;
    private ThemePalette _activeTheme = ThemeCatalog.All[0];
    private Brush _activeIndBrush = Brushes.White;
    private Brush _inactiveIndBrush = Brushes.LightGray;
    private Brush _startTileBrush = Brushes.White;
    private Brush _mediaActiveBrush = Brushes.SkyBlue;
    private Brush _mediaIdleBrush = Brushes.LightSlateGray;

    public DockWindow(
        SettingsService settingsService,
        WindowTrackerService windowTracker,
        WallpaperBlurService wallpaperService,
        MediaService mediaService,
        AudioVolumeService audioService,
        SystemStatsService statsService,
        TaskbarManager taskbarManager,
        Action openSettingsAction,
        Action toggleNotchAction,
        Action quitAction)
    {
        _settingsService = settingsService;
        _windowTracker = windowTracker;
        _wallpaperService = wallpaperService;
        _mediaService = mediaService;
        _audioService = audioService;
        _statsService = statsService;
        _taskbarManager = taskbarManager;
        _openSettingsAction = openSettingsAction;
        _toggleNotchAction = toggleNotchAction;
        _quitAction = quitAction;

        InitializeComponent();

        _windowPreview = new WindowPreviewPopup(_settingsService);
        _windowPreview.WindowClosedByUser += () => Dispatcher.BeginInvoke(() => SyncItems());

        _settingsService.SettingsChanged += OnSettingsChanged;
        _wallpaperService.WallpaperUpdated += OnWallpaperUpdated;
        _mediaService.StateUpdated += OnMediaStateUpdated;

        _syncTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(750) };
        _syncTimer.Tick += (_, _) => SyncState();

        _wakeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(45) };
        _wakeTimer.Tick += WakeTimer_Tick;

        _previewHoverTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
        _previewHoverTimer.Tick += PreviewHoverTimer_Tick;
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        Win32Interop.ApplyToolNoActivateStyle(hwnd);

        UpdateScreenMetrics();
        ApplyVisualBrushes();
        SyncItems();
        UpdateTrayStatus();

        _syncTimer.Start();
        _wakeTimer.Start();
        WakeAnimation();
    }

    private void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        UnhookRenderLoop();
        _wakeTimer.Stop();
        _syncTimer.Stop();
        _previewHoverTimer.Stop();
        _settingsService.SettingsChanged -= OnSettingsChanged;
        _wallpaperService.WallpaperUpdated -= OnWallpaperUpdated;
        _mediaService.StateUpdated -= OnMediaStateUpdated;
        _windowPreview.Close();
    }

    private void PreviewHoverTimer_Tick(object? sender, EventArgs e)
    {
        _previewHoverTimer.Stop();
        if (_contextMenuOpen || _pendingPreviewItem == null || _pendingPreviewItem.Windows.Count == 0)
            return;

        double topEdgeDip = Top + _lastPillBaseTop - 16.0;
        _windowPreview.ShowForItem(_pendingPreviewItem, Left + _pendingPreviewAnchorX, topEdgeDip, _screenWidthDip);
    }

    private void WakeTimer_Tick(object? sender, EventArgs e)
    {
        if (_isRenderingHooked) return;

        var s = _settingsService.Current;
        if (!s.EnableBottomDock) return;

        Win32Interop.GetCursorPos(out var pt);
        double cursorX = pt.X / _dpiScaleX;
        double cursorY = pt.Y / _dpiScaleY;
        double localX = cursorX - Left;

        bool moved = Math.Abs(cursorX - _lastWakeCursorX) > 0.5 || Math.Abs(cursorY - _lastWakeCursorY) > 0.5;
        _lastWakeCursorX = cursorX;
        _lastWakeCursorY = cursorY;

        bool nearBottomZone = cursorY >= _screenHeightDip - 135 &&
                              localX >= _lastPillLeft - 45 &&
                              localX <= _lastPillRight + 190;
        bool nearAutoHideReveal = (s.DockAutoHide || _manualHidden) && cursorY >= _screenHeightDip - 10;

        bool waitingForAutoHide = s.DockAutoHide && _hideProgress < 0.99 &&
                                  (DateTime.UtcNow - _lastDockTouchUtc).TotalSeconds >= s.DockHideDelaySeconds;

        if ((moved && nearBottomZone) || nearAutoHideReveal || waitingForAutoHide || _hoverIntensity > 0.005 || Math.Abs(_hideVelocity) > 0.01)
        {
            WakeAnimation();
        }
    }

    private void WakeAnimation()
    {
        _settledFrames = 0;
        if (!_isRenderingHooked)
        {
            _lastRenderTime = DateTime.UtcNow;
            CompositionTarget.Rendering += OnFrameRender;
            _isRenderingHooked = true;
        }
    }

    private void UnhookRenderLoop()
    {
        if (_isRenderingHooked)
        {
            CompositionTarget.Rendering -= OnFrameRender;
            _isRenderingHooked = false;
        }
    }

    private void UpdateScreenMetrics()
    {
        var source = PresentationSource.FromVisual(this);
        if (source?.CompositionTarget != null)
        {
            _dpiScaleX = source.CompositionTarget.TransformToDevice.M11;
            _dpiScaleY = source.CompositionTarget.TransformToDevice.M22;
        }

        var primary = System.Windows.Forms.Screen.PrimaryScreen;
        if (primary != null)
        {
            _screenWidthDip = primary.Bounds.Width / _dpiScaleX;
            _screenHeightDip = primary.Bounds.Height / _dpiScaleY;
        }
        else
        {
            _screenWidthDip = SystemParameters.PrimaryScreenWidth;
            _screenHeightDip = SystemParameters.PrimaryScreenHeight;
        }

        // Cap layered window width to save ~60% GPU/CPU backbuffer RAM on ultrawide monitors
        Width = Math.Min(_screenWidthDip, 1480.0);
        Height = 175.0;
        Left = (_screenWidthDip - Width) / 2.0;
        Top = _screenHeightDip - Height;

        RootCanvas.Width = Width;
        RootCanvas.Height = Height;
        Canvas.SetLeft(RevealGrabberPill, (Width - RevealGrabberPill.Width) / 2.0);
        Canvas.SetTop(RevealGrabberPill, Height - 9.0);

        UpdateWallpaperBrushViewport();
    }

    private void OnSettingsChanged()
    {
        Dispatcher.BeginInvoke(() =>
        {
            ApplyVisualBrushes();
            SyncItems();
            UpdateTrayVisibility();
            WakeAnimation();
        });
    }

    private void OnWallpaperUpdated()
    {
        Dispatcher.BeginInvoke(() =>
        {
            ApplyVisualBrushes();
            WakeAnimation();
        });
    }

    private void OnMediaStateUpdated(MediaSessionState state)
    {
        if (MediaNoteGlyph != null)
        {
            MediaNoteGlyph.Fill = state.HasSession && state.IsPlaying ? _mediaActiveBrush : _mediaIdleBrush;
        }
    }

    private void ApplyVisualBrushes()
    {
        var s = _settingsService.Current;
        _activeTheme = ThemeCatalog.GetById(s.ThemeId);

        _activeIndBrush = ThemePalette.FreezeBrush(_activeTheme.ActiveIndicator);
        _inactiveIndBrush = ThemePalette.FreezeBrush(_activeTheme.InactiveIndicator);
        _startTileBrush = ThemePalette.FreezeBrush(_activeTheme.Foreground);
        _mediaActiveBrush = ThemePalette.FreezeBrush(_activeTheme.Accent);
        _mediaIdleBrush = ThemePalette.FreezeBrush(_activeTheme.MutedForeground);

        PillShadowPath.Visibility = s.PerformanceMode == PerformanceMode.LowPowerLite
            ? Visibility.Collapsed
            : Visibility.Visible;

        if (s.UseWallpaperBlurGlass &&
            s.PerformanceMode != PerformanceMode.LowPowerLite &&
            _wallpaperService.BlurredWallpaper != null)
        {
            _wallpaperBrush = new ImageBrush(_wallpaperService.BlurredWallpaper)
            {
                Stretch = Stretch.Fill,
                ViewportUnits = BrushMappingMode.Absolute
            };
            UpdateWallpaperBrushViewport();
            PillBlurPath.Fill = _wallpaperBrush;
            PillBlurPath.Visibility = Visibility.Visible;
        }
        else
        {
            PillBlurPath.Visibility = Visibility.Collapsed;
        }

        // Clean modern Apple translucent glass fill (no harsh 2007 white half-stripe)
        byte topAlpha = (byte)Math.Clamp((int)(s.DockGlassOpacity * 240), 30, 238);
        byte bottomAlpha = (byte)Math.Clamp((int)(s.DockGlassOpacity * 255 + 14), 40, 246);

        var fillBrush = new LinearGradientBrush(
            Color.FromArgb(topAlpha, _activeTheme.GlassTop.R, _activeTheme.GlassTop.G, _activeTheme.GlassTop.B),
            Color.FromArgb(bottomAlpha, _activeTheme.GlassBottom.R, _activeTheme.GlassBottom.G, _activeTheme.GlassBottom.B),
            new Point(0, 0),
            new Point(0, 1));
        fillBrush.Freeze();
        PillGlassPath.Fill = fillBrush;

        bool isNeon = s.DockDesign == DockDesignStyle.EdgeNeonBar;
        PillGlassPath.StrokeThickness = isNeon ? 1.4 : 1.05;

        // Delicate Fresnel specular glass rim highlight
        var strokeBrush = new LinearGradientBrush(
            new GradientStopCollection
            {
                new(isNeon ? _activeTheme.Accent : _activeTheme.BorderTop, 0.0),
                new(_activeTheme.BorderMid, 0.45),
                new(isNeon ? _activeTheme.AccentSoft : _activeTheme.BorderBottom, 1.0)
            },
            new Point(0, 0),
            new Point(0, 1));
        strokeBrush.Freeze();
        PillGlassPath.Stroke = strokeBrush;

        var fgBrush = ThemePalette.FreezeBrush(_activeTheme.Foreground);
        var mutedBrush = ThemePalette.FreezeBrush(_activeTheme.MutedForeground);

        ClockTimeText.Foreground = fgBrush;
        ClockDateText.Foreground = mutedBrush;
        ChevronGlyph.Stroke = fgBrush;
        NetworkGlyph.Fill = fgBrush;
        VolumeGlyph.Fill = fgBrush;
        BatteryOutline.BorderBrush = fgBrush;
        BatteryCap.Background = fgBrush;
        DesktopStatsText.Foreground = fgBrush;
        TrayDivider.Background = ThemePalette.FreezeBrush(_activeTheme.BorderMid);

        HoverTooltip.Background = ThemePalette.FreezeBrush(_activeTheme.FlyoutBackground);
        HoverTooltip.BorderBrush = ThemePalette.FreezeBrush(_activeTheme.BorderMid);
        HoverTooltipText.Foreground = fgBrush;

        ExtraControlBar.Background = fillBrush;
        ExtraControlBar.BorderBrush = strokeBrush;
        ExtraHideGlyph.Fill = fgBrush;
        ExtraDesktopGlyph.Fill = fgBrush;
        ExtraSnipGlyph.Fill = fgBrush;
        ExtraStudioGlyph.Fill = fgBrush;
        RevealGrabberPill.Background = ThemePalette.FreezeBrush(_activeTheme.BorderTop);

        OnMediaStateUpdated(_mediaService.State);
        foreach (var slot in _slots)
        {
            if (slot.Item.IsStartButton && slot.IconVisual is Viewbox vb && vb.Child is Grid g)
            {
                foreach (var child in g.Children)
                {
                    if (child is Border b) b.Background = _startTileBrush;
                }
            }
        }

        UpdateTrayVisibility();
    }

    private void UpdateWallpaperBrushViewport()
    {
        if (_wallpaperBrush == null) return;
        _wallpaperBrush.Viewport = new Rect(-Left, -Top, _screenWidthDip, _screenHeightDip);
    }

    private void UpdateTrayVisibility()
    {
        var s = _settingsService.Current;
        TrayPanel.Visibility = s.ShowSystemTrayInDock ? Visibility.Visible : Visibility.Collapsed;
        ClockButton.Visibility = s.ShowClockInDock ? Visibility.Visible : Visibility.Collapsed;
        TrayDivider.Visibility = s.DockDesign == DockDesignStyle.FloatingSplit ? Visibility.Collapsed : Visibility.Visible;
        ExtraControlBar.Visibility = s.ShowExtraControlBar ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SyncState()
    {
        if (!IsVisible) return;

        var s = _settingsService.Current;
        bool nextFullscreen = s.AutoHideInFullscreen && _windowTracker.IsFullscreenAppActive();
        if (nextFullscreen != _isFullscreenHidden)
        {
            _isFullscreenHidden = nextFullscreen;
            if (_isFullscreenHidden) _windowPreview.HideAndCleanup();
            WakeAnimation();
        }

        SyncItems();
        UpdateTrayStatus();
    }

    public void SyncItems()
    {
        var newItems = _windowTracker.BuildDockItems();

        var prevMap = _items.ToDictionary(i => i.Id, i => i);
        foreach (var item in newItems)
        {
            if (prevMap.TryGetValue(item.Id, out var old))
            {
                item.CurrentScale = old.CurrentScale;
                item.CurrentOffsetY = old.CurrentOffsetY;
                item.CurrentBounceY = old.CurrentBounceY;
                item.BounceVelocity = old.BounceVelocity;
                item.HoverAmount = old.HoverAmount;
            }
        }

        bool structureChanged = newItems.Count != _items.Count;
        if (!structureChanged)
        {
            for (int i = 0; i < newItems.Count; i++)
            {
                if (newItems[i].Id != _items[i].Id || newItems[i].IsStartButton != _items[i].IsStartButton)
                {
                    structureChanged = true;
                    break;
                }
            }
        }

        _items = newItems;

        if (structureChanged)
        {
            RebuildIconVisuals();
            WakeAnimation();
        }
        else
        {
            bool indicatorChanged = false;
            for (int i = 0; i < _slots.Count; i++)
            {
                bool wasRunning = _slots[i].Item.IsRunning;
                bool wasFocused = _slots[i].Item.IsFocused;
                _slots[i].Item.Windows = _items[i].Windows;
                _slots[i].Item.IsFocused = _items[i].IsFocused;
                _slots[i].Item.Name = _items[i].Name;
                if (_slots[i].Item.Icon == null && _items[i].Icon != null)
                {
                    _slots[i].Item.Icon = _items[i].Icon;
                }
                if (wasRunning != _slots[i].Item.IsRunning || wasFocused != _slots[i].Item.IsFocused)
                {
                    indicatorChanged = true;
                }
            }
            if (indicatorChanged) WakeAnimation();
        }
    }

    private void RebuildIconVisuals()
    {
        IconsLayer.Children.Clear();
        _slots.Clear();

        foreach (var item in _items)
        {
            var container = new Canvas
            {
                Background = null,
                ClipToBounds = false
            };

            var scale = new ScaleTransform(1.0, 1.0);
            FrameworkElement iconVisual = item.IsStartButton
                ? CreateStartGlyph(_startTileBrush)
                : CreateAppIconVisual(item);

            iconVisual.RenderTransformOrigin = new Point(0.5, 1.0);
            iconVisual.RenderTransform = scale;
            iconVisual.IsHitTestVisible = false;

            var indicatorBar = new Border
            {
                Height = 3,
                Width = 0,
                CornerRadius = new CornerRadius(1.5),
                Background = _activeIndBrush,
                IsHitTestVisible = false,
                Opacity = 0.0
            };

            var hitBox = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)),
                CornerRadius = new CornerRadius(10),
                Cursor = Cursors.Hand,
                Tag = item
            };
            Panel.SetZIndex(hitBox, 10);

            hitBox.MouseLeftButtonUp += Icon_MouseLeftButtonUp;
            hitBox.MouseRightButtonUp += Icon_MouseRightButtonUp;

            container.Children.Add(iconVisual);
            container.Children.Add(indicatorBar);
            container.Children.Add(hitBox);

            IconsLayer.Children.Add(container);
            _slots.Add(new IconVisualSlot
            {
                Item = item,
                Container = container,
                IconVisual = iconVisual,
                Scale = scale,
                IndicatorBar = indicatorBar,
                ClickHitBox = hitBox
            });
        }
    }

    private static FrameworkElement CreateStartGlyph(Brush tileColor)
    {
        var grid = new Grid { Width = 32, Height = 32 };
        for (int r = 0; r < 2; r++)
        {
            for (int c = 0; c < 2; c++)
            {
                var rect = new Border
                {
                    Width = 11.5,
                    Height = 11.5,
                    Background = tileColor,
                    CornerRadius = new CornerRadius(2.2),
                    HorizontalAlignment = c == 0 ? HorizontalAlignment.Left : HorizontalAlignment.Right,
                    VerticalAlignment = r == 0 ? VerticalAlignment.Top : VerticalAlignment.Bottom,
                    Margin = new Thickness(3.2)
                };
                grid.Children.Add(rect);
            }
        }
        return new Viewbox { Stretch = Stretch.Uniform, Child = grid };
    }

    private static FrameworkElement CreateAppIconVisual(DockItem item)
    {
        if (item.Icon != null)
        {
            var img = new Image
            {
                Source = item.Icon,
                Stretch = Stretch.Uniform
            };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            return img;
        }

        string letter = string.IsNullOrWhiteSpace(item.Name) ? "?" : item.Name.Substring(0, 1).ToUpperInvariant();
        return new Border
        {
            CornerRadius = new CornerRadius(9),
            Background = new LinearGradientBrush(
                Color.FromRgb(64, 128, 224),
                Color.FromRgb(38, 82, 165),
                45),
            Child = new TextBlock
            {
                Text = letter,
                Foreground = Brushes.White,
                FontWeight = FontWeights.SemiBold,
                FontSize = 15,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
    }

    private void OnFrameRender(object? sender, EventArgs e)
    {
        var s = _settingsService.Current;
        if (!s.EnableBottomDock)
        {
            if (Visibility == Visibility.Visible) Visibility = Visibility.Collapsed;
            UnhookRenderLoop();
            return;
        }
        if (Visibility != Visibility.Visible) Visibility = Visibility.Visible;

        DateTime now = DateTime.UtcNow;
        if (!_previewOverride && s.PerformanceMode != PerformanceMode.Smooth120Hz)
        {
            double minIntervalMs = s.PerformanceMode == PerformanceMode.Balanced60Hz ? 15.5 : 28.0;
            if ((now - _lastBalancedFrameTime).TotalMilliseconds < minIntervalMs)
                return;
            _lastBalancedFrameTime = now;
        }

        double dt = (now - _lastRenderTime).TotalSeconds;
        _lastRenderTime = now;
        if (dt <= 0 || dt > 0.05) dt = 0.016;

        double localCursorX;
        double localCursorY;
        bool shouldHide;
        bool isHoveringDock;

        if (_previewOverride)
        {
            shouldHide = false;
            isHoveringDock = _previewHoverIntensity > 0.05;
            _hoverIntensity = _previewHoverIntensity;
            _smoothedCursorX = _previewCursorX;
            localCursorX = _previewCursorX;
            localCursorY = Height - s.DockBottomMargin - 16;
            _cursorInitialized = true;
        }
        else
        {
            Win32Interop.GetCursorPos(out var pt);
            double cursorScreenX = pt.X / _dpiScaleX;
            double cursorScreenY = pt.Y / _dpiScaleY;
            localCursorX = cursorScreenX - Left;
            localCursorY = cursorScreenY - Top;

            bool cursorInRevealStrip = cursorScreenY >= _screenHeightDip - 6;
            bool cursorOverExpandedDock = _hideProgress < 0.7 &&
                                          cursorScreenY >= _lastPillBaseTop - 36 &&
                                          cursorScreenX >= _lastPillLeft - 24 &&
                                          cursorScreenX <= _lastPillRight + 175;

            if (cursorInRevealStrip || cursorOverExpandedDock)
            {
                _lastDockTouchUtc = now;
            }

            if (_manualHidden && cursorInRevealStrip)
            {
                _manualHidden = false;
            }

            bool delayElapsed = (now - _lastDockTouchUtc).TotalSeconds >= Math.Max(0.0, s.DockHideDelaySeconds);
            bool autoHideReady = s.DockAutoHide && delayElapsed;

            shouldHide = _isFullscreenHidden ||
                         ((autoHideReady || _manualHidden) && !_contextMenuOpen && !_windowPreview.IsVisible && !cursorInRevealStrip && !cursorOverExpandedDock);
            isHoveringDock = false;
        }

        // Smooth macOS-style spring hide animation driven by user Smoothness (0.20 = snappy .. 1.00 = ultra silky)
        double targetHide = (_previewOverride || !shouldHide) ? 0.0 : 1.0;
        double smoothness = Math.Clamp(s.DockHideSmoothness, 0.20, 1.0);
        double hideStiffness = 340.0 - smoothness * 265.0; // 287 (snappy) -> 75 (ultra smooth glide)
        double hideDamping = 2.0 * Math.Sqrt(hideStiffness) * 0.96; // Critically damped silk
        double hideAccel = hideStiffness * (targetHide - _hideProgress) - hideDamping * _hideVelocity;
        _hideVelocity += hideAccel * dt;
        _hideProgress = Math.Clamp(_hideProgress + _hideVelocity * dt, -0.04, 1.04);

        double clampedHide = Math.Clamp(_hideProgress, 0.0, 1.0);
        double hiddenTravel = 88.0;
        DockSlideTransform.Y = _previewOverride ? 0.0 : (clampedHide * hiddenTravel);
        double hideScaleVal = _previewOverride ? 1.0 : (1.0 - clampedHide * 0.06);
        DockHideScale.ScaleX = hideScaleVal;
        DockHideScale.ScaleY = hideScaleVal;
        RootCanvas.Opacity = _previewOverride ? 1.0 : Math.Clamp(1.0 - clampedHide * 1.15, 0.0, 1.0);

        // Fade in tiny grabber pill at bottom edge when dock is hidden (unless fullscreen)
        double grabberOp = (!_previewOverride && !_isFullscreenHidden && clampedHide > 0.55)
            ? Math.Clamp((clampedHide - 0.55) / 0.45, 0.0, 1.0)
            : 0.0;
        RevealGrabberPill.Opacity = grabberOp;
        RevealGrabberPill.IsHitTestVisible = grabberOp > 0.2;

        bool isMinimal = s.DockDesign == DockDesignStyle.MinimalCapsule;
        double padH = isMinimal ? Math.Max(8, s.DockPaddingHorizontal - 4) : s.DockPaddingHorizontal;
        double padV = isMinimal ? Math.Max(4, s.DockPaddingVertical - 2) : s.DockPaddingVertical;

        double baseIconSize = s.BaseIconSize;
        double pillBaseHeight = baseIconSize + padV * 2.0 + 4.0;
        double pillBottom = Height - s.DockBottomMargin;
        double pillBaseTop = pillBottom - pillBaseHeight;

        if (!_previewOverride)
        {
            isHoveringDock = !shouldHide &&
                             !_contextMenuOpen &&
                             localCursorY >= pillBaseTop - 22 &&
                             localCursorY <= pillBottom + 10 &&
                             localCursorX >= _lastPillLeft - 26 &&
                             localCursorX <= _lastPillRight + 26;

            double targetHover = isHoveringDock ? 1.0 : 0.0;
            double hoverLerp = 1.0 - Math.Exp(-dt * (isHoveringDock ? 16.0 : 11.0));
            _hoverIntensity += (targetHover - _hoverIntensity) * hoverLerp;

            if (!_cursorInitialized)
            {
                _smoothedCursorX = _screenWidthDip / 2.0;
                _cursorInitialized = true;
            }

            if (isHoveringDock)
            {
                double xLerp = 1.0 - Math.Exp(-dt * 22.0);
                _smoothedCursorX += (localCursorX - _smoothedCursorX) * xLerp;
            }
        }

        double trayWidth = 0;
        if (s.ShowSystemTrayInDock)
        {
            TrayPanel.Measure(new Size(double.PositiveInfinity, pillBaseHeight));
            trayWidth = TrayPanel.DesiredSize.Width;
        }

        bool isSplit = s.DockDesign == DockDesignStyle.FloatingSplit && s.ShowSystemTrayInDock;
        double splitGap = isSplit ? 12.0 : 0.0;
        double splitExtraPad = isSplit ? padH * 1.4 : 0.0;

        double gap = Math.Max(6.5, baseIconSize * (isMinimal ? 0.20 : 0.25));
        double maxScale = s.PerformanceMode == PerformanceMode.LowPowerLite
            ? Math.Min(1.25, s.MagnificationScale)
            : Math.Max(1.0, s.MagnificationScale);
        double sigma = Math.Max(32.0, s.MagnificationRadius);
        double twoSigmaSq = 2.0 * sigma * sigma;

        double baseAppsWidth = _slots.Count > 0
            ? _slots.Count * baseIconSize + (_slots.Count - 1) * gap
            : 0;
        double basePillWidth = padH * 2.0 + baseAppsWidth + trayWidth + splitGap + splitExtraPad;
        double basePillLeft = (Width - basePillWidth) / 2.0;
        double baseIconsStart = basePillLeft + padH;

        double totalMagAppsWidth = 0;
        bool anyAnimating = Math.Abs(targetHide - _hideProgress) > 0.002 || Math.Abs(_hideVelocity) > 0.01 || Math.Abs((isHoveringDock ? 1.0 : 0.0) - _hoverIntensity) > 0.005;

        for (int i = 0; i < _slots.Count; i++)
        {
            var slot = _slots[i];
            double baseCenterX = baseIconsStart + i * (baseIconSize + gap) + baseIconSize / 2.0;
            slot.Item.BaseCenterX = baseCenterX;

            double dist = _smoothedCursorX - baseCenterX;
            double weight = Math.Exp(-(dist * dist) / twoSigmaSq) * _hoverIntensity;
            double targetScale = 1.0 + (maxScale - 1.0) * weight;

            double scaleLerp = _previewOverride ? 1.0 : (1.0 - Math.Exp(-dt * 18.0));
            double prevScale = slot.Item.CurrentScale;
            slot.Item.CurrentScale += (targetScale - slot.Item.CurrentScale) * scaleLerp;
            slot.Item.HoverAmount += (weight - slot.Item.HoverAmount) * scaleLerp;

            if (Math.Abs(slot.Item.CurrentScale - prevScale) > 0.001) anyAnimating = true;

            double targetOffsetY = -weight * 4.5;
            slot.Item.CurrentOffsetY += (targetOffsetY - slot.Item.CurrentOffsetY) * scaleLerp;

            if (Math.Abs(slot.Item.CurrentBounceY) > 0.05 || Math.Abs(slot.Item.BounceVelocity) > 0.5)
            {
                anyAnimating = true;
                slot.Item.BounceVelocity += 1450.0 * dt;
                slot.Item.CurrentBounceY += slot.Item.BounceVelocity * dt;
                if (slot.Item.CurrentBounceY >= 0.0)
                {
                    slot.Item.CurrentBounceY = 0.0;
                    slot.Item.BounceVelocity = Math.Abs(slot.Item.BounceVelocity) > 95.0
                        ? -slot.Item.BounceVelocity * 0.36
                        : 0.0;
                }
            }

            double visualSpan = baseIconSize * (1.0 + (slot.Item.CurrentScale - 1.0) * 0.85);
            slot.Item.RenderedSize = visualSpan;
            totalMagAppsWidth += visualSpan;
            if (i < _slots.Count - 1) totalMagAppsWidth += gap;
        }

        double pillWidth = padH * 2.0 + totalMagAppsWidth + trayWidth + splitGap + splitExtraPad;
        double pillLeft = (Width - pillWidth) / 2.0;
        double pillRight = pillLeft + pillWidth;

        _lastPillLeft = pillLeft;
        _lastPillRight = pillRight;
        _lastPillBottom = pillBottom;
        _lastPillBaseTop = pillBaseTop;

        double curX = pillLeft + padH;
        double iconBaseBottom = pillBottom - padV - 2.0;

        IconVisualSlot? closestHoverSlot = null;
        double minHoverDist = double.MaxValue;

        for (int i = 0; i < _slots.Count; i++)
        {
            var slot = _slots[i];
            double span = slot.Item.RenderedSize;
            double centerX = curX + span / 2.0;
            slot.Item.AnimatedCenterX = centerX;

            slot.IconVisual.Width = baseIconSize;
            slot.IconVisual.Height = baseIconSize;

            double scaleVal = slot.Item.CurrentScale;
            slot.Scale.ScaleX = scaleVal;
            slot.Scale.ScaleY = scaleVal;

            double iconTop = iconBaseBottom - baseIconSize + slot.Item.CurrentOffsetY + slot.Item.CurrentBounceY;
            Canvas.SetLeft(slot.IconVisual, centerX - baseIconSize / 2.0);
            Canvas.SetTop(slot.IconVisual, iconTop);

            double hitW = baseIconSize * scaleVal + 4;
            double hitH = baseIconSize * scaleVal + 8;
            slot.ClickHitBox.Width = hitW;
            slot.ClickHitBox.Height = hitH;
            Canvas.SetLeft(slot.ClickHitBox, centerX - hitW / 2.0);
            Canvas.SetTop(slot.ClickHitBox, iconBaseBottom - baseIconSize * scaleVal + slot.Item.CurrentOffsetY - 2);

            if (s.ShowActiveIndicators && slot.Item.IsRunning)
            {
                slot.IndicatorBar.Width = slot.Item.IsFocused ? 14.0 : 5.0;
                slot.IndicatorBar.Opacity = slot.Item.IsFocused ? 1.0 : 0.75;
                slot.IndicatorBar.Background = slot.Item.IsFocused ? _activeIndBrush : _inactiveIndBrush;
                Canvas.SetLeft(slot.IndicatorBar, centerX - slot.IndicatorBar.Width / 2.0);
                Canvas.SetTop(slot.IndicatorBar, pillBottom - 5.0);
            }
            else
            {
                slot.IndicatorBar.Opacity = 0.0;
            }

            if (isHoveringDock)
            {
                double d = Math.Abs(localCursorX - centerX);
                if (d < span * 0.6 && d < minHoverDist)
                {
                    minHoverDist = d;
                    closestHoverSlot = slot;
                }
            }

            curX += span + gap;
        }

        if (s.ShowSystemTrayInDock)
        {
            double trayX = isSplit
                ? (pillRight - padH * 0.7 - trayWidth)
                : (pillRight - padH - trayWidth + 4.0);
            double trayY = pillBaseTop + (pillBaseHeight - TrayPanel.DesiredSize.Height) / 2.0;
            Canvas.SetLeft(TrayPanel, trayX);
            Canvas.SetTop(TrayPanel, trayY);
        }

        // Position Extra Companion Control Bar cleanly to the right of the Dock pill
        if (s.ShowExtraControlBar)
        {
            ExtraControlBar.Height = pillBaseHeight;
            ExtraControlBar.CornerRadius = new CornerRadius(Math.Min(s.DockCornerRadius, pillBaseHeight / 2.0));
            ExtraControlBar.Measure(new Size(double.PositiveInfinity, pillBaseHeight));
            Canvas.SetLeft(ExtraControlBar, pillRight + 10.0);
            Canvas.SetTop(ExtraControlBar, pillBaseTop);
        }

        // Hover live window preview popup (for running apps) vs compact tooltip (for unlaunched / Start)
        if (!_previewOverride)
        {
            UpdateHoverPreviewState(closestHoverSlot);
        }

        if (closestHoverSlot != null && _hoverIntensity > 0.35 && !_contextMenuOpen && !_windowPreview.IsVisible)
        {
            string tipText;
            if (closestHoverSlot.Item.Windows.Count == 1)
            {
                string winTitle = closestHoverSlot.Item.Windows[0].Title;
                tipText = winTitle.Contains(closestHoverSlot.Item.Name, StringComparison.OrdinalIgnoreCase)
                    ? Truncate(winTitle, 42)
                    : $"{closestHoverSlot.Item.Name} — {Truncate(winTitle, 34)}";
            }
            else if (closestHoverSlot.Item.Windows.Count > 1)
            {
                tipText = $"{closestHoverSlot.Item.Name} ({closestHoverSlot.Item.Windows.Count} windows)";
            }
            else
            {
                tipText = closestHoverSlot.Item.Name;
            }

            HoverTooltipText.Text = tipText;
            HoverTooltip.Visibility = Visibility.Visible;
            HoverTooltip.InvalidateMeasure();
            HoverTooltip.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));

            double tipX = closestHoverSlot.Item.AnimatedCenterX - HoverTooltip.DesiredSize.Width / 2.0;
            tipX = Math.Clamp(tipX, 8, Width - HoverTooltip.DesiredSize.Width - 8);
            double iconTopEdge = iconBaseBottom - baseIconSize * closestHoverSlot.Item.CurrentScale + closestHoverSlot.Item.CurrentOffsetY;
            double tipY = Math.Max(4, iconTopEdge - HoverTooltip.DesiredSize.Height - 10);

            Canvas.SetLeft(HoverTooltip, tipX);
            Canvas.SetTop(HoverTooltip, tipY);
        }
        else
        {
            HoverTooltip.Visibility = Visibility.Collapsed;
        }

        double cornerR = s.DockDesign switch
        {
            DockDesignStyle.EdgeNeonBar => Math.Min(13.0, pillBaseHeight / 2.0),
            DockDesignStyle.MinimalCapsule => Math.Min(17.0, pillBaseHeight / 2.0),
            _ => Math.Min(s.DockCornerRadius, pillBaseHeight / 2.0)
        };

        bool useWave = s.DockDesign == DockDesignStyle.LiquidWave && s.WaveBulgeStrength > 0.5;
        double zoomExtraHeight = (maxScale - 1.0) * baseIconSize;
        double bulgeAmp = useWave
            ? Math.Max(s.WaveBulgeStrength, zoomExtraHeight + 5.5) * Math.Clamp(s.WaveBulgeStrength / 16.0, 0.45, 1.35)
            : 0.0;

        double iconsEndX = pillRight - trayWidth - padH;
        double trayAttenuation = _smoothedCursorX > iconsEndX ? 0.35 : 1.0;

        Geometry pillGeo;
        double effectiveBulge = bulgeAmp * _hoverIntensity * trayAttenuation;
        double effectiveSigma = sigma * 1.18;

        if (isSplit)
        {
            double appsRight = pillLeft + padH + totalMagAppsWidth + padH;
            double trayLeft = appsRight + splitGap;

            var group = new GeometryGroup();
            group.Children.Add(BuildLiquidPillGeometry(pillLeft, appsRight, pillBaseTop, pillBottom, cornerR, _smoothedCursorX, effectiveBulge, effectiveSigma));
            group.Children.Add(BuildLiquidPillGeometry(trayLeft, pillRight, pillBaseTop, pillBottom, cornerR, _smoothedCursorX, 0, sigma));
            group.Freeze();
            pillGeo = group;
        }
        else
        {
            pillGeo = BuildLiquidPillGeometry(
                pillLeft,
                pillRight,
                pillBaseTop,
                pillBottom,
                cornerR,
                _smoothedCursorX,
                effectiveBulge,
                effectiveSigma);
        }

        PillShadowPath.Data = pillGeo;
        PillBlurPath.Data = pillGeo;
        PillGlassPath.Data = pillGeo;

        if (!_previewOverride)
        {
            bool atRest = !isHoveringDock && _hoverIntensity < 0.002 && !anyAnimating;
            if (atRest)
            {
                _settledFrames++;
                if (_settledFrames >= 8)
                {
                    UnhookRenderLoop();
                }
            }
            else
            {
                _settledFrames = 0;
            }
        }
    }

    private void UpdateHoverPreviewState(IconVisualSlot? hoveredSlot)
    {
        if (hoveredSlot != null && !hoveredSlot.Item.IsStartButton && hoveredSlot.Item.Windows.Count > 0 && !_contextMenuOpen)
        {
            _windowPreview.CancelScheduledHide();
            if (_lastHoveredItemId != hoveredSlot.Item.Id)
            {
                _lastHoveredItemId = hoveredSlot.Item.Id;
                _pendingPreviewItem = hoveredSlot.Item;
                _pendingPreviewAnchorX = hoveredSlot.Item.AnimatedCenterX;

                // Switch immediately if preview popup is already open on another icon, else brief dwell
                if (_windowPreview.IsVisible)
                {
                    _previewHoverTimer.Stop();
                    double topEdgeDip = Top + _lastPillBaseTop - 16.0;
                    _windowPreview.ShowForItem(hoveredSlot.Item, Left + hoveredSlot.Item.AnimatedCenterX, topEdgeDip, _screenWidthDip);
                }
                else
                {
                    _previewHoverTimer.Stop();
                    _previewHoverTimer.Start();
                }
            }
        }
        else
        {
            _previewHoverTimer.Stop();
            _pendingPreviewItem = null;
            _lastHoveredItemId = string.Empty;
            if (_windowPreview.IsVisible && !_windowPreview.IsPointerInside)
            {
                _windowPreview.ScheduleHide();
            }
        }
    }

    private static StreamGeometry BuildLiquidPillGeometry(
        double left,
        double right,
        double baseTop,
        double bottom,
        double cornerRadius,
        double cursorX,
        double bulgeAmp,
        double waveSigma)
    {
        double width = right - left;
        double r = Math.Min(cornerRadius, width / 2.0);
        double twoSigmaSq = 2.0 * waveSigma * waveSigma;

        double TopYAt(double x)
        {
            if (bulgeAmp <= 0.05) return baseTop;
            double dx = x - cursorX;
            double gauss = Math.Exp(-(dx * dx) / twoSigmaSq);
            return baseTop - bulgeAmp * gauss;
        }

        double xStartTop = left + r;
        double xEndTop = right - r;
        double yTopLeft = TopYAt(xStartTop);
        double yTopRight = TopYAt(xEndTop);

        var geo = new StreamGeometry();
        using (StreamGeometryContext ctx = geo.Open())
        {
            ctx.BeginFigure(new Point(left + r, bottom), isFilled: true, isClosed: true);
            ctx.ArcTo(new Point(left, bottom - r), new Size(r, r), 0, false, SweepDirection.Clockwise, true, true);

            ctx.LineTo(new Point(left, yTopLeft + r), true, true);
            ctx.ArcTo(new Point(xStartTop, yTopLeft), new Size(r, r), 0, false, SweepDirection.Clockwise, true, true);

            if (bulgeAmp > 0.05 && xEndTop > xStartTop + 4)
            {
                const int segments = 68;
                var pts = new List<Point>(segments);
                for (int i = 1; i <= segments; i++)
                {
                    double t = (double)i / segments;
                    double x = xStartTop + (xEndTop - xStartTop) * t;
                    pts.Add(new Point(x, TopYAt(x)));
                }
                ctx.PolyLineTo(pts, isStroked: true, isSmoothJoin: true);
            }
            else
            {
                ctx.LineTo(new Point(xEndTop, yTopRight), true, true);
            }

            ctx.ArcTo(new Point(right, yTopRight + r), new Size(r, r), 0, false, SweepDirection.Clockwise, true, true);
            ctx.LineTo(new Point(right, bottom - r), true, true);
            ctx.ArcTo(new Point(right - r, bottom), new Size(r, r), 0, false, SweepDirection.Clockwise, true, true);
            ctx.LineTo(new Point(left + r, bottom), true, true);
        }

        geo.Freeze();
        return geo;
    }

    private void Icon_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is DockItem item)
        {
            item.BounceVelocity = -290.0;
            item.CurrentBounceY = -1.0;
            WakeAnimation();

            // When 2+ windows are open for this app, open/toggle the live window selector directly
            if (!item.IsStartButton && item.Windows.Count >= 2)
            {
                if (_windowPreview.IsVisible && _windowPreview.CurrentItemId == item.Id)
                {
                    _windowPreview.HideAndCleanup();
                }
                else
                {
                    double topEdgeDip = Top + _lastPillBaseTop - 16.0;
                    _windowPreview.ShowForItem(item, Left + item.AnimatedCenterX, topEdgeDip, _screenWidthDip);
                }
                e.Handled = true;
                return;
            }

            _windowPreview.HideAndCleanup();
            _windowTracker.HandleItemClick(item);
            e.Handled = true;
        }
    }

    private void Icon_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.Tag is not DockItem item) return;
        _windowPreview.HideAndCleanup();

        var menu = CreateStyledContextMenu();

        if (item.IsStartButton)
        {
            AddMenuItem(menu, "Open Windows Start", () => TaskbarManager.OpenStartMenu());
            AddMenuItem(menu, _taskbarManager.IsTaskbarHidden ? "Show Windows Taskbar" : "Hide Windows Taskbar", ToggleTaskbarFromMenu);
            AddMenuItem(menu, "Windows Quick Settings (Win + A)", OpenAnchoredQuickSettings);
            AddMenuItem(menu, "Task Manager", () => TaskbarManager.OpenTaskManager());
            menu.Items.Add(new Separator());
            AddMenuItem(menu, "LiquidDock Settings...", _openSettingsAction);
            AddMenuItem(menu, "Quit & Restore Windows Taskbar", _quitAction);
        }
        else
        {
            menu.Items.Add(new MenuItem { Header = item.Name, IsEnabled = false, FontWeight = FontWeights.SemiBold });
            menu.Items.Add(new Separator());

            AddMenuItem(menu, item.IsRunning ? "Open New Window" : "Launch App", () => _windowTracker.LaunchItem(item));

            if (item.Windows.Count > 0)
            {
                menu.Items.Add(new Separator());
                foreach (var win in item.Windows.Take(6))
                {
                    var captured = win;
                    AddMenuItem(menu, $"Switch to: {Truncate(captured.Title, 34)}", () => Win32Interop.ForceForegroundWindow(captured.Handle));
                }

                menu.Items.Add(new Separator());
                AddMenuItem(menu, item.Windows.Count > 1 ? "Close All Windows" : "Close Window", () =>
                {
                    foreach (var w in item.Windows)
                    {
                        WindowTrackerService.CloseWindow(w.Handle);
                    }
                });
            }

            menu.Items.Add(new Separator());
            if (item.IsPinned)
            {
                AddMenuItem(menu, "Unpin from Dock", () =>
                {
                    _settingsService.Current.PinnedApps.RemoveAll(p => p.Id == item.Id);
                    _settingsService.Save();
                });
            }
            else if (!string.IsNullOrWhiteSpace(item.TargetPath))
            {
                AddMenuItem(menu, "Pin to Dock", () =>
                {
                    _settingsService.Current.PinnedApps.Add(new PinnedAppEntry
                    {
                        Id = $"pin:{Guid.NewGuid():N}",
                        Name = item.Name,
                        TargetPath = item.TargetPath,
                        ShortcutPath = item.ShortcutPath,
                        Arguments = item.Arguments,
                        AppUserModelId = item.AppUserModelId
                    });
                    _settingsService.Save();
                });
            }

            string openLocTarget = !string.IsNullOrWhiteSpace(item.TargetPath) ? item.TargetPath : item.ShortcutPath;
            if (!string.IsNullOrWhiteSpace(openLocTarget) && File.Exists(openLocTarget))
            {
                AddMenuItem(menu, "Open File Location", () =>
                {
                    try { Process.Start("explorer.exe", $"/select,\"{openLocTarget}\""); } catch { }
                });
            }

            menu.Items.Add(new Separator());
            AddMenuItem(menu, _taskbarManager.IsTaskbarHidden ? "Show Windows Taskbar" : "Hide Windows Taskbar", ToggleTaskbarFromMenu);
            AddMenuItem(menu, "LiquidDock Settings...", _openSettingsAction);
        }

        ShowContextMenu(menu, fe);
        e.Handled = true;
    }

    private void DockBackground_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        _windowPreview.HideAndCleanup();
        ShowContextMenu(CreateDockTaskbarContextMenu(), PillGlassPath);
        e.Handled = true;
    }

    private System.Windows.Controls.ContextMenu CreateDockTaskbarContextMenu()
    {
        var menu = CreateStyledContextMenu();
        var s = _settingsService.Current;

        AddMenuItem(menu, _taskbarManager.IsTaskbarHidden ? "Show Windows Taskbar" : "Hide Windows Taskbar", ToggleTaskbarFromMenu);
        AddMenuItem(menu, "Windows Quick Settings (Win + A)", OpenAnchoredQuickSettings);
        AddMenuItem(menu, "Notifications & Calendar (Win + N)", () => TaskbarManager.OpenNotifications());
        AddMenuItem(menu, "Show Desktop (Win + D)", () => TaskbarManager.ShowDesktop());
        AddMenuItem(menu, "Task Manager", () => TaskbarManager.OpenTaskManager());
        menu.Items.Add(new Separator());

        var themeMenu = new MenuItem { Header = "UI Theme" };
        foreach (var t in ThemeCatalog.All)
        {
            var captured = t;
            string prefix = string.Equals(s.ThemeId, captured.Id, StringComparison.OrdinalIgnoreCase) ? "✓ " : "   ";
            var sub = new MenuItem { Header = $"{prefix}{captured.DisplayName}" };
            sub.Click += (_, _) =>
            {
                s.ThemeId = captured.Id;
                s.DockGlassOpacity = captured.DefaultOpacity;
                _settingsService.Save();
            };
            themeMenu.Items.Add(sub);
        }
        menu.Items.Add(themeMenu);

        var designMenu = new MenuItem { Header = "Dock Design" };
        foreach (DockDesignStyle d in Enum.GetValues<DockDesignStyle>())
        {
            var captured = d;
            string prefix = s.DockDesign == captured ? "✓ " : "   ";
            var sub = new MenuItem { Header = $"{prefix}{FormatDesignName(captured)}" };
            sub.Click += (_, _) =>
            {
                s.DockDesign = captured;
                _settingsService.Save();
            };
            designMenu.Items.Add(sub);
        }
        menu.Items.Add(designMenu);

        AddMenuItem(menu, s.EnableTopNotch ? "Hide Top Media Notch" : "Show Top Media Notch", _toggleNotchAction);
        AddMenuItem(menu, s.DockAutoHide ? "Disable Dock Auto-Hide" : "Enable Dock Auto-Hide", () =>
        {
            s.DockAutoHide = !s.DockAutoHide;
            _settingsService.Save();
        });
        menu.Items.Add(new Separator());
        AddMenuItem(menu, "LiquidDock Settings...", _openSettingsAction);
        AddMenuItem(menu, "Quit & Restore Windows Taskbar", _quitAction);
        return menu;
    }

    private void ShowContextMenu(System.Windows.Controls.ContextMenu menu, UIElement target)
    {
        _contextMenuOpen = true;
        menu.Closed += (_, _) =>
        {
            _contextMenuOpen = false;
            WakeAnimation();
        };
        menu.PlacementTarget = target;
        menu.IsOpen = true;
    }

    private void ToggleTaskbarFromMenu()
    {
        bool nextHide = !_taskbarManager.IsTaskbarHidden;
        _settingsService.Current.AutoHideWindowsTaskbar = nextHide;
        _taskbarManager.SetTaskbarHidden(nextHide);
        _settingsService.Save();
    }

    private void ChevronButton_Click(object sender, RoutedEventArgs e)
    {
        _windowPreview.HideAndCleanup();
        ShowContextMenu(CreateDockTaskbarContextMenu(), ChevronButton);
    }

    private void MediaMiniButton_Click(object sender, RoutedEventArgs e)
    {
        _ = _mediaService.TogglePlayPauseAsync();
    }

    private void OpenAnchoredQuickSettings()
    {
        var primary = System.Windows.Forms.Screen.PrimaryScreen;
        int screenL = primary?.Bounds.Left ?? 0;
        int screenT = primary?.Bounds.Top ?? 0;
        int screenW = primary?.Bounds.Width ?? (int)Math.Round(_screenWidthDip * _dpiScaleX);
        int screenH = primary?.Bounds.Height ?? (int)Math.Round(_screenHeightDip * _dpiScaleY);

        int anchorCenterPx = (int)Math.Round((Left + (_lastPillLeft + _lastPillRight) / 2.0) * _dpiScaleX);
        int anchorTopPx = (int)Math.Round((Top + _lastPillBaseTop) * _dpiScaleY);

        _taskbarManager.OpenQuickSettingsAboveDock(anchorCenterPx, anchorTopPx, screenL, screenT, screenW, screenH);
    }

    private void ControlCenterButton_Click(object sender, RoutedEventArgs e)
    {
        _windowPreview.HideAndCleanup();
        // Open OFFICIAL Windows 11 Quick Settings anchored right above the Dock!
        OpenAnchoredQuickSettings();
    }

    private void VolumeCluster_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        var (vol, _) = _audioService.GetMasterState();
        float delta = e.Delta > 0 ? 0.04f : -0.04f;
        _audioService.SetMute(false);
        _audioService.SetMasterVolume(Math.Clamp(vol + delta, 0f, 1f));
        UpdateTrayStatus();
        e.Handled = true;
    }

    private void DesktopStatsButton_Click(object sender, RoutedEventArgs e)
    {
        TaskbarManager.OpenTaskManager();
    }

    private void ClockButton_Click(object sender, RoutedEventArgs e)
    {
        _windowPreview.HideAndCleanup();
        TaskbarManager.OpenNotifications();
    }

    private void ExtraHideDock_Click(object sender, RoutedEventArgs e)
    {
        _windowPreview.HideAndCleanup();
        _manualHidden = true;
        WakeAnimation();
    }

    private void RevealGrabber_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        _manualHidden = false;
        WakeAnimation();
    }

    private void ExtraShowDesktop_Click(object sender, RoutedEventArgs e) => TaskbarManager.ShowDesktop();
    private void ExtraSnip_Click(object sender, RoutedEventArgs e) => TaskbarManager.OpenSnippingTool();
    private void ExtraStudio_Click(object sender, RoutedEventArgs e) => _openSettingsAction();

    private void UpdateTrayStatus()
    {
        var s = _settingsService.Current;
        DateTime now = DateTime.Now;
        ClockTimeText.Text = now.ToString("h:mm tt");
        ClockDateText.Text = now.ToString("M/d/yyyy");

        bool netUp = NetworkInterface.GetIsNetworkAvailable();
        NetworkGlyph.Opacity = netUp ? 1.0 : 0.45;

        var (vol, muted) = _audioService.GetMasterState();
        VolumeGlyph.Opacity = muted || vol < 0.01f ? 0.45 : 1.0;
        ControlCenterClusterButton.ToolTip = muted
            ? "Windows Quick Settings (Win+A) • Muted (Scroll for volume)"
            : $"Windows Quick Settings (Win+A) • Volume {Math.Round(vol * 100)}% (Scroll for volume)";

        bool hasBattery = SystemStatsService.HasSystemBattery();
        if (s.HideBatteryIndicators || !hasBattery)
        {
            BatteryContainer.Visibility = Visibility.Collapsed;
            if (s.ShowDesktopStatsInDock)
            {
                _statsService.Sample();
                DesktopStatsButton.Visibility = Visibility.Visible;
                DesktopStatsText.Text = $"CPU {_statsService.CpuPercent:0}%";
                DesktopStatsButton.ToolTip = $"Desktop PC — CPU {_statsService.CpuPercent:0}% • RAM {_statsService.RamPercent}% (Click for Task Manager)";
            }
            else
            {
                DesktopStatsButton.Visibility = Visibility.Collapsed;
            }
        }
        else
        {
            DesktopStatsButton.Visibility = Visibility.Collapsed;
            BatteryContainer.Visibility = Visibility.Visible;
            var power = System.Windows.Forms.SystemInformation.PowerStatus;
            float pct = Math.Clamp(power.BatteryLifePercent, 0f, 1f);
            BatteryFillBar.Width = Math.Max(2.0, Math.Round(9.0 * pct));
            bool charging = power.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Online;
            BatteryFillBar.Background = pct < 0.2f && !charging
                ? ThemePalette.FreezeBrush(Color.FromRgb(255, 105, 97))
                : charging
                    ? ThemePalette.FreezeBrush(Color.FromRgb(120, 232, 155))
                    : ThemePalette.FreezeBrush(_activeTheme.Foreground);
            BatteryContainer.ToolTip = $"Battery: {Math.Round(pct * 100)}%{(charging ? " (Charging)" : "")}";
        }
    }

    private static string FormatDesignName(DockDesignStyle d) => d switch
    {
        DockDesignStyle.LiquidWave => "Liquid Wave (Bulge)",
        DockDesignStyle.MacClassicPill => "Mac Classic Pill",
        DockDesignStyle.FloatingSplit => "Floating Split Islands",
        DockDesignStyle.EdgeNeonBar => "Neon Edge Bar",
        DockDesignStyle.MinimalCapsule => "Minimal Compact Capsule",
        _ => d.ToString()
    };

    private System.Windows.Controls.ContextMenu CreateStyledContextMenu()
    {
        return new System.Windows.Controls.ContextMenu
        {
            Background = ThemePalette.FreezeBrush(_activeTheme.FlyoutBackground),
            Foreground = ThemePalette.FreezeBrush(_activeTheme.Foreground),
            BorderBrush = ThemePalette.FreezeBrush(_activeTheme.BorderMid),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(4)
        };
    }

    private void AddMenuItem(System.Windows.Controls.ContextMenu menu, string title, Action action)
    {
        var item = new MenuItem
        {
            Header = title,
            Foreground = ThemePalette.FreezeBrush(_activeTheme.Foreground),
            Background = Brushes.Transparent,
            Padding = new Thickness(10, 5, 14, 5),
            FontSize = 12.5
        };
        item.Click += (_, _) => action();
        menu.Items.Add(item);
    }

    private static string Truncate(string text, int maxLen)
    {
        if (string.IsNullOrEmpty(text) || text.Length <= maxLen) return text;
        return text[..(maxLen - 1)] + "…";
    }

    public void RenderPreviewToPng(string outputPath, int? hoverItemIndex, bool simulateActiveThirdItem = true)
    {
        UpdateScreenMetrics();
        ApplyVisualBrushes();
        SyncItems();
        UpdateTrayStatus();

        if (simulateActiveThirdItem && _slots.Count > 2)
        {
            _slots[2].Item.Windows.Add(new WindowInfo { Title = "YouTube — Google Chrome", IsFocused = true });
            _slots[2].Item.Windows.Add(new WindowInfo { Title = "Facebook — Google Chrome", IsFocused = false });
            _slots[2].Item.IsFocused = true;
            if (_slots.Count > 1)
            {
                _slots[1].Item.Windows.Add(new WindowInfo { Title = "File Explorer", IsFocused = false });
            }
        }

        _previewOverride = true;
        _previewHoverIntensity = hoverItemIndex.HasValue ? 1.0 : 0.0;

        _previewCursorX = Width / 2.0;
        OnFrameRender(null, EventArgs.Empty);

        if (hoverItemIndex.HasValue && hoverItemIndex.Value >= 0 && hoverItemIndex.Value < _slots.Count)
        {
            _previewCursorX = _slots[hoverItemIndex.Value].Item.BaseCenterX;
            OnFrameRender(null, EventArgs.Empty);
            RootCanvas.UpdateLayout();
            OnFrameRender(null, EventArgs.Empty);
        }

        RootCanvas.Measure(new Size(Width, Height));
        RootCanvas.Arrange(new Rect(0, 0, Width, Height));
        RootCanvas.UpdateLayout();

        double extraBarSpan = _settingsService.Current.ShowExtraControlBar ? 145.0 : 0.0;
        double cropX = Math.Max(0, _lastPillLeft - 60);
        double cropW = Math.Min(Width - cropX, (_lastPillRight - _lastPillLeft) + 120 + extraBarSpan);
        var dv = new DrawingVisual();
        using (DrawingContext dc = dv.RenderOpen())
        {
            Color bg = _activeTheme.IsLight ? Color.FromRgb(186, 206, 232) : Color.FromRgb(18, 56, 88);
            dc.DrawRectangle(new SolidColorBrush(bg), null, new Rect(0, 0, cropW, Height));
            var vb = new VisualBrush(RootCanvas)
            {
                Viewbox = new Rect(cropX, 0, cropW, Height),
                ViewboxUnits = BrushMappingMode.Absolute,
                Stretch = Stretch.None
            };
            dc.DrawRectangle(vb, null, new Rect(0, 0, cropW, Height));
        }

        var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(
            (int)Math.Ceiling(cropW * 2),
            (int)Math.Ceiling(Height * 2),
            192,
            192,
            PixelFormats.Pbgra32);
        rtb.Render(dv);

        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
        using var fs = File.Create(outputPath);
        encoder.Save(fs);

        _previewOverride = false;
    }
}
