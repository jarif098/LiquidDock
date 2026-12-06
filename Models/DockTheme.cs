using System;
using System.Collections.Generic;
using System.Windows.Media;

namespace LiquidDock.Models;

public enum DockDesignStyle
{
    LiquidWave,
    MacClassicPill,
    FloatingSplit,
    EdgeNeonBar,
    MinimalCapsule
}

public enum NotchDesignStyle
{
    DynamicNotch,
    FloatingIsland,
    NeonNotch
}

public enum PerformanceMode
{
    Smooth120Hz,
    Balanced60Hz,
    LowPowerLite
}

public sealed class ThemePalette
{
    public required string Id { get; init; }
    public required string DisplayName { get; init; }
    public required string Subtitle { get; init; }
    public bool IsLight { get; init; }

    public Color GlassTop { get; init; }
    public Color GlassBottom { get; init; }
    public double DefaultOpacity { get; init; } = 0.44;

    public Color BorderTop { get; init; }
    public Color BorderMid { get; init; }
    public Color BorderBottom { get; init; }

    public Color Accent { get; init; }
    public Color AccentSoft { get; init; }
    public Color Foreground { get; init; }
    public Color MutedForeground { get; init; }

    public Color ActiveIndicator { get; init; }
    public Color InactiveIndicator { get; init; }

    public Color NotchBackground { get; init; }
    public Color NotchBorder { get; init; }

    public Color FlyoutBackground { get; init; }

    public Color PreviewSwatchA { get; init; }
    public Color PreviewSwatchB { get; init; }

    public static SolidColorBrush FreezeBrush(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }
}

