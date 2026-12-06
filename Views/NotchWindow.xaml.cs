using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using LiquidDock.Models;
using LiquidDock.Services;

namespace LiquidDock.Views;

public partial class NotchWindow : Window
{
    private enum NotchTab { Media, Sliders, System, Downloads }

    private readonly SettingsService _settingsService;
    private readonly MediaService _mediaService;
    private readonly AudioVolumeService _audioService;
    private readonly WindowTrackerService _windowTracker;
    private readonly SystemStatsService _statsService;
    private readonly TaskbarManager _taskbarManager;
    private readonly Action _openSettingsAction;
    private readonly Action _openControlCenterAction;

    private readonly DispatcherTimer _autoCollapseTimer;
    private readonly DispatcherTimer _statusTimer;
    private readonly DispatcherTimer _wakeTimer;
    private readonly DispatcherTimer _eqTimer;

    private double _screenWidthDip = 1920;
    private double _dpiScaleX = 1.0;
    private double _dpiScaleY = 1.0;

    private DateTime _lastRenderTime = DateTime.UtcNow;
    private DateTime _lastBalancedFrameTime = DateTime.MinValue;
    private double _expandProgress = 0.0;
    private double _expandVelocity = 0.0;
    private double _currentSlideY = 0.0;
    private bool _isFullscreenHidden = false;
    private bool _autoExpandedTemp = false;
    private bool _contextMenuOpen = false;
    private bool _suppressSlider = false;
    private double _eqPhase = 0.0;
    private double? _previewExpandOverride = null;

    private bool _isRenderingHooked = false;
    private int _settledFrames = 0;
    private double _lastWakeCursorX = -1;
    private double _lastWakeCursorY = -1;

    private NotchTab _activeTab = NotchTab.Media;
    private MediaSessionState _latestMedia = new();
    private ThemePalette _activeTheme = ThemeCatalog.All[0];
    private Brush _tabActiveBrush = Brushes.White;
    private Brush _tabMutedBrush = Brushes.Gray;

    private const double CompactHeight = 30.0;
    private const double ExpandedHeight = 156.0;

