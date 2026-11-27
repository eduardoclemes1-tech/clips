using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Clips.Services;

/// <summary>
/// Extrai e mantém em cache o ícone oficial de cada aplicativo (.exe) de onde um item foi copiado.
/// </summary>
public static class IconService
{
    private const uint ShgfiIcon = 0x000000100;
    private const uint ShgfiSmallIcon = 0x000000001;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShFileInfo
    {
        public IntPtr hIcon;
        public int iIcon;
        public uint dwAttributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
        public string szTypeName;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SHGetFileInfo(
        string pszPath,
        uint dwFileAttributes,
        out ShFileInfo psfi,
        uint cbFileInfo,
        uint uFlags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    private static readonly Dictionary<string, ImageSource?> Cache = new(StringComparer.OrdinalIgnoreCase);

    public static ImageSource? GetExeIcon(string? exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath)) return null;
        if (Cache.TryGetValue(exePath, out var cached)) return cached;

        ImageSource? result = TryExtractShellIcon(exePath) ?? TryExtractAssociatedIcon(exePath);
        Cache[exePath] = result;
        return result;
    }

    private static ImageSource? TryExtractShellIcon(string exePath)
    {
        if (!File.Exists(exePath)) return null;

        try
        {
            IntPtr res = SHGetFileInfo(
                exePath,
                0,
                out ShFileInfo shfi,
                (uint)Marshal.SizeOf<ShFileInfo>(),
                ShgfiIcon | ShgfiSmallIcon);

            if (res != IntPtr.Zero && shfi.hIcon != IntPtr.Zero)
            {
                try
                {
                    return HIconToImageSource(shfi.hIcon);
                }
                finally
                {
                    DestroyIcon(shfi.hIcon);
                }
            }
        }
        catch
        {
        }

        return null;
    }

    private static ImageSource? TryExtractAssociatedIcon(string exePath)
    {
        if (!File.Exists(exePath)) return null;

        try
        {
            using Icon? icon = Icon.ExtractAssociatedIcon(exePath);
            if (icon == null) return null;
            return HIconToImageSource(icon.Handle);
        }
        catch
        {
            return null;
        }
    }

    private static ImageSource HIconToImageSource(IntPtr hIcon)
    {
        var source = Imaging.CreateBitmapSourceFromHIcon(
            hIcon,
            Int32Rect.Empty,
            BitmapSizeOptions.FromWidthAndHeight(24, 24));
        source.Freeze();
        return source;
    }
}