public static class ThemeCatalog
{
    public static IReadOnlyList<ThemePalette> All { get; } = new[]
    {
        new ThemePalette
        {
            Id = "apple-clear-glass",
            DisplayName = "Apple Clear Glass",
            Subtitle = "Crystal translucent macOS glass with fine specular rim",
            GlassTop = Color.FromRgb(26, 36, 50),
            GlassBottom = Color.FromRgb(16, 22, 32),
            DefaultOpacity = 0.38,
            BorderTop = Color.FromArgb(148, 255, 255, 255),
            BorderMid = Color.FromArgb(56, 255, 255, 255),
            BorderBottom = Color.FromArgb(68, 255, 255, 255),
            Accent = Color.FromRgb(10, 132, 255),
            AccentSoft = Color.FromArgb(72, 10, 132, 255),
            Foreground = Color.FromRgb(250, 252, 255),
            MutedForeground = Color.FromRgb(205, 218, 235),
            ActiveIndicator = Colors.White,
            InactiveIndicator = Color.FromRgb(210, 224, 240),
            NotchBackground = Color.FromArgb(244, 9, 11, 15),
            NotchBorder = Color.FromArgb(52, 255, 255, 255),
            FlyoutBackground = Color.FromArgb(242, 18, 21, 28),
            PreviewSwatchA = Color.FromRgb(54, 78, 106),
            PreviewSwatchB = Color.FromRgb(20, 28, 42)
        },
        new ThemePalette
        {
            Id = "apple-sequoia-dark",
            DisplayName = "macOS Sequoia Dark",
            Subtitle = "Clean frosted dark Apple dock with soft silver edge",
            GlassTop = Color.FromRgb(24, 26, 32),
            GlassBottom = Color.FromRgb(16, 18, 23),
            DefaultOpacity = 0.58,
            BorderTop = Color.FromArgb(118, 255, 255, 255),
            BorderMid = Color.FromArgb(44, 255, 255, 255),
            BorderBottom = Color.FromArgb(40, 255, 255, 255),
            Accent = Color.FromRgb(10, 132, 255),
            AccentSoft = Color.FromArgb(72, 10, 132, 255),
            Foreground = Color.FromRgb(246, 248, 252),
            MutedForeground = Color.FromRgb(178, 186, 200),
            ActiveIndicator = Colors.White,
            InactiveIndicator = Color.FromRgb(175, 186, 202),
            NotchBackground = Color.FromArgb(246, 10, 11, 14),
            NotchBorder = Color.FromArgb(46, 255, 255, 255),
            FlyoutBackground = Color.FromArgb(245, 20, 22, 28),
            PreviewSwatchA = Color.FromRgb(34, 37, 46),
            PreviewSwatchB = Color.FromRgb(16, 18, 23)
        },
        new ThemePalette
        {
            Id = "apple-sequoia-light",
            DisplayName = "macOS Sequoia Light",
            Subtitle = "Airy translucent white Apple glass with dark icons",
            IsLight = true,
            GlassTop = Color.FromRgb(248, 250, 254),
            GlassBottom = Color.FromRgb(232, 238, 248),
            DefaultOpacity = 0.56,
            BorderTop = Color.FromArgb(215, 255, 255, 255),
            BorderMid = Color.FromArgb(128, 255, 255, 255),
            BorderBottom = Color.FromArgb(110, 195, 208, 228),
            Accent = Color.FromRgb(0, 122, 255),
            AccentSoft = Color.FromArgb(55, 0, 122, 255),
            Foreground = Color.FromRgb(20, 24, 32),
            MutedForeground = Color.FromRgb(82, 92, 108),
            ActiveIndicator = Color.FromRgb(22, 26, 34),
            InactiveIndicator = Color.FromRgb(108, 118, 134),
            NotchBackground = Color.FromArgb(244, 12, 14, 18),
            NotchBorder = Color.FromArgb(52, 255, 255, 255),
            FlyoutBackground = Color.FromArgb(244, 242, 245, 250),
            PreviewSwatchA = Color.FromRgb(252, 253, 255),
            PreviewSwatchB = Color.FromRgb(210, 222, 240)
        },
        new ThemePalette
        {
            Id = "apple-ocean-glass",
            DisplayName = "Apple Ocean Glass",
            Subtitle = "Clean translucent aqua-blue glass over wallpaper",
            GlassTop = Color.FromRgb(14, 62, 94),
            GlassBottom = Color.FromRgb(10, 40, 66),
            DefaultOpacity = 0.44,
            BorderTop = Color.FromArgb(145, 210, 242, 255),
            BorderMid = Color.FromArgb(58, 150, 215, 250),
            BorderBottom = Color.FromArgb(62, 180, 230, 255),
            Accent = Color.FromRgb(56, 189, 248),
            AccentSoft = Color.FromArgb(75, 56, 189, 248),
            Foreground = Color.FromRgb(246, 252, 255),
            MutedForeground = Color.FromRgb(190, 222, 240),
            ActiveIndicator = Colors.White,
            InactiveIndicator = Color.FromRgb(185, 222, 242),
            NotchBackground = Color.FromArgb(244, 7, 16, 26),
            NotchBorder = Color.FromArgb(68, 130, 210, 245),
            FlyoutBackground = Color.FromArgb(244, 12, 26, 40),
            PreviewSwatchA = Color.FromRgb(24, 106, 152),
            PreviewSwatchB = Color.FromRgb(10, 42, 68)
        },
        new ThemePalette
        {
            Id = "apple-midnight",
            DisplayName = "macOS Midnight Ink",
            Subtitle = "Deep minimal obsidian glass with pure white accents",
            GlassTop = Color.FromRgb(12, 13, 17),
            GlassBottom = Color.FromRgb(6, 7, 10),
            DefaultOpacity = 0.76,
            BorderTop = Color.FromArgb(95, 255, 255, 255),
            BorderMid = Color.FromArgb(34, 255, 255, 255),
            BorderBottom = Color.FromArgb(28, 255, 255, 255),
            Accent = Color.FromRgb(255, 255, 255),
            AccentSoft = Color.FromArgb(58, 255, 255, 255),
            Foreground = Color.FromRgb(248, 250, 252),
            MutedForeground = Color.FromRgb(156, 164, 176),
            ActiveIndicator = Colors.White,
            InactiveIndicator = Color.FromRgb(148, 156, 170),
            NotchBackground = Color.FromArgb(250, 4, 5, 7),
            NotchBorder = Color.FromArgb(42, 255, 255, 255),
            FlyoutBackground = Color.FromArgb(248, 10, 11, 15),
            PreviewSwatchA = Color.FromRgb(24, 26, 32),
            PreviewSwatchB = Color.FromRgb(5, 6, 8)
        },
        new ThemePalette
        {
            Id = "apple-graphite",
            DisplayName = "Apple Graphite",
            Subtitle = "Neutral smoked studio glass with calm contrast",
            GlassTop = Color.FromRgb(42, 44, 50),
            GlassBottom = Color.FromRgb(30, 32, 37),
            DefaultOpacity = 0.62,
            BorderTop = Color.FromArgb(115, 255, 255, 255),
            BorderMid = Color.FromArgb(44, 255, 255, 255),
            BorderBottom = Color.FromArgb(38, 255, 255, 255),
            Accent = Color.FromRgb(148, 163, 184),
            AccentSoft = Color.FromArgb(72, 148, 163, 184),
            Foreground = Color.FromRgb(244, 246, 250),
            MutedForeground = Color.FromRgb(178, 184, 194),
            ActiveIndicator = Colors.White,
            InactiveIndicator = Color.FromRgb(176, 182, 194),
            NotchBackground = Color.FromArgb(246, 22, 23, 27),
            NotchBorder = Color.FromArgb(50, 255, 255, 255),
            FlyoutBackground = Color.FromArgb(246, 30, 32, 37),
            PreviewSwatchA = Color.FromRgb(64, 67, 76),
            PreviewSwatchB = Color.FromRgb(30, 32, 37)
        },
        new ThemePalette
        {
            Id = "apple-aurora",
            DisplayName = "macOS Aurora Teal",
            Subtitle = "Subtle translucent deep sea-glass tint",
            GlassTop = Color.FromRgb(14, 48, 52),
            GlassBottom = Color.FromRgb(10, 28, 34),
            DefaultOpacity = 0.48,
            BorderTop = Color.FromArgb(135, 186, 255, 242),
            BorderMid = Color.FromArgb(52, 120, 220, 210),
            BorderBottom = Color.FromArgb(48, 150, 240, 225),
            Accent = Color.FromRgb(52, 211, 153),
            AccentSoft = Color.FromArgb(72, 52, 211, 153),
            Foreground = Color.FromRgb(242, 255, 252),
            MutedForeground = Color.FromRgb(175, 218, 212),
            ActiveIndicator = Colors.White,
            InactiveIndicator = Color.FromRgb(165, 215, 208),
            NotchBackground = Color.FromArgb(244, 8, 20, 24),
            NotchBorder = Color.FromArgb(62, 110, 225, 205),
            FlyoutBackground = Color.FromArgb(244, 12, 26, 30),
            PreviewSwatchA = Color.FromRgb(20, 82, 86),
            PreviewSwatchB = Color.FromRgb(10, 28, 34)
        },
        new ThemePalette
        {
            Id = "apple-twilight",
            DisplayName = "macOS Twilight",
            Subtitle = "Warm muted dusk-plum translucent glass",
            GlassTop = Color.FromRgb(46, 26, 42),
            GlassBottom = Color.FromRgb(26, 15, 26),
            DefaultOpacity = 0.52,
            BorderTop = Color.FromArgb(132, 255, 218, 224),
            BorderMid = Color.FromArgb(52, 232, 150, 175),
            BorderBottom = Color.FromArgb(48, 240, 180, 195),
            Accent = Color.FromRgb(244, 114, 182),
            AccentSoft = Color.FromArgb(72, 244, 114, 182),
            Foreground = Color.FromRgb(255, 246, 248),
            MutedForeground = Color.FromRgb(218, 186, 196),
            ActiveIndicator = Colors.White,
            InactiveIndicator = Color.FromRgb(215, 180, 192),
            NotchBackground = Color.FromArgb(244, 22, 12, 20),
            NotchBorder = Color.FromArgb(62, 235, 155, 185),
            FlyoutBackground = Color.FromArgb(244, 30, 18, 28),
            PreviewSwatchA = Color.FromRgb(74, 40, 68),
            PreviewSwatchB = Color.FromRgb(26, 15, 26)
        }
    };

    public static ThemePalette GetById(string? id)
    {
        if (!string.IsNullOrWhiteSpace(id))
        {
            foreach (var theme in All)
            {
                if (string.Equals(theme.Id, id, StringComparison.OrdinalIgnoreCase))
                    return theme;
            }
        }
        return All[0];
    }
}