    public NotchWindow(
        SettingsService settingsService,
        MediaService mediaService,
        AudioVolumeService audioService,
        WindowTrackerService windowTracker,
        SystemStatsService statsService,
        TaskbarManager taskbarManager,
        Action openSettingsAction,
        Action openControlCenterAction)
    {
        _settingsService = settingsService;
        _mediaService = mediaService;
        _audioService = audioService;
        _windowTracker = windowTracker;
        _statsService = statsService;
        _taskbarManager = taskbarManager;
        _openSettingsAction = openSettingsAction;
        _openControlCenterAction = openControlCenterAction;

        InitializeComponent();

        _settingsService.SettingsChanged += OnSettingsChanged;
        _mediaService.StateUpdated += OnMediaStateUpdated;
        _mediaService.TrackChanged += OnMediaTrackChanged;

        _autoCollapseTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3.5) };
        _autoCollapseTimer.Tick += (_, _) =>
        {
            _autoExpandedTemp = false;
            _autoCollapseTimer.Stop();
            WakeAnimation();
        };

        _statusTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(950) };
        _statusTimer.Tick += (_, _) => UpdateStatusAndFullscreen();

        _wakeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(45) };
        _wakeTimer.Tick += WakeTimer_Tick;

        // Lightweight equalizer animation independent of geometry redraw
        _eqTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(85) };
        _eqTimer.Tick += EqTimer_Tick;
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        Win32Interop.ApplyToolNoActivateStyle(hwnd);

        UpdateScreenMetrics();
        ApplyTheme();
        OnMediaStateUpdated(_mediaService.State);
        UpdateStatusAndFullscreen();

        _statusTimer.Start();
        _wakeTimer.Start();
        WakeAnimation();
    }

    private void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        UnhookRenderLoop();
        _wakeTimer.Stop();
        _eqTimer.Stop();
        _autoCollapseTimer.Stop();
        _statusTimer.Stop();
        _settingsService.SettingsChanged -= OnSettingsChanged;
        _mediaService.StateUpdated -= OnMediaStateUpdated;
        _mediaService.TrackChanged -= OnMediaTrackChanged;
    }

    private void WakeTimer_Tick(object? sender, EventArgs e)
    {
        if (_isRenderingHooked) return;
        var s = _settingsService.Current;
        if (!s.EnableTopNotch) return;

        Win32Interop.GetCursorPos(out var pt);
        double cursorX = pt.X / _dpiScaleX;
        double cursorY = pt.Y / _dpiScaleY;

        bool moved = Math.Abs(cursorX - _lastWakeCursorX) > 0.5 || Math.Abs(cursorY - _lastWakeCursorY) > 0.5;
        _lastWakeCursorX = cursorX;
        _lastWakeCursorY = cursorY;

        double localX = cursorX - Left;
        double curW = Lerp(s.NotchCompactWidth, s.NotchExpandedWidth, Math.Clamp(_expandProgress, 0, 1));
        double curH = Lerp(CompactHeight, ExpandedHeight, Math.Clamp(_expandProgress, 0, 1));
        double notchLeft = (Width - curW) / 2.0;

        bool nearTopNotch = cursorY >= 0 && cursorY <= curH + 28 &&
                            localX >= notchLeft - 36 && localX <= notchLeft + curW + 36;

        if ((moved && nearTopNotch) || _autoExpandedTemp || _expandProgress > 0.005)
        {
            WakeAnimation();
        }
    }

    private void EqTimer_Tick(object? sender, EventArgs e)
    {
        if (_latestMedia.HasSession && _latestMedia.IsPlaying && CompactContent.Visibility == Visibility.Visible)
        {
            _eqPhase += 0.6;
            EqBar1.Height = 4 + Math.Abs(Math.Sin(_eqPhase)) * 8;
            EqBar2.Height = 4 + Math.Abs(Math.Sin(_eqPhase + 1.1)) * 10;
            EqBar3.Height = 4 + Math.Abs(Math.Sin(_eqPhase + 2.2)) * 8;
            CompactEqPanel.Opacity = 1.0;
        }
        else
        {
            EqBar1.Height = 4;
            EqBar2.Height = 4;
            EqBar3.Height = 4;
            CompactEqPanel.Opacity = 0.35;
            if (!_latestMedia.IsPlaying) _eqTimer.Stop();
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
        _screenWidthDip = primary != null
            ? primary.Bounds.Width / _dpiScaleX
            : SystemParameters.PrimaryScreenWidth;

        Left = (_screenWidthDip - Width) / 2.0;
        Top = 0;
    }

    private void OnSettingsChanged()
    {
        Dispatcher.BeginInvoke(() =>
        {
            UpdateScreenMetrics();
            ApplyTheme();
            WakeAnimation();
        });
    }

    private void ApplyTheme()
    {
        var s = _settingsService.Current;
        _activeTheme = ThemeCatalog.GetById(s.ThemeId);

        NotchBodyPath.Fill = ThemePalette.FreezeBrush(_activeTheme.NotchBackground);
        bool isNeon = s.NotchDesign == NotchDesignStyle.NeonNotch;
        NotchBodyPath.StrokeThickness = isNeon ? 1.4 : 0.9;
        NotchBodyPath.Stroke = ThemePalette.FreezeBrush(isNeon ? _activeTheme.Accent : _activeTheme.NotchBorder);

        NotchShadowPath.Visibility = s.PerformanceMode == PerformanceMode.LowPowerLite
            ? Visibility.Collapsed
            : Visibility.Visible;

        var accentBrush = ThemePalette.FreezeBrush(_activeTheme.Accent);
        EqBar1.Background = accentBrush;
        EqBar2.Background = accentBrush;
        EqBar3.Background = accentBrush;

        _tabActiveBrush = Brushes.White;
        _tabMutedBrush = new SolidColorBrush(Color.FromRgb(141, 149, 162));
        ((SolidColorBrush)_tabMutedBrush).Freeze();

        // Update system tab icon for battery vs desktop CPU chip
        bool hasBattery = !s.HideBatteryIndicators && SystemStatsService.HasSystemBattery();
        TabSystemIcon.Data = Geometry.Parse(hasBattery
            ? "M16.67,4H15V2H9V4H7.33A1.33,1.33 0 0,0 6,5.33V20.67C6,21.4 6.6,22 7.33,22H16.67A1.33,1.33 0 0,0 18,20.67V5.33C18,4.6 17.4,4 16.67,4Z"
            : "M9,3V5H7A2,2 0 0,0 5,7V9H3V11H5V13H3V15H5V17A2,2 0 0,0 7,19H9V21H11V19H13V21H15V19H17A2,2 0 0,0 19,17V15H21V13H19V11H21V9H19V7A2,2 0 0,0 17,5H15V3H13V5H11V3H9M7,7H17V17H7V7M9,9V15H15V9H9Z");
    }

    private void OnMediaTrackChanged(MediaSessionState state)
    {
        if (_settingsService.Current.NotchAutoExpandOnTrackChange && _settingsService.Current.EnableTopNotch)
        {
            _autoExpandedTemp = true;
            _autoCollapseTimer.Stop();
            _autoCollapseTimer.Start();
            WakeAnimation();
        }
    }

    private void OnMediaStateUpdated(MediaSessionState state)
    {
        _latestMedia = state;

        if (state.HasSession)
        {
            CompactStatusText.Text = state.Title;
            TrackTitleText.Text = state.Title;
            TrackArtistText.Text = string.IsNullOrWhiteSpace(state.Artist) ? state.SourceApp : state.Artist;

            if (state.AlbumArt != null)
            {
                CompactAlbumImage.Source = state.AlbumArt;
                CompactAlbumImage.Visibility = Visibility.Visible;
                ExpandedAlbumImage.Source = state.AlbumArt;
                ExpandedAlbumImage.Visibility = Visibility.Visible;
            }
            else
            {
                CompactAlbumImage.Visibility = Visibility.Collapsed;
                ExpandedAlbumImage.Visibility = Visibility.Collapsed;
            }

            PlayPauseGlyph.Data = Geometry.Parse(state.IsPlaying
                ? "M6,19H10V5H6V19M14,5V19H18V5H14Z"
                : "M8,5.14V19.14L19,12.14L8,5.14Z");

            if (state.IsPlaying && !_eqTimer.IsEnabled && _settingsService.Current.PerformanceMode != PerformanceMode.LowPowerLite)
            {
                _eqTimer.Start();
            }

            TimeSpan dur = state.Duration;
            TimeSpan pos = state.Position;
            if (dur > TimeSpan.Zero)
            {
                if (pos > dur) pos = dur;
                ElapsedTimeText.Text = FormatTime(pos);
                RemainingTimeText.Text = "-" + FormatTime(dur - pos);
                double ratio = Math.Clamp(pos.TotalSeconds / dur.TotalSeconds, 0.0, 1.0);
                double trackW = SeekBarHitArea.ActualWidth > 0 ? SeekBarHitArea.ActualWidth : 380;
                SeekBarFill.Width = trackW * ratio;
            }
            else
            {
                ElapsedTimeText.Text = FormatTime(pos);
                RemainingTimeText.Text = "--:--";
                SeekBarFill.Width = 0;
            }
        }
        else
        {
            CompactStatusText.Text = DateTime.Now.ToString("h:mm tt");
            TrackTitleText.Text = "No Media Playing";
            TrackArtistText.Text = "Play audio or video in any app";
            CompactAlbumImage.Visibility = Visibility.Collapsed;
            ExpandedAlbumImage.Visibility = Visibility.Collapsed;
            PlayPauseGlyph.Data = Geometry.Parse("M8,5.14V19.14L19,12.14L8,5.14Z");
            ElapsedTimeText.Text = "0:00";
            RemainingTimeText.Text = "-0:00";
            SeekBarFill.Width = 0;
            EqTimer_Tick(null, EventArgs.Empty);
        }

        if (_settingsService.Current.NotchHideWhenIdle)
        {
            WakeAnimation();
        }
    }

    private void UpdateStatusAndFullscreen()
    {
        var s = _settingsService.Current;
        bool nextFullscreen = s.AutoHideInFullscreen && _windowTracker.IsFullscreenAppActive();
        if (nextFullscreen != _isFullscreenHidden)
        {
            _isFullscreenHidden = nextFullscreen;
            WakeAnimation();
        }

        if (!_latestMedia.HasSession)
        {
            CompactStatusText.Text = DateTime.Now.ToString("h:mm tt");
        }

        if (_activeTab == NotchTab.System) RefreshSystemInfo();
        else if (_activeTab == NotchTab.Sliders) RefreshSlidersInfo();
    }

    private void OnFrameRender(object? sender, EventArgs e)
    {
        var s = _settingsService.Current;
        if (!s.EnableTopNotch)
        {
            if (Visibility == Visibility.Visible) Visibility = Visibility.Collapsed;
            UnhookRenderLoop();
            return;
        }

        DateTime now = DateTime.UtcNow;
        if (!_previewExpandOverride.HasValue && s.PerformanceMode != PerformanceMode.Smooth120Hz)
        {
            double minMs = s.PerformanceMode == PerformanceMode.Balanced60Hz ? 15.5 : 28.0;
            if ((now - _lastBalancedFrameTime).TotalMilliseconds < minMs)
                return;
            _lastBalancedFrameTime = now;
        }

        double dt = (now - _lastRenderTime).TotalSeconds;
        _lastRenderTime = now;
        if (dt <= 0 || dt > 0.05) dt = 0.016;

        bool idleHide = s.NotchHideWhenIdle && !_latestMedia.HasSession && !_autoExpandedTemp;
        if (Visibility != Visibility.Visible) Visibility = Visibility.Visible;

        bool isHovering = false;
        double targetExpand = 0.0;
        double clampedP;
        double targetSlide = 0.0;

        if (_previewExpandOverride.HasValue)
        {
            _expandProgress = _previewExpandOverride.Value;
            clampedP = _expandProgress;
            NotchSlideTransform.Y = 0.0;
        }
        else
        {
            Win32Interop.GetCursorPos(out var pt);
            double cursorScreenX = pt.X / _dpiScaleX;
            double cursorScreenY = pt.Y / _dpiScaleY;
            double localX = cursorScreenX - Left;
            double localY = cursorScreenY - Top;

            double curW = Lerp(s.NotchCompactWidth, s.NotchExpandedWidth, Math.Clamp(_expandProgress, 0, 1));
            double curH = Lerp(CompactHeight, ExpandedHeight, Math.Clamp(_expandProgress, 0, 1));
            double notchLeft = (Width - curW) / 2.0;
            double notchRight = notchLeft + curW;

            isHovering = !_isFullscreenHidden && !idleHide &&
                         localY >= 0 && localY <= curH + 12 &&
                         localX >= notchLeft - 14 && localX <= notchRight + 14;

            bool shouldExpand = !_isFullscreenHidden && !idleHide && (isHovering || _autoExpandedTemp || _contextMenuOpen);
            targetExpand = shouldExpand ? 1.0 : 0.0;

            const double stiffness = 210.0;
            const double damping = 23.0;
            double accel = stiffness * (targetExpand - _expandProgress) - damping * _expandVelocity;
            _expandVelocity += accel * dt;
            _expandProgress += _expandVelocity * dt;
            clampedP = Math.Clamp(_expandProgress, 0.0, 1.06);

            targetSlide = (_isFullscreenHidden || idleHide) ? -(ExpandedHeight + 28) : 0.0;
            _currentSlideY += (targetSlide - _currentSlideY) * (1.0 - Math.Exp(-dt * 14.0));
            NotchSlideTransform.Y = _currentSlideY;
        }

        double w = Lerp(s.NotchCompactWidth, s.NotchExpandedWidth, clampedP);
        double h = Lerp(CompactHeight, ExpandedHeight, clampedP);
        double topY = s.NotchDesign == NotchDesignStyle.FloatingIsland ? 8.0 : 0.0;
        double ear = Lerp(10.0, 16.0, clampedP);
        double botR = Lerp(14.0, 22.0, clampedP);

        double xL = (Width - w) / 2.0;
        Geometry geo = s.NotchDesign == NotchDesignStyle.FloatingIsland
            ? BuildFloatingIslandGeometry(xL, topY, w, h, Math.Min(15.0 + clampedP * 7.0, h / 2.0))
            : BuildNotchGeometry(xL, w, h, ear, botR);

        NotchShadowPath.Data = geo;
        NotchBodyPath.Data = geo;

        CompactContent.Width = w;
        Canvas.SetLeft(CompactContent, xL);
        Canvas.SetTop(CompactContent, topY);
        CompactContent.Opacity = Math.Clamp(1.0 - clampedP * 2.6, 0.0, 1.0);
        CompactContent.Visibility = CompactContent.Opacity > 0.02 ? Visibility.Visible : Visibility.Collapsed;

        ExpandedContent.Width = w;
        ExpandedContent.Height = h;
        Canvas.SetLeft(ExpandedContent, xL);
        Canvas.SetTop(ExpandedContent, topY);
        ExpandedContent.Opacity = Math.Clamp((clampedP - 0.32) / 0.68, 0.0, 1.0);
        ExpandedContent.Visibility = ExpandedContent.Opacity > 0.02 ? Visibility.Visible : Visibility.Collapsed;

        if (!_previewExpandOverride.HasValue)
        {
            bool atRest = !isHovering &&
                          !_autoExpandedTemp &&
                          !_contextMenuOpen &&
                          Math.Abs(targetExpand - _expandProgress) < 0.002 &&
                          Math.Abs(_expandVelocity) < 0.01 &&
                          Math.Abs(targetSlide - _currentSlideY) < 0.2;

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

    private static StreamGeometry BuildNotchGeometry(double left, double width, double height, double earRadius, double bottomRadius)
    {
        double right = left + width;
        double ear = Math.Min(earRadius, height * 0.45);
        double botR = Math.Min(bottomRadius, Math.Min(width / 2.0, height - ear));

        var geo = new StreamGeometry();
        using (StreamGeometryContext ctx = geo.Open())
        {
            ctx.BeginFigure(new Point(left - ear, 0), isFilled: true, isClosed: true);
            ctx.QuadraticBezierTo(new Point(left, 0), new Point(left, ear), true, true);
            ctx.LineTo(new Point(left, height - botR), true, true);
            ctx.ArcTo(new Point(left + botR, height), new Size(botR, botR), 0, false, SweepDirection.Counterclockwise, true, true);
            ctx.LineTo(new Point(right - botR, height), true, true);
            ctx.ArcTo(new Point(right, height - botR), new Size(botR, botR), 0, false, SweepDirection.Counterclockwise, true, true);
            ctx.LineTo(new Point(right, ear), true, true);
            ctx.QuadraticBezierTo(new Point(right, 0), new Point(right + ear, 0), true, true);
            ctx.LineTo(new Point(left - ear, 0), true, true);
        }

        geo.Freeze();
        return geo;
    }

    private static StreamGeometry BuildFloatingIslandGeometry(double left, double top, double width, double height, double radius)
    {
        double r = Math.Min(radius, Math.Min(width / 2.0, height / 2.0));
        var rect = new RectangleGeometry(new Rect(left, top, width, height), r, r);
        var stream = new StreamGeometry();
        using (var ctx = stream.Open())
        {
            var pf = rect.GetFlattenedPathGeometry();
            foreach (var fig in pf.Figures)
            {
                ctx.BeginFigure(fig.StartPoint, true, true);
                foreach (var seg in fig.Segments)
                {
                    if (seg is PolyLineSegment pls) ctx.PolyLineTo(pls.Points, true, true);
                    else if (seg is LineSegment ls) ctx.LineTo(ls.Point, true, true);
                }
            }
        }
        stream.Freeze();
        return stream;
    }

    private void SwitchTab(NotchTab tab)
    {
        _activeTab = tab;
        MediaPanel.Visibility = tab == NotchTab.Media ? Visibility.Visible : Visibility.Collapsed;
        SlidersPanel.Visibility = tab == NotchTab.Sliders ? Visibility.Visible : Visibility.Collapsed;
        SystemPanel.Visibility = tab == NotchTab.System ? Visibility.Visible : Visibility.Collapsed;
        DownloadsPanel.Visibility = tab == NotchTab.Downloads ? Visibility.Visible : Visibility.Collapsed;

        TabMusicIcon.Fill = tab == NotchTab.Media ? _tabActiveBrush : _tabMutedBrush;
        TabSlidersIcon.Fill = tab == NotchTab.Sliders ? _tabActiveBrush : _tabMutedBrush;
        TabSystemIcon.Fill = tab == NotchTab.System ? _tabActiveBrush : _tabMutedBrush;
        TabDownloadsIcon.Fill = tab == NotchTab.Downloads ? _tabActiveBrush : _tabMutedBrush;

        if (tab == NotchTab.Sliders) RefreshSlidersInfo();
        if (tab == NotchTab.System) RefreshSystemInfo();
        if (tab == NotchTab.Downloads) RefreshDownloadsList();
    }

    private void RefreshSlidersInfo()
    {
        var (vol, muted) = _audioService.GetMasterState();
        _suppressSlider = true;
        NotchVolumeSlider.Value = Math.Round(vol * 100);
        NotchVolumeLabel.Text = muted ? "Mute" : $"{Math.Round(vol * 100)}%";
        _suppressSlider = false;
    }

    private void RefreshSystemInfo()
    {
        _statsService.Sample();
        var s = _settingsService.Current;
        bool hasBattery = !s.HideBatteryIndicators && SystemStatsService.HasSystemBattery();

        if (hasBattery)
        {
            var pwr = System.Windows.Forms.SystemInformation.PowerStatus;
            SystemHeaderText.Text = "Laptop System & Power";
            SystemBatteryDetailText.Text =
                $"Battery {Math.Round(pwr.BatteryLifePercent * 100)}% ({(pwr.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Online ? "AC" : "Battery")})  •  CPU {_statsService.CpuPercent:0}%  •  RAM {_statsService.RamPercent}%";
        }
        else
        {
            SystemHeaderText.Text = "Desktop System Monitor";
            SystemBatteryDetailText.Text =
                $"CPU {_statsService.CpuPercent:0}%   •   RAM {_statsService.UsedRamGb:0.0} / {_statsService.TotalRamGb:0.0} GB ({_statsService.RamPercent}%)";
        }

        SystemTimeDetailText.Text = $"Network: {SystemStatsService.GetPrimaryNetworkName()}   •   {DateTime.Now:h:mm tt}";
        var scr = System.Windows.Forms.Screen.PrimaryScreen;
        if (scr != null)
        {
            SystemScreenDetailText.Text = $"Display: {scr.Bounds.Width} × {scr.Bounds.Height}";
        }
    }

    private void RefreshDownloadsList()
    {
        DownloadsListPanel.Children.Clear();
        string dlDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        if (!Directory.Exists(dlDir))
        {
            DownloadsListPanel.Children.Add(new TextBlock { Text = "Downloads folder not found", Foreground = Brushes.Gray, FontSize = 11.5 });
            return;
        }

        try
        {
            var files = new DirectoryInfo(dlDir)
                .GetFiles()
                .Where(f => !f.Attributes.HasFlag(FileAttributes.Hidden))
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .Take(3)
                .ToList();

            if (files.Count == 0)
            {
                DownloadsListPanel.Children.Add(new TextBlock { Text = "No recent files", Foreground = Brushes.Gray, FontSize = 11.5 });
                return;
            }

            foreach (var f in files)
            {
                var btn = new Button
                {
                    Content = $"{f.Name}",
                    HorizontalContentAlignment = HorizontalAlignment.Left,
                    Background = new SolidColorBrush(Color.FromArgb(24, 255, 255, 255)),
                    Foreground = new SolidColorBrush(Color.FromRgb(230, 236, 244)),
                    BorderThickness = new Thickness(0),
                    Padding = new Thickness(8, 4, 8, 4),
                    Margin = new Thickness(0, 2, 0, 2),
                    FontSize = 11.5,
                    Cursor = Cursors.Hand
                };
                string fullPath = f.FullName;
                btn.Click += (_, _) =>
                {
                    try { Process.Start(new ProcessStartInfo { FileName = fullPath, UseShellExecute = true }); } catch { }
                };
                DownloadsListPanel.Children.Add(btn);
            }
        }
        catch
        {
            DownloadsListPanel.Children.Add(new TextBlock { Text = "Unable to list Downloads", Foreground = Brushes.Gray, FontSize = 11.5 });
        }
    }

    private void Notch_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        var menu = new System.Windows.Controls.ContextMenu
        {
            Background = ThemePalette.FreezeBrush(_activeTheme.FlyoutBackground),
            Foreground = ThemePalette.FreezeBrush(_activeTheme.Foreground),
            BorderBrush = ThemePalette.FreezeBrush(_activeTheme.BorderMid),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(4)
        };

        void AddItem(string text, Action act)
        {
            var mi = new MenuItem { Header = text };
            mi.Click += (_, _) => act();
            menu.Items.Add(mi);
        }

        AddItem(_taskbarManager.IsTaskbarHidden ? "Show Windows Taskbar" : "Hide Windows Taskbar", () =>
        {
            bool nextHide = !_taskbarManager.IsTaskbarHidden;
            _settingsService.Current.AutoHideWindowsTaskbar = nextHide;
            _taskbarManager.SetTaskbarHidden(nextHide);
            _settingsService.Save();
        });
        AddItem("Windows Quick Settings (Win + A)", () => TaskbarManager.OpenQuickSettings());

        var designMenu = new MenuItem { Header = "Notch Style" };
        foreach (NotchDesignStyle style in Enum.GetValues<NotchDesignStyle>())
        {
            var captured = style;
            string prefix = _settingsService.Current.NotchDesign == captured ? "✓ " : "   ";
            var sub = new MenuItem { Header = $"{prefix}{captured}" };
            sub.Click += (_, _) =>
            {
                _settingsService.Current.NotchDesign = captured;
                _settingsService.Save();
            };
            designMenu.Items.Add(sub);
        }
        menu.Items.Add(designMenu);

        AddItem("LiquidDock Settings...", _openSettingsAction);

        _contextMenuOpen = true;
        menu.Closed += (_, _) =>
        {
            _contextMenuOpen = false;
            WakeAnimation();
        };
        menu.PlacementTarget = NotchBodyPath;
        menu.IsOpen = true;
        e.Handled = true;
    }

    private void TabMusic_Click(object sender, RoutedEventArgs e) => SwitchTab(NotchTab.Media);
    private void TabDownloads_Click(object sender, RoutedEventArgs e) => SwitchTab(NotchTab.Downloads);
    private void TabSystem_Click(object sender, RoutedEventArgs e) => SwitchTab(NotchTab.System);
    private void TabSliders_Click(object sender, RoutedEventArgs e) => SwitchTab(NotchTab.Sliders);

    private void TabBrowser_Click(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo { FileName = "https://www.google.com", UseShellExecute = true }); } catch { }
    }

    private void TabNotifications_Click(object sender, RoutedEventArgs e) => TaskbarManager.OpenNotifications();
    private void TabApps_Click(object sender, RoutedEventArgs e) => TaskbarManager.OpenStartMenu();
    private void TabTaskView_Click(object sender, RoutedEventArgs e) => TaskbarManager.OpenTaskView();
    private void TabAudioDevices_Click(object sender, RoutedEventArgs e) => TaskbarManager.OpenCastAndAudio();
    private void SettingsGear_Click(object sender, RoutedEventArgs e) => _openSettingsAction();

    private void PrevButton_Click(object sender, RoutedEventArgs e) => _ = _mediaService.PreviousAsync();
    private void PlayPauseButton_Click(object sender, RoutedEventArgs e) => _ = _mediaService.TogglePlayPauseAsync();
    private void NextButton_Click(object sender, RoutedEventArgs e) => _ = _mediaService.NextAsync();

    private void SeekBar_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_latestMedia.HasSession || _latestMedia.Duration <= TimeSpan.Zero) return;
        double x = e.GetPosition(SeekBarHitArea).X;
        double ratio = Math.Clamp(x / Math.Max(1.0, SeekBarHitArea.ActualWidth), 0.0, 1.0);
        TimeSpan target = TimeSpan.FromSeconds(_latestMedia.Duration.TotalSeconds * ratio);
        _ = _mediaService.SeekAsync(target);
    }

    private void NotchVolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressSlider) return;
        _audioService.SetMute(false);
        _audioService.SetMasterVolume((float)(e.NewValue / 100.0));
        NotchVolumeLabel.Text = $"{Math.Round(e.NewValue)}%";
    }

    private void NotchMute_Click(object sender, RoutedEventArgs e)
    {
        var (_, muted) = _audioService.GetMasterState();
        _audioService.SetMute(!muted);
        RefreshSlidersInfo();
    }

    private void OpenTaskMgr_Click(object sender, RoutedEventArgs e) => TaskbarManager.OpenTaskManager();

    private void OpenDownloadsFolder_Click(object sender, RoutedEventArgs e)
    {
        string dlDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        try { Process.Start("explorer.exe", dlDir); } catch { }
    }

    private static string FormatTime(TimeSpan ts)
    {
        if (ts < TimeSpan.Zero) ts = TimeSpan.Zero;
        return ts.TotalHours >= 1
            ? ts.ToString(@"h\:mm\:ss")
            : ts.ToString(@"m\:ss");
    }

    private static double Lerp(double a, double b, double t) => a + (b - a) * t;

    public void RenderPreviewToPng(string outputPath, bool expanded, bool samplePlaying = true)
    {
        UpdateScreenMetrics();
        ApplyTheme();
        if (samplePlaying)
        {
            OnMediaStateUpdated(new MediaSessionState
            {
                HasSession = true,
                IsPlaying = true,
                Title = "Late Night Drive",
                Artist = "LiquidDock Radio",
                SourceApp = "limusic",
                Position = TimeSpan.FromSeconds(17),
                Duration = TimeSpan.FromMinutes(9) + TimeSpan.FromSeconds(59)
            });
        }

        _previewExpandOverride = expanded ? 1.0 : 0.0;
        OnFrameRender(null, EventArgs.Empty);

        RootCanvas.Measure(new Size(Width, Height));
        RootCanvas.Arrange(new Rect(0, 0, Width, Height));
        RootCanvas.UpdateLayout();

        if (samplePlaying && SeekBarHitArea.ActualWidth > 0)
        {
            SeekBarFill.Width = SeekBarHitArea.ActualWidth * (17.0 / 599.0);
        }

        var dv = new DrawingVisual();
        using (DrawingContext dc = dv.RenderOpen())
        {
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(236, 234, 229)), null, new Rect(0, 0, Width, Height));
            var vb = new VisualBrush(RootCanvas) { Stretch = Stretch.None };
            dc.DrawRectangle(vb, null, new Rect(0, 0, Width, Height));
        }

        var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(
            (int)Math.Ceiling(Width * 2),
            (int)Math.Ceiling(Height * 2),
            192,
            192,
            PixelFormats.Pbgra32);
        rtb.Render(dv);

        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
        using var fs = File.Create(outputPath);
        encoder.Save(fs);

        _previewExpandOverride = null;
    }
}
