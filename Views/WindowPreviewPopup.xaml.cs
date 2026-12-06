using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using LiquidDock.Models;
using LiquidDock.Services;

namespace LiquidDock.Views;

public partial class WindowPreviewPopup : Window
{
    private sealed class RegisteredThumb
    {
        public required IntPtr SrcHwnd { get; init; }
        public required IntPtr ThumbHandle { get; init; }
        public required Border TargetSlot { get; init; }
    }

    private readonly SettingsService _settingsService;
    private readonly List<RegisteredThumb> _thumbs = new();
    private readonly DispatcherTimer _hideDelayTimer;

    private IntPtr _hwnd = IntPtr.Zero;
    private double _dpiX = 1.0;
    private double _dpiY = 1.0;
    private string _currentItemId = string.Empty;
    private double _lastAnchorCenterX;
    private double _lastAnchorTop;
    private double _lastScreenWidth;

    public bool IsPointerInside { get; private set; }
    public string CurrentItemId => _currentItemId;
    public event Action? WindowClosedByUser;

    public WindowPreviewPopup(SettingsService settingsService)
    {
        _settingsService = settingsService;
        InitializeComponent();

        _hideDelayTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(260) };
        _hideDelayTimer.Tick += (_, _) =>
        {
            _hideDelayTimer.Stop();
            if (!IsPointerInside)
            {
                HideAndCleanup();
            }
        };
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        EnsureNativeWindowStyles();
    }

    private void EnsureNativeWindowStyles()
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        if (_hwnd == IntPtr.Zero) return;

        Win32Interop.ApplyToolNoActivateStyle(_hwnd);

        // Native Windows 11 rounded corners + shadow while keeping non-layered HWND for live DWM thumbnails
        int pref = Win32Interop.DWMWCP_ROUND;
        Win32Interop.DwmSetWindowAttribute(_hwnd, Win32Interop.DWMWA_WINDOW_CORNER_PREFERENCE, ref pref, sizeof(int));

        var source = PresentationSource.FromVisual(this);
        if (source?.CompositionTarget != null)
        {
            _dpiX = source.CompositionTarget.TransformToDevice.M11;
            _dpiY = source.CompositionTarget.TransformToDevice.M22;
        }
    }

    public void ShowForItem(DockItem item, double anchorCenterXDip, double anchorTopDip, double screenWidthDip)
    {
        if (item.Windows.Count == 0)
        {
            HideAndCleanup();
            return;
        }

        _hideDelayTimer.Stop();
        _currentItemId = item.Id;
        _lastAnchorCenterX = anchorCenterXDip;
        _lastAnchorTop = anchorTopDip;
        _lastScreenWidth = screenWidthDip;

        UnregisterAllThumbs();
        CardsPanel.Children.Clear();

        ThemePalette theme = ThemeCatalog.GetById(_settingsService.Current.ThemeId);
        Color bg = theme.IsLight ? Color.FromRgb(236, 240, 246) : Color.FromRgb(22, 24, 30);
        Background = ThemePalette.FreezeBrush(bg);
        OuterBorder.BorderBrush = ThemePalette.FreezeBrush(theme.BorderMid);

        var fgBrush = ThemePalette.FreezeBrush(theme.Foreground);
        var mutedBrush = ThemePalette.FreezeBrush(theme.MutedForeground);
        var accentBrush = ThemePalette.FreezeBrush(theme.Accent);
        var cardBg = ThemePalette.FreezeBrush(theme.IsLight ? Color.FromArgb(20, 0, 0, 0) : Color.FromArgb(26, 255, 255, 255));
        var slotBg = ThemePalette.FreezeBrush(theme.IsLight ? Color.FromRgb(218, 224, 234) : Color.FromRgb(12, 14, 18));

        int maxCards = Math.Min(item.Windows.Count, 5);
        var pendingThumbLinks = new List<(IntPtr SrcHwnd, Border Slot)>();

        for (int i = 0; i < maxCards; i++)
        {
            WindowInfo win = item.Windows[i];

            var card = new Border
            {
                Width = 216,
                Margin = new Thickness(i == 0 ? 0 : 8, 0, 0, 0),
                Padding = new Thickness(8),
                CornerRadius = new CornerRadius(10),
                Background = cardBg,
                BorderBrush = win.IsFocused ? accentBrush : ThemePalette.FreezeBrush(theme.BorderBottom),
                BorderThickness = new Thickness(win.IsFocused ? 1.6 : 1.0),
                Cursor = Cursors.Hand
            };

            var stack = new StackPanel();

            // Header row: icon + title + close button
            var header = new Grid { Margin = new Thickness(0, 0, 0, 6) };
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            if (item.Icon != null)
            {
                var miniIcon = new Image
                {
                    Source = item.Icon,
                    Width = 14,
                    Height = 14,
                    Margin = new Thickness(0, 0, 6, 0),
                    VerticalAlignment = VerticalAlignment.Center
                };
                RenderOptions.SetBitmapScalingMode(miniIcon, BitmapScalingMode.HighQuality);
                Grid.SetColumn(miniIcon, 0);
                header.Children.Add(miniIcon);
            }

            var titleText = new TextBlock
            {
                Text = win.Title,
                Foreground = fgBrush,
                FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"),
                FontSize = 11.5,
                FontWeight = win.IsFocused ? FontWeights.SemiBold : FontWeights.Normal,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(titleText, 1);
            header.Children.Add(titleText);

            var closeBtn = CreateCloseButton(mutedBrush, theme.IsLight);
            IntPtr closeHandle = win.Handle;
            Border capturedCard = card;
            closeBtn.Click += (_, ev) =>
            {
                ev.Handled = true;
                WindowTrackerService.CloseWindow(closeHandle);
                RemoveCardInPlace(capturedCard, closeHandle);
                WindowClosedByUser?.Invoke();
            };
            Grid.SetColumn(closeBtn, 2);
            header.Children.Add(closeBtn);

            stack.Children.Add(header);

            // Live DWM thumbnail slot (fallback displays app icon / minimized label)
            var thumbSlot = new Border
            {
                Width = 198,
                Height = 112,
                CornerRadius = new CornerRadius(7),
                Background = slotBg,
                ClipToBounds = true
            };

            if (win.IsMinimized || win.Handle == IntPtr.Zero)
            {
                var fallback = new StackPanel
                {
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
                if (item.Icon != null)
                {
                    fallback.Children.Add(new Image
                    {
                        Source = item.Icon,
                        Width = 34,
                        Height = 34,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        Opacity = 0.85
                    });
                }
                fallback.Children.Add(new TextBlock
                {
                    Text = win.IsMinimized ? "Minimized — Click to restore" : "Click to focus",
                    Foreground = mutedBrush,
                    FontSize = 10.5,
                    Margin = new Thickness(0, 6, 0, 0),
                    HorizontalAlignment = HorizontalAlignment.Center
                });
                thumbSlot.Child = fallback;
            }
            else
            {
                pendingThumbLinks.Add((win.Handle, thumbSlot));
            }

            stack.Children.Add(thumbSlot);
            card.Child = stack;

            IntPtr focusHandle = win.Handle;
            card.MouseLeftButtonUp += (_, ev) =>
            {
                ev.Handled = true;
                Win32Interop.ForceForegroundWindow(focusHandle);
                HideAndCleanup();
            };

            card.MouseEnter += (_, _) =>
            {
                card.BorderBrush = accentBrush;
            };
            card.MouseLeave += (_, _) =>
            {
                card.BorderBrush = win.IsFocused ? accentBrush : ThemePalette.FreezeBrush(theme.BorderBottom);
            };

            CardsPanel.Children.Add(card);
        }

        if (!IsVisible)
        {
            Show();
        }
        EnsureNativeWindowStyles();

        UpdateLayout();
        double w = ActualWidth > 0 ? ActualWidth : (maxCards * 224 + 20);
        double h = ActualHeight > 0 ? ActualHeight : 168;

        Left = Math.Clamp(anchorCenterXDip - w / 2.0, 12, Math.Max(12, screenWidthDip - w - 12));
        Top = Math.Max(12, anchorTopDip - h - 10);

        // Register real hardware DWM thumbnails after layout positions are resolved
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => AttachDwmThumbnails(pendingThumbLinks));
    }

    private void AttachDwmThumbnails(List<(IntPtr SrcHwnd, Border Slot)> links)
    {
        if (!IsVisible || _hwnd == IntPtr.Zero) return;

        foreach (var (srcHwnd, slot) in links)
        {
            try
            {
                if (Win32Interop.DwmRegisterThumbnail(_hwnd, srcHwnd, out IntPtr thumbId) != 0 || thumbId == IntPtr.Zero)
                {
                    continue;
                }

                Point topLeftDip = slot.TranslatePoint(new Point(0, 0), this);
                double slotW = slot.ActualWidth > 0 ? slot.ActualWidth : 198;
                double slotH = slot.ActualHeight > 0 ? slot.ActualHeight : 112;

                int destLeft = (int)Math.Round(topLeftDip.X * _dpiX);
                int destTop = (int)Math.Round(topLeftDip.Y * _dpiY);
                int destW = (int)Math.Round(slotW * _dpiX);
                int destH = (int)Math.Round(slotH * _dpiY);

                if (Win32Interop.DwmQueryThumbnailSourceSize(thumbId, out var srcSize) == 0 && srcSize.cx > 0 && srcSize.cy > 0)
                {
                    double scale = Math.Min((double)destW / srcSize.cx, (double)destH / srcSize.cy);
                    int fitW = Math.Max(1, (int)Math.Round(srcSize.cx * scale));
                    int fitH = Math.Max(1, (int)Math.Round(srcSize.cy * scale));
                    destLeft += (destW - fitW) / 2;
                    destTop += (destH - fitH) / 2;
                    destW = fitW;
                    destH = fitH;
                }

                var props = new Win32Interop.DWM_THUMBNAIL_PROPERTIES
                {
                    dwFlags = Win32Interop.DWM_TNP_RECTDESTINATION | Win32Interop.DWM_TNP_VISIBLE | Win32Interop.DWM_TNP_OPACITY | Win32Interop.DWM_TNP_SOURCECLIENTAREAONLY,
                    rcDestination = new Win32Interop.RECT
                    {
                        Left = destLeft,
                        Top = destTop,
                        Right = destLeft + destW,
                        Bottom = destTop + destH
                    },
                    opacity = 255,
                    fVisible = true,
                    fSourceClientAreaOnly = false
                };

                Win32Interop.DwmUpdateThumbnailProperties(thumbId, ref props);
                _thumbs.Add(new RegisteredThumb { SrcHwnd = srcHwnd, ThumbHandle = thumbId, TargetSlot = slot });
            }
            catch { }
        }
    }

    private void RemoveCardInPlace(Border card, IntPtr closedHwnd)
    {
        // Unregister only the closed window's thumbnail
        for (int i = _thumbs.Count - 1; i >= 0; i--)
        {
            if (_thumbs[i].SrcHwnd == closedHwnd)
            {
                try { Win32Interop.DwmUnregisterThumbnail(_thumbs[i].ThumbHandle); } catch { }
                _thumbs.RemoveAt(i);
            }
        }

        CardsPanel.Children.Remove(card);

        if (CardsPanel.Children.Count == 0)
        {
            HideAndCleanup();
            return;
        }

        // Fix first card margin & smoothly reposition popup + remaining DWM thumbnails without closing!
        if (CardsPanel.Children[0] is Border firstCard)
        {
            firstCard.Margin = new Thickness(0);
        }

        UpdateLayout();
        double w = ActualWidth > 0 ? ActualWidth : (CardsPanel.Children.Count * 224 + 20);
        double h = ActualHeight > 0 ? ActualHeight : 168;
        Left = Math.Clamp(_lastAnchorCenterX - w / 2.0, 12, Math.Max(12, _lastScreenWidth - w - 12));
        Top = Math.Max(12, _lastAnchorTop - h - 10);

        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, RefreshRemainingThumbPositions);
    }

    private void RefreshRemainingThumbPositions()
    {
        if (!IsVisible || _hwnd == IntPtr.Zero) return;
        foreach (var t in _thumbs)
        {
            try
            {
                Point topLeftDip = t.TargetSlot.TranslatePoint(new Point(0, 0), this);
                double slotW = t.TargetSlot.ActualWidth > 0 ? t.TargetSlot.ActualWidth : 198;
                double slotH = t.TargetSlot.ActualHeight > 0 ? t.TargetSlot.ActualHeight : 112;

                int destLeft = (int)Math.Round(topLeftDip.X * _dpiX);
                int destTop = (int)Math.Round(topLeftDip.Y * _dpiY);
                int destW = (int)Math.Round(slotW * _dpiX);
                int destH = (int)Math.Round(slotH * _dpiY);

                if (Win32Interop.DwmQueryThumbnailSourceSize(t.ThumbHandle, out var srcSize) == 0 && srcSize.cx > 0 && srcSize.cy > 0)
                {
                    double scale = Math.Min((double)destW / srcSize.cx, (double)destH / srcSize.cy);
                    int fitW = Math.Max(1, (int)Math.Round(srcSize.cx * scale));
                    int fitH = Math.Max(1, (int)Math.Round(srcSize.cy * scale));
                    destLeft += (destW - fitW) / 2;
                    destTop += (destH - fitH) / 2;
                    destW = fitW;
                    destH = fitH;
                }

                var props = new Win32Interop.DWM_THUMBNAIL_PROPERTIES
                {
                    dwFlags = Win32Interop.DWM_TNP_RECTDESTINATION | Win32Interop.DWM_TNP_VISIBLE | Win32Interop.DWM_TNP_OPACITY | Win32Interop.DWM_TNP_SOURCECLIENTAREAONLY,
                    rcDestination = new Win32Interop.RECT
                    {
                        Left = destLeft,
                        Top = destTop,
                        Right = destLeft + destW,
                        Bottom = destTop + destH
                    },
                    opacity = 255,
                    fVisible = true,
                    fSourceClientAreaOnly = false
                };
                Win32Interop.DwmUpdateThumbnailProperties(t.ThumbHandle, ref props);
            }
            catch { }
        }
    }

    private static Button CreateCloseButton(Brush mutedBrush, bool isLight)
    {
        var btn = new Button
        {
            Width = 22,
            Height = 22,
            Margin = new Thickness(4, 0, 0, 0),
            Cursor = Cursors.Hand,
            ToolTip = "Close Window",
            Foreground = mutedBrush,
            Background = ThemePalette.FreezeBrush(isLight ? Color.FromArgb(14, 0, 0, 0) : Color.FromArgb(18, 255, 255, 255)),
            BorderThickness = new Thickness(0)
        };

        var tpl = new ControlTemplate(typeof(Button));
        var bdFactory = new FrameworkElementFactory(typeof(Border));
        bdFactory.Name = "CloseBd";
        bdFactory.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
        bdFactory.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background")
        {
            RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent)
        });

        var txtFactory = new FrameworkElementFactory(typeof(TextBlock));
        txtFactory.Name = "CloseTxt";
        txtFactory.SetValue(TextBlock.TextProperty, "✕");
        txtFactory.SetValue(TextBlock.FontSizeProperty, 10.0);
        txtFactory.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
        txtFactory.SetValue(TextBlock.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        txtFactory.SetValue(TextBlock.VerticalAlignmentProperty, VerticalAlignment.Center);
        txtFactory.SetBinding(TextBlock.ForegroundProperty, new System.Windows.Data.Binding("Foreground")
        {
            RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent)
        });

        bdFactory.AppendChild(txtFactory);
        tpl.VisualTree = bdFactory;

        var hoverTrigger = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hoverTrigger.Setters.Add(new Setter(Border.BackgroundProperty, ThemePalette.FreezeBrush(Color.FromRgb(232, 17, 35)), "CloseBd"));
        hoverTrigger.Setters.Add(new Setter(TextBlock.ForegroundProperty, Brushes.White, "CloseTxt"));
        tpl.Triggers.Add(hoverTrigger);

        btn.Template = tpl;
        return btn;
    }

    public void ScheduleHide()
    {
        if (!IsVisible) return;
        _hideDelayTimer.Stop();
        _hideDelayTimer.Start();
    }

    public void CancelScheduledHide()
    {
        _hideDelayTimer.Stop();
    }

    public void HideAndCleanup()
    {
        _hideDelayTimer.Stop();
        UnregisterAllThumbs();
        _currentItemId = string.Empty;
        IsPointerInside = false;
        if (IsVisible) Hide();
    }

    private void UnregisterAllThumbs()
    {
        foreach (var t in _thumbs)
        {
            try { Win32Interop.DwmUnregisterThumbnail(t.ThumbHandle); } catch { }
        }
        _thumbs.Clear();
    }

    private void Window_MouseEnter(object sender, MouseEventArgs e)
    {
        IsPointerInside = true;
        _hideDelayTimer.Stop();
    }

    private void Window_MouseLeave(object sender, MouseEventArgs e)
    {
        IsPointerInside = false;
        ScheduleHide();
    }

    protected override void OnClosed(EventArgs e)
    {
        UnregisterAllThumbs();
        base.OnClosed(e);
    }
}
