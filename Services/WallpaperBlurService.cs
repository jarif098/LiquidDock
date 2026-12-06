using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace LiquidDock.Services;

public sealed class WallpaperBlurService : IDisposable
{
    public BitmapSource? BlurredWallpaper { get; private set; }
    public event Action? WallpaperUpdated;

    private string _lastPath = string.Empty;
    private DateTime _lastWriteUtc = DateTime.MinValue;

    public WallpaperBlurService()
    {
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        RefreshWallpaper();
    }

    private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category == UserPreferenceCategory.Desktop || e.Category == UserPreferenceCategory.General)
        {
            RefreshWallpaper();
        }
    }

    public void RefreshWallpaper()
    {
        try
        {
            var sb = new StringBuilder(512);
            Win32Interop.SystemParametersInfo(Win32Interop.SPI_GETDESKWALLPAPER, (uint)sb.Capacity, sb, 0);
            string path = sb.ToString();

            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                string cached = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    @"Microsoft\Windows\Themes\TranscodedWallpaper");
                if (File.Exists(cached))
                {
                    path = cached;
                }
            }

            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                BlurredWallpaper = CreateFallbackGradient();
                WallpaperUpdated?.Invoke();
                return;
            }

            DateTime writeUtc = File.GetLastWriteTimeUtc(path);
            if (string.Equals(_lastPath, path, StringComparison.OrdinalIgnoreCase) &&
                writeUtc == _lastWriteUtc &&
                BlurredWallpaper != null)
            {
                return;
            }

            _lastPath = path;
            _lastWriteUtc = writeUtc;
            BlurredWallpaper = BuildBlurredWallpaper(path);
            WallpaperUpdated?.Invoke();
        }
        catch
        {
            BlurredWallpaper = CreateFallbackGradient();
        }
    }

    private static BitmapSource BuildBlurredWallpaper(string path)
    {
        const int targetW = 320;
        const int targetH = 135;

        // Decode downscaled directly via WPF WIC to avoid loading full 4K wallpaper into LOH
        var decoded = new BitmapImage();
        using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            decoded.BeginInit();
            decoded.CacheOption = BitmapCacheOption.OnLoad;
            decoded.DecodePixelWidth = targetW;
            decoded.StreamSource = fs;
            decoded.EndInit();
        }
        decoded.Freeze();

        var converted = new FormatConvertedBitmap(decoded, PixelFormats.Bgra32, null, 0);
        int srcW = converted.PixelWidth;
        int srcH = converted.PixelHeight;
        int srcStride = srcW * 4;
        byte[] srcPixels = new byte[srcStride * srcH];
        converted.CopyPixels(srcPixels, srcStride, 0);

        // Center-crop / sample into targetW x targetH
        int stride = targetW * 4;
        byte[] pixels = new byte[stride * targetH];
        double scale = Math.Max((double)targetW / srcW, (double)targetH / srcH);
        double drawW = srcW * scale;
        double drawH = srcH * scale;
        double offX = (targetW - drawW) / 2.0;
        double offY = (targetH - drawH) / 2.0;

        for (int y = 0; y < targetH; y++)
        {
            int sy = Math.Clamp((int)((y - offY) / scale), 0, srcH - 1);
            int dstRow = y * stride;
            int srcRow = sy * srcStride;
            for (int x = 0; x < targetW; x++)
            {
                int sx = Math.Clamp((int)((x - offX) / scale), 0, srcW - 1);
                int di = dstRow + x * 4;
                int si = srcRow + sx * 4;
                pixels[di] = srcPixels[si];
                pixels[di + 1] = srcPixels[si + 1];
                pixels[di + 2] = srcPixels[si + 2];
                pixels[di + 3] = 255;
            }
        }

        byte[] temp = new byte[pixels.Length];
        BoxBlur(pixels, temp, targetW, targetH, stride, 8);
        BoxBlur(pixels, temp, targetW, targetH, stride, 6);

        var bs = BitmapSource.Create(targetW, targetH, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
        bs.Freeze();
        return bs;
    }

    private static void BoxBlur(byte[] src, byte[] tmp, int width, int height, int stride, int radius)
    {
        int window = radius * 2 + 1;

        // Horizontal pass: src -> tmp
        for (int y = 0; y < height; y++)
        {
            int row = y * stride;
            int sumB = 0, sumG = 0, sumR = 0;
            for (int k = -radius; k <= radius; k++)
            {
                int xk = Math.Clamp(k, 0, width - 1);
                int idx = row + xk * 4;
                sumB += src[idx];
                sumG += src[idx + 1];
                sumR += src[idx + 2];
            }

            for (int x = 0; x < width; x++)
            {
                int outIdx = row + x * 4;
                tmp[outIdx] = (byte)(sumB / window);
                tmp[outIdx + 1] = (byte)(sumG / window);
                tmp[outIdx + 2] = (byte)(sumR / window);
                tmp[outIdx + 3] = 255;

                int xRem = Math.Clamp(x - radius, 0, width - 1);
                int xAdd = Math.Clamp(x + radius + 1, 0, width - 1);
                int idxRem = row + xRem * 4;
                int idxAdd = row + xAdd * 4;

                sumB += src[idxAdd] - src[idxRem];
                sumG += src[idxAdd + 1] - src[idxRem + 1];
                sumR += src[idxAdd + 2] - src[idxRem + 2];
            }
        }

        // Vertical pass: tmp -> src
        for (int x = 0; x < width; x++)
        {
            int col = x * 4;
            int sumB = 0, sumG = 0, sumR = 0;
            for (int k = -radius; k <= radius; k++)
            {
                int yk = Math.Clamp(k, 0, height - 1);
                int idx = yk * stride + col;
                sumB += tmp[idx];
                sumG += tmp[idx + 1];
                sumR += tmp[idx + 2];
            }

            for (int y = 0; y < height; y++)
            {
                int outIdx = y * stride + col;
                src[outIdx] = (byte)(sumB / window);
                src[outIdx + 1] = (byte)(sumG / window);
                src[outIdx + 2] = (byte)(sumR / window);
                src[outIdx + 3] = 255;

                int yRem = Math.Clamp(y - radius, 0, height - 1);
                int yAdd = Math.Clamp(y + radius + 1, 0, height - 1);
                int idxRem = yRem * stride + col;
                int idxAdd = yAdd * stride + col;

                sumB += tmp[idxAdd] - tmp[idxRem];
                sumG += tmp[idxAdd + 1] - tmp[idxRem + 1];
                sumR += tmp[idxAdd + 2] - tmp[idxRem + 2];
            }
        }
    }

    private static BitmapSource CreateFallbackGradient()
    {
        const int w = 64, h = 32;
        byte[] buf = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                int i = (y * w + x) * 4;
                buf[i] = (byte)(75 + x);
                buf[i + 1] = (byte)(50 + y);
                buf[i + 2] = 32;
                buf[i + 3] = 255;
            }
        }
        var bs = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, buf, w * 4);
        bs.Freeze();
        return bs;
    }

    public void Dispose()
    {
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
    }
}
