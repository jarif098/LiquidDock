using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using LiquidDock.Models;
using LiquidDock.Services;
using Microsoft.Win32;

namespace LiquidDock.Views;

public partial class SettingsWindow : Window
{
    private readonly SettingsService _settingsService;
    private readonly TaskbarManager _taskbarManager;
    private readonly Action _quitAction;
    private bool _loading = true;

    public SettingsWindow(SettingsService settingsService, TaskbarManager taskbarManager, Action quitAction)
    {
        _settingsService = settingsService;
        _taskbarManager = taskbarManager;
        _quitAction = quitAction;

        InitializeComponent();
        _settingsService.SettingsChanged += OnExternalSettingsChanged;

        LoadFromSettings();
        SwitchPage(0);
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero)
        {
            int pref = Win32Interop.DWMWCP_ROUND;
            Win32Interop.DwmSetWindowAttribute(hwnd, Win32Interop.DWMWA_WINDOW_CORNER_PREFERENCE, ref pref, sizeof(int));
        }
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        }
        else if (e.LeftButton == MouseButtonState.Pressed)
        {
            DragMove();
        }
    }

    private void MinimizeBtn_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void OnExternalSettingsChanged()
    {
        if (IsVisible)
        {
            Dispatcher.BeginInvoke(LoadFromSettings);
        }
    }

    private void LoadFromSettings()
    {
        _loading = true;
        var s = _settingsService.Current;

        EnableBottomDockChk.IsChecked = s.EnableBottomDock;
        EnableTopNotchChk.IsChecked = s.EnableTopNotch;
        AutoHideWinTaskbarChk.IsChecked = s.AutoHideWindowsTaskbar;
        AutoHideFullscreenChk.IsChecked = s.AutoHideInFullscreen;
        DockAutoHideChk.IsChecked = s.DockAutoHide;
        HideDelaySlider.Value = Math.Clamp(s.DockHideDelaySeconds, 0.0, 5.0);
        HideSmoothnessSlider.Value = Math.Clamp(s.DockHideSmoothness, 0.20, 1.00);
        StartWithWindowsChk.IsChecked = StartupService.IsStartupEnabled();

        HideBatteryChk.IsChecked = s.HideBatteryIndicators;
        ShowDesktopStatsChk.IsChecked = s.ShowDesktopStatsInDock;

        IconSizeSlider.Value = s.BaseIconSize;
        MagScaleSlider.Value = s.MagnificationScale;
        WaveBulgeSlider.Value = s.WaveBulgeStrength;
        BottomMarginSlider.Value = s.DockBottomMargin;
        CornerRadiusSlider.Value = s.DockCornerRadius;
        GlassOpacitySlider.Value = s.DockGlassOpacity;

        WallpaperBlurChk.IsChecked = s.UseWallpaperBlurGlass;
        ShowStartChk.IsChecked = s.ShowStartButton;
        ShowTrayChk.IsChecked = s.ShowSystemTrayInDock;
        ShowClockChk.IsChecked = s.ShowClockInDock;
        ShowUnpinnedChk.IsChecked = s.ShowUnpinnedRunningApps;
        ShowExtraBarChk.IsChecked = s.ShowExtraControlBar;

        NotchAutoExpandChk.IsChecked = s.NotchAutoExpandOnTrackChange;
        NotchHideIdleChk.IsChecked = s.NotchHideWhenIdle;
        NotchCompactWidthSlider.Value = s.NotchCompactWidth;
        NotchExpandedWidthSlider.Value = s.NotchExpandedWidth;

        UpdatePreviewStage();
        BuildThemeCards();
        BuildDockDesignCards();
        BuildNotchDesignCards();
        BuildPerfModeCards();
        UpdateSliderLabels();
        RefreshPinnedList();
        _loading = false;
    }

    private void UpdatePreviewStage()
    {
        var s = _settingsService.Current;
        ThemePalette t = ThemeCatalog.GetById(s.ThemeId);

        ActiveThemeBadge.Text = $"{t.DisplayName.ToUpperInvariant()}  ·  {s.DockDesign.ToString().ToUpperInvariant()}";

        byte alpha = (byte)Math.Clamp((int)(s.DockGlassOpacity * 245), 40, 240);
        PreviewStagePill.Background = new LinearGradientBrush(
            Color.FromArgb(alpha, t.GlassTop.R, t.GlassTop.G, t.GlassTop.B),
            Color.FromArgb(alpha, t.GlassBottom.R, t.GlassBottom.G, t.GlassBottom.B),
            new Point(0, 0),
            new Point(0, 1));
        PreviewStagePill.BorderBrush = ThemePalette.FreezeBrush(t.BorderTop);
        PreviewStagePill.CornerRadius = new CornerRadius(Math.Min(s.DockCornerRadius, 17));
        PreviewStageClock.Foreground = ThemePalette.FreezeBrush(t.Foreground);
        PreviewStageClock.Text = DateTime.Now.ToString("h:mm tt");
    }

    private void BuildThemeCards()
    {
        ThemeCardsPanel.Children.Clear();
        string curId = _settingsService.Current.ThemeId;

        foreach (var theme in ThemeCatalog.All)
        {
            bool selected = string.Equals(theme.Id, curId, StringComparison.OrdinalIgnoreCase);

            var card = new Border
            {
                Width = 198,
                Margin = new Thickness(0, 0, 8, 8),
                Padding = new Thickness(11, 9, 11, 9),
                CornerRadius = new CornerRadius(9),
                Background = new SolidColorBrush(selected ? Color.FromRgb(32, 26, 24) : Color.FromRgb(19, 19, 22)),
                BorderBrush = new SolidColorBrush(selected ? Color.FromRgb(255, 106, 61) : Color.FromRgb(39, 39, 44)),
                BorderThickness = new Thickness(selected ? 1.5 : 1.0),
                Cursor = Cursors.Hand
            };

            var row = new DockPanel();
            var swatch = new Border
            {
                Width = 24,
                Height = 24,
                CornerRadius = new CornerRadius(6),
                Margin = new Thickness(0, 0, 10, 0),
                BorderBrush = new SolidColorBrush(Color.FromArgb(95, 255, 255, 255)),
                BorderThickness = new Thickness(0.8),
                Background = new LinearGradientBrush(theme.PreviewSwatchA, theme.PreviewSwatchB, 45)
            };
            DockPanel.SetDock(swatch, Dock.Left);
            row.Children.Add(swatch);

            var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            info.Children.Add(new TextBlock
            {
                Text = theme.DisplayName,
                Foreground = Brushes.White,
                FontWeight = FontWeights.SemiBold,
                FontSize = 12,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            info.Children.Add(new TextBlock
            {
                Text = selected ? "Active" : (theme.IsLight ? "Light glass" : "Dark glass"),
                Foreground = new SolidColorBrush(selected ? Color.FromRgb(255, 133, 94) : Color.FromRgb(113, 113, 122)),
                FontFamily = new FontFamily("Cascadia Mono, Consolas"),
                FontSize = 10
            });
            row.Children.Add(info);

            card.Child = row;
            var captured = theme;
            card.MouseLeftButtonUp += (_, _) =>
            {
                _settingsService.Current.ThemeId = captured.Id;
                _settingsService.Current.DockGlassOpacity = captured.DefaultOpacity;
                _settingsService.NotifyLiveChange();
                LoadFromSettings();
            };

            ThemeCardsPanel.Children.Add(card);
        }
    }

    private void BuildDockDesignCards()
    {
        DockDesignCardsPanel.Children.Clear();
        var options = new (DockDesignStyle Style, string Title, string Tag)[]
        {
            (DockDesignStyle.LiquidWave, "Liquid Wave", "Curved bulge"),
            (DockDesignStyle.MacClassicPill, "Mac Classic", "Straight pill"),
            (DockDesignStyle.FloatingSplit, "Split Islands", "2 capsules"),
            (DockDesignStyle.EdgeNeonBar, "Accent Rim", "Crisp frame"),
            (DockDesignStyle.MinimalCapsule, "Minimal", "Ultra compact")
        };

        foreach (var opt in options)
        {
            bool selected = _settingsService.Current.DockDesign == opt.Style;
            DockDesignCardsPanel.Children.Add(CreateChipCard(opt.Title, opt.Tag, selected, () =>
            {
                _settingsService.Current.DockDesign = opt.Style;
                _settingsService.NotifyLiveChange();
                LoadFromSettings();
            }, width: 120));
        }
    }

    private void BuildNotchDesignCards()
    {
        NotchDesignCardsPanel.Children.Clear();
        var options = new (NotchDesignStyle Style, string Title, string Tag)[]
        {
            (NotchDesignStyle.DynamicNotch, "Bezel Notch", "Concave ears"),
            (NotchDesignStyle.FloatingIsland, "Island Pill", "Detached"),
            (NotchDesignStyle.NeonNotch, "Accent Rim", "Tinted edge")
        };

        foreach (var opt in options)
        {
            bool selected = _settingsService.Current.NotchDesign == opt.Style;
            NotchDesignCardsPanel.Children.Add(CreateChipCard(opt.Title, opt.Tag, selected, () =>
            {
                _settingsService.Current.NotchDesign = opt.Style;
                _settingsService.NotifyLiveChange();
                LoadFromSettings();
            }, width: 120));
        }
    }

    private void BuildPerfModeCards()
    {
        PerfModeCardsPanel.Children.Clear();
        var modes = new (PerformanceMode Mode, string Title, string Tag)[]
        {
            (PerformanceMode.Smooth120Hz, "120Hz+ Smooth", "Idle sleep"),
            (PerformanceMode.Balanced60Hz, "60Hz Balanced", "Idle sleep"),
            (PerformanceMode.LowPowerLite, "Lite Mode", "Low GPU")
        };

        foreach (var m in modes)
        {
            bool selected = _settingsService.Current.PerformanceMode == m.Mode;
            PerfModeCardsPanel.Children.Add(CreateChipCard(m.Title, m.Tag, selected, () =>
            {
                _settingsService.Current.PerformanceMode = m.Mode;
                _settingsService.NotifyLiveChange();
                LoadFromSettings();
            }, width: 145));
        }
    }

    private static Border CreateChipCard(string title, string tag, bool selected, Action onClick, double width)
    {
        var card = new Border
        {
            Width = width,
            Margin = new Thickness(0, 0, 8, 8),
            Padding = new Thickness(10, 8, 10, 8),
            CornerRadius = new CornerRadius(8),
            Background = new SolidColorBrush(selected ? Color.FromRgb(32, 26, 24) : Color.FromRgb(19, 19, 22)),
            BorderBrush = new SolidColorBrush(selected ? Color.FromRgb(255, 106, 61) : Color.FromRgb(39, 39, 44)),
            BorderThickness = new Thickness(selected ? 1.5 : 1.0),
            Cursor = Cursors.Hand
        };

        var stack = new StackPanel();
        stack.Children.Add(new TextBlock
        {
            Text = title,
            Foreground = Brushes.White,
            FontWeight = FontWeights.SemiBold,
            FontSize = 12
        });
        stack.Children.Add(new TextBlock
        {
            Text = tag,
            Foreground = new SolidColorBrush(selected ? Color.FromRgb(255, 133, 94) : Color.FromRgb(113, 113, 122)),
            FontFamily = new FontFamily("Cascadia Mono, Consolas"),
            FontSize = 10,
            Margin = new Thickness(0, 2, 0, 0)
        });
        card.Child = stack;
        card.MouseLeftButtonUp += (_, _) => onClick();
        return card;
    }

    private void SwitchPage(int index)
    {
        PageThemes.Visibility = index == 0 ? Visibility.Visible : Visibility.Collapsed;
        PageDock.Visibility = index == 1 ? Visibility.Visible : Visibility.Collapsed;
        PageNotch.Visibility = index == 2 ? Visibility.Visible : Visibility.Collapsed;
        PageSystem.Visibility = index == 3 ? Visibility.Visible : Visibility.Collapsed;
        PagePins.Visibility = index == 4 ? Visibility.Visible : Visibility.Collapsed;

        Button[] navBtns = { NavThemesBtn, NavDockBtn, NavNotchBtn, NavSystemBtn, NavPinsBtn };
        for (int i = 0; i < navBtns.Length; i++)
        {
            bool active = i == index;
            navBtns[i].Background = active
                ? new SolidColorBrush(Color.FromRgb(36, 36, 42))
                : Brushes.Transparent;
            navBtns[i].Foreground = active
                ? Brushes.White
                : new SolidColorBrush(Color.FromRgb(142, 142, 150));
        }
    }

    private void NavThemes_Click(object sender, RoutedEventArgs e) => SwitchPage(0);
    private void NavDock_Click(object sender, RoutedEventArgs e) => SwitchPage(1);
    private void NavNotch_Click(object sender, RoutedEventArgs e) => SwitchPage(2);
    private void NavSystem_Click(object sender, RoutedEventArgs e) => SwitchPage(3);
    private void NavPins_Click(object sender, RoutedEventArgs e) => SwitchPage(4);

    private void RefreshPinnedList()
    {
        PinnedAppsList.ItemsSource = null;
        PinnedAppsList.ItemsSource = _settingsService.Current.PinnedApps;
    }

    private void UpdateSliderLabels()
    {
        IconSizeVal.Text = $"{Math.Round(IconSizeSlider.Value)}px";
        MagScaleVal.Text = $"{MagScaleSlider.Value:0.00}x";
        WaveBulgeVal.Text = $"{Math.Round(WaveBulgeSlider.Value)}px";
        BottomMarginVal.Text = $"{Math.Round(BottomMarginSlider.Value)}px";
        CornerRadiusVal.Text = $"{Math.Round(CornerRadiusSlider.Value)}px";
        GlassOpacityVal.Text = $"{Math.Round(GlassOpacitySlider.Value * 100)}%";
        HideDelayVal.Text = $"{HideDelaySlider.Value:0.0}s";
        HideSmoothnessVal.Text = $"{Math.Round(HideSmoothnessSlider.Value * 100)}%";
        NotchCompactWidthVal.Text = $"{Math.Round(NotchCompactWidthSlider.Value)}px";
        NotchExpandedWidthVal.Text = $"{Math.Round(NotchExpandedWidthSlider.Value)}px";
    }

    private void Option_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        ApplyAndSave();
    }

    private void TaskbarOption_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        ApplyAndSave();
        _taskbarManager.SetTaskbarHidden(_settingsService.Current.AutoHideWindowsTaskbar);
    }

    private void StartupOption_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        bool enable = StartWithWindowsChk.IsChecked == true;
        StartupService.SetStartupEnabled(enable);
        _settingsService.Current.StartWithWindows = enable;
        _settingsService.Save();
    }

    private void Slider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading) return;
        UpdateSliderLabels();
        ApplyAndSave();
        UpdatePreviewStage();
    }

    private void ApplyAndSave()
    {
        var s = _settingsService.Current;

        s.EnableBottomDock = EnableBottomDockChk.IsChecked == true;
        s.EnableTopNotch = EnableTopNotchChk.IsChecked == true;
        s.AutoHideWindowsTaskbar = AutoHideWinTaskbarChk.IsChecked == true;
        s.AutoHideInFullscreen = AutoHideFullscreenChk.IsChecked == true;
        s.DockAutoHide = DockAutoHideChk.IsChecked == true;
        s.DockHideDelaySeconds = Math.Round(HideDelaySlider.Value, 1);
        s.DockHideSmoothness = Math.Round(HideSmoothnessSlider.Value, 2);

        s.HideBatteryIndicators = HideBatteryChk.IsChecked == true;
        s.ShowDesktopStatsInDock = ShowDesktopStatsChk.IsChecked == true;

        s.BaseIconSize = Math.Round(IconSizeSlider.Value);
        s.MagnificationScale = Math.Round(MagScaleSlider.Value, 2);
        s.WaveBulgeStrength = Math.Round(WaveBulgeSlider.Value);
        s.DockBottomMargin = Math.Round(BottomMarginSlider.Value);
        s.DockCornerRadius = Math.Round(CornerRadiusSlider.Value);
        s.DockGlassOpacity = Math.Round(GlassOpacitySlider.Value, 2);

        s.UseWallpaperBlurGlass = WallpaperBlurChk.IsChecked == true;
        s.ShowStartButton = ShowStartChk.IsChecked == true;
        s.ShowSystemTrayInDock = ShowTrayChk.IsChecked == true;
        s.ShowClockInDock = ShowClockChk.IsChecked == true;
        s.ShowUnpinnedRunningApps = ShowUnpinnedChk.IsChecked == true;
        s.ShowExtraControlBar = ShowExtraBarChk.IsChecked == true;

        s.NotchAutoExpandOnTrackChange = NotchAutoExpandChk.IsChecked == true;
        s.NotchHideWhenIdle = NotchHideIdleChk.IsChecked == true;
        s.NotchCompactWidth = Math.Round(NotchCompactWidthSlider.Value);
        s.NotchExpandedWidth = Math.Round(NotchExpandedWidthSlider.Value);

        _settingsService.NotifyLiveChange();
    }

    private void AddAppBtn_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Choose Application or Shortcut to Pin",
            Filter = "Apps & Shortcuts (*.exe;*.lnk)|*.exe;*.lnk|All Files (*.*)|*.*",
            DereferenceLinks = false
        };
        if (dlg.ShowDialog(this) != true) return;

        string path = dlg.FileName;
        string name = Path.GetFileNameWithoutExtension(path);

        var entry = new PinnedAppEntry
        {
            Id = $"pin:{Guid.NewGuid():N}",
            Name = name
        };

        if (Path.GetExtension(path).Equals(".lnk", StringComparison.OrdinalIgnoreCase))
        {
            var details = ShellIconService.ResolveShortcut(path);
            entry.ShortcutPath = path;
            entry.TargetPath = details.TargetPath;
            entry.Arguments = details.Arguments;
            entry.AppUserModelId = details.AppUserModelId;
        }
        else
        {
            entry.TargetPath = path;
        }

        _settingsService.Current.PinnedApps.Add(entry);
        _settingsService.Save();
        RefreshPinnedList();
    }

    private void ReimportPinsBtn_Click(object sender, RoutedEventArgs e)
    {
        _settingsService.ReimportWindowsPinnedApps();
        RefreshPinnedList();
    }

    private void MoveUpBtn_Click(object sender, RoutedEventArgs e)
    {
        int idx = PinnedAppsList.SelectedIndex;
        var list = _settingsService.Current.PinnedApps;
        if (idx <= 0 || idx >= list.Count) return;

        (list[idx - 1], list[idx]) = (list[idx], list[idx - 1]);
        _settingsService.Save();
        RefreshPinnedList();
        PinnedAppsList.SelectedIndex = idx - 1;
    }

    private void MoveDownBtn_Click(object sender, RoutedEventArgs e)
    {
        int idx = PinnedAppsList.SelectedIndex;
        var list = _settingsService.Current.PinnedApps;
        if (idx < 0 || idx >= list.Count - 1) return;

        (list[idx + 1], list[idx]) = (list[idx], list[idx + 1]);
        _settingsService.Save();
        RefreshPinnedList();
        PinnedAppsList.SelectedIndex = idx + 1;
    }

    private void RemovePinBtn_Click(object sender, RoutedEventArgs e)
    {
        int idx = PinnedAppsList.SelectedIndex;
        var list = _settingsService.Current.PinnedApps;
        if (idx < 0 || idx >= list.Count) return;

        list.RemoveAt(idx);
        _settingsService.Save();
        RefreshPinnedList();
    }

    private void RestoreTaskbarBtn_Click(object sender, RoutedEventArgs e)
    {
        bool nextHide = !_taskbarManager.IsTaskbarHidden;
        _settingsService.Current.AutoHideWindowsTaskbar = nextHide;
        _taskbarManager.SetTaskbarHidden(nextHide);
        AutoHideWinTaskbarChk.IsChecked = nextHide;
        _settingsService.Save();
    }

    private void DoneBtn_Click(object sender, RoutedEventArgs e) => Close();
    private void QuitBtn_Click(object sender, RoutedEventArgs e) => _quitAction();

    protected override void OnClosed(EventArgs e)
    {
        _settingsService.SettingsChanged -= OnExternalSettingsChanged;
        base.OnClosed(e);
    }
}
