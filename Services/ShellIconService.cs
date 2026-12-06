using System;
using System.Collections.Concurrent;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace LiquidDock.Services;

public sealed class ShellIconService
{
    private readonly ConcurrentDictionary<string, ImageSource?> _iconCache = new(StringComparer.OrdinalIgnoreCase);

    public record ShortcutDetails(string TargetPath, string Arguments, string AppUserModelId, string IconLocation);

    [ComImport]
    [Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLink { }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cchMaxPath, IntPtr pfd, uint fFlags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cchMaxName);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cchMaxPath);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cchMaxPath);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out short pwHotkey);
        void SetHotkey(short wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cchIconPath, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
        void Resolve(IntPtr hwnd, uint fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99")]
    private interface IPropertyStore
    {
        void GetCount(out uint cProps);
        void GetAt(uint iProp, out PROPERTYKEY pkey);
        void GetValue(ref PROPERTYKEY key, out PROPVARIANT pv);
        void SetValue(ref PROPERTYKEY key, ref PROPVARIANT pv);
        void Commit();
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct PROPERTYKEY
    {
        public Guid fmtid;
        public uint pid;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct PROPVARIANT
    {
        [FieldOffset(0)] public ushort vt;
        [FieldOffset(8)] public IntPtr ptrVal;
    }

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PROPVARIANT pvar);

    private static readonly PROPERTYKEY PKEY_AppUserModel_ID = new()
    {
        fmtid = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"),
        pid = 5
    };

    public static ShortcutDetails ResolveShortcut(string lnkPath)
    {
        string target = string.Empty;
        string args = string.Empty;
        string aumid = string.Empty;
        string iconLoc = string.Empty;

        try
        {
            var link = (IShellLinkW)new ShellLink();
            ((IPersistFile)link).Load(lnkPath, 0);

            var sbTarget = new StringBuilder(1024);
            link.GetPath(sbTarget, sbTarget.Capacity, IntPtr.Zero, 0);
            target = Environment.ExpandEnvironmentVariables(sbTarget.ToString());

            var sbArgs = new StringBuilder(1024);
            link.GetArguments(sbArgs, sbArgs.Capacity);
            args = sbArgs.ToString();

            var sbIcon = new StringBuilder(1024);
            link.GetIconLocation(sbIcon, sbIcon.Capacity, out _);
            iconLoc = Environment.ExpandEnvironmentVariables(sbIcon.ToString());

            if (link is IPropertyStore propStore)
            {
                PROPERTYKEY key = PKEY_AppUserModel_ID;
                propStore.GetValue(ref key, out PROPVARIANT pv);
                try
                {
                    if (pv.vt == 31 && pv.ptrVal != IntPtr.Zero) // VT_LPWSTR
                    {
                        aumid = Marshal.PtrToStringUni(pv.ptrVal) ?? string.Empty;
                    }
                }
                finally
                {
                    PropVariantClear(ref pv);
                }
            }
        }
        catch
        {
            // Shortcut might be UWP shell link or partial
        }

        return new ShortcutDetails(target, args, aumid, iconLoc);
    }

    public ImageSource? GetIcon(string? shortcutPath, string? targetPath, string? aumid = null, int desiredSize = 96)
    {
        string cacheKey = $"{shortcutPath}|{targetPath}|{aumid}|{desiredSize}";
        if (_iconCache.TryGetValue(cacheKey, out ImageSource? cached))
        {
            return cached;
        }

        ImageSource? result = null;

        // 1. Try shortcut itself via IShellItemImageFactory (gets exact custom/UWP/Explorer icons!)
        if (!string.IsNullOrWhiteSpace(shortcutPath) && File.Exists(shortcutPath))
        {
            result = ExtractViaShellItem(shortcutPath, desiredSize);
        }

        // 2. Try UWP AppsFolder AUMID if available
        if (result == null && !string.IsNullOrWhiteSpace(aumid))
        {
            result = ExtractViaShellItem($@"shell:AppsFolder\{aumid}", desiredSize);
        }

        // 3. Try target executable or folder path
        if (result == null && !string.IsNullOrWhiteSpace(targetPath))
        {
            string expanded = Environment.ExpandEnvironmentVariables(targetPath);
            if (File.Exists(expanded) || Directory.Exists(expanded))
            {
                result = ExtractViaShellItem(expanded, desiredSize) ?? ExtractViaSHGetFileInfo(expanded);
            }
        }

        // 4. Fallback to SHGetFileInfo on shortcut
        if (result == null && !string.IsNullOrWhiteSpace(shortcutPath) && File.Exists(shortcutPath))
        {
            result = ExtractViaSHGetFileInfo(shortcutPath);
        }

        if (result != null && result.CanFreeze)
        {
            result.Freeze();
        }

        _iconCache[cacheKey] = result;
        return result;
    }

    public ImageSource? GetFileIcon(string path, int desiredSize = 64)
    {
        return GetIcon(null, path, null, desiredSize);
    }

    public ImageSource? GetWindowIcon(IntPtr hWnd)
    {
        if (hWnd == IntPtr.Zero) return null;

        string key = $"hwnd:{hWnd.ToInt64()}";
        if (_iconCache.TryGetValue(key, out ImageSource? cached) && cached != null)
        {
            return cached;
        }

        IntPtr hIcon = IntPtr.Zero;
        try
        {
            if (Win32Interop.SendMessageTimeout(hWnd, Win32Interop.WM_GETICON, new IntPtr(Win32Interop.ICON_BIG), IntPtr.Zero, Win32Interop.SMTO_ABORTIFHUNG, 100, out IntPtr res) != IntPtr.Zero)
                hIcon = res;

            if (hIcon == IntPtr.Zero && Win32Interop.SendMessageTimeout(hWnd, Win32Interop.WM_GETICON, new IntPtr(Win32Interop.ICON_SMALL2), IntPtr.Zero, Win32Interop.SMTO_ABORTIFHUNG, 100, out res) != IntPtr.Zero)
                hIcon = res;

            if (hIcon == IntPtr.Zero)
                hIcon = Win32Interop.GetClassLongPtr(hWnd, Win32Interop.GCLP_HICON);

            if (hIcon == IntPtr.Zero)
                hIcon = Win32Interop.GetClassLongPtr(hWnd, Win32Interop.GCLP_HICONSM);

            if (hIcon != IntPtr.Zero)
            {
                var src = Imaging.CreateBitmapSourceFromHIcon(hIcon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                src.Freeze();
                _iconCache[key] = src;
                return src;
            }
        }
        catch { }

        return null;
    }

    private static ImageSource? ExtractViaShellItem(string parsingPath, int size)
    {
        IntPtr hBitmap = IntPtr.Zero;
        try
        {
            Guid iid = typeof(Win32Interop.IShellItemImageFactory).GUID;
            Win32Interop.SHCreateItemFromParsingName(parsingPath, IntPtr.Zero, iid, out Win32Interop.IShellItemImageFactory factory);
            if (factory == null) return null;

            var sz = new Win32Interop.SIZE { cx = size, cy = size };
            int hr = factory.GetImage(
                sz,
                Win32Interop.SIIGBF.SIIGBF_BIGGERSIZEOK | Win32Interop.SIIGBF.SIIGBF_ICONONLY,
                out hBitmap);

            if (hr != 0 || hBitmap == IntPtr.Zero)
            {
                hr = factory.GetImage(sz, Win32Interop.SIIGBF.SIIGBF_RESIZETOFIT, out hBitmap);
            }

            if (hr == 0 && hBitmap != IntPtr.Zero)
            {
                return HBitmapToBitmapSource(hBitmap);
            }
        }
        catch
        {
            // Fall through to SHGetFileInfo
        }
        finally
        {
            if (hBitmap != IntPtr.Zero)
            {
                Win32Interop.DeleteObject(hBitmap);
            }
        }
        return null;
    }

    [DllImport("gdi32.dll")]
    private static extern int GetObject(IntPtr hgdiobj, int cbBuffer, out BITMAP lpvObject);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern int GetDIBits(
        IntPtr hdc,
        IntPtr hbmp,
        uint uStartScan,
        uint cScanLines,
        [Out] byte[]? lpvBits,
        ref BITMAPINFO lpbi,
        uint uUsage);

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAP
    {
        public int bmType;
        public int bmWidth;
        public int bmHeight;
        public int bmWidthBytes;
        public ushort bmPlanes;
        public ushort bmBitsPixel;
        public IntPtr bmBits;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFO
    {
        public BITMAPINFOHEADER bmiHeader;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 4)]
        public uint[] bmiColors;
    }

    private static BitmapSource? HBitmapToBitmapSource(IntPtr hBitmap)
    {
        try
        {
            if (GetObject(hBitmap, Marshal.SizeOf<BITMAP>(), out BITMAP bm) == 0 || bm.bmWidth <= 0 || bm.bmHeight <= 0)
            {
                return null;
            }

            int width = bm.bmWidth;
            int height = Math.Abs(bm.bmHeight);
            int stride = width * 4;
            byte[] buffer = new byte[stride * height];

            var bi = new BITMAPINFO
            {
                bmiHeader = new BITMAPINFOHEADER
                {
                    biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                    biWidth = width,
                    biHeight = -height, // Top-down DIB
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = 0 // BI_RGB
                },
                bmiColors = new uint[4]
            };

            IntPtr hdc = CreateCompatibleDC(IntPtr.Zero);
            try
            {
                int lines = GetDIBits(hdc, hBitmap, 0, (uint)height, buffer, ref bi, 0);
                if (lines == 0) return null;
            }
            finally
            {
                DeleteDC(hdc);
            }

            bool hasAlpha = false;
            for (int i = 3; i < buffer.Length; i += 4)
            {
                if (buffer[i] != 0)
                {
                    hasAlpha = true;
                    break;
                }
            }

            if (!hasAlpha)
            {
                for (int i = 3; i < buffer.Length; i += 4)
                {
                    if (buffer[i - 1] != 0 || buffer[i - 2] != 0 || buffer[i - 3] != 0)
                    {
                        buffer[i] = 255;
                    }
                }
            }

            // IShellItemImageFactory produces premultiplied BGRA (Pbgra32)
            var bs = BitmapSource.Create(
                width,
                height,
                96,
                96,
                PixelFormats.Pbgra32,
                null,
                buffer,
                stride);
            bs.Freeze();
            return bs;
        }
        catch
        {
            return null;
        }
    }

    private static ImageSource? ExtractViaSHGetFileInfo(string path)
    {
        var shfi = new Win32Interop.SHFILEINFO();
        IntPtr res = Win32Interop.SHGetFileInfo(
            path,
            0,
            ref shfi,
            (uint)Marshal.SizeOf(shfi),
            Win32Interop.SHGFI_ICON | Win32Interop.SHGFI_LARGEICON);

        if (res != IntPtr.Zero && shfi.hIcon != IntPtr.Zero)
        {
            try
            {
                var src = Imaging.CreateBitmapSourceFromHIcon(
                    shfi.hIcon,
                    Int32Rect.Empty,
                    BitmapSizeOptions.FromEmptyOptions());
                src.Freeze();
                return src;
            }
            catch
            {
                return null;
            }
            finally
            {
                Win32Interop.DestroyIcon(shfi.hIcon);
            }
        }

        return null;
    }
}
