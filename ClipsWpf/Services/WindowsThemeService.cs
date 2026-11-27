using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;

namespace Clips.Services;

public class FluentThemePalette
{
    public Color Accent { get; init; }
    public Color AccentHover { get; init; }
    public Color HeaderBand { get; init; }
    public Color ListBand { get; init; }
    public Color CardBg { get; init; }
    public Color CardSelectedBg { get; init; }
    public Color PanelBorder { get; init; }
    public Color TrackUnfilled { get; init; }
}

public static class WindowsThemeService
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string DwmKeyPath = @"Software\Microsoft\Windows\DWM";
    private const string AppRegName = "ClipsClipboardApp";

    [StructLayout(LayoutKind.Sequential)]
    private struct AccentPolicy
    {
        public int AccentState;
        public int AccentFlags;
        public uint GradientColor;
        public int AnimationId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowCompositionAttributeData
    {
        public int Attribute;
        public IntPtr Data;
        public int SizeOfData;
    }

    [DllImport("user32.dll")]
    private static extern int SetWindowCompositionAttribute(IntPtr hwnd, ref WindowCompositionAttributeData data);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    public static Color GetWindowsAccentColor()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(DwmKeyPath);
            if (key != null)
            {
                object? valObj = key.GetValue("AccentColor");
                if (valObj is int intVal)
                {
                    uint u = unchecked((uint)intVal);
                    byte r = (byte)(u & 0xFF);
                    byte g = (byte)((u >> 8) & 0xFF);
                    byte b = (byte)((u >> 16) & 0xFF);
                    return Color.FromRgb(r, g, b);
                }
            }
        }
        catch
        {
        }
        return Color.FromRgb(139, 92, 246); // Violeta Fluent padrão
    }

    private static Color Mix(Color a, Color b, double ratio)
    {
        byte r = (byte)Math.Clamp(Math.Round(a.R * (1 - ratio) + b.R * ratio), 0, 255);
        byte g = (byte)Math.Clamp(Math.Round(a.G * (1 - ratio) + b.G * ratio), 0, 255);
        byte bl = (byte)Math.Clamp(Math.Round(a.B * (1 - ratio) + b.B * ratio), 0, 255);
        return Color.FromRgb(r, g, bl);
    }

    public static FluentThemePalette BuildPalette(Color systemAccent, bool transparentGlass = true)
    {
        double lum = 0.299 * systemAccent.R + 0.587 * systemAccent.G + 0.114 * systemAccent.B;
        Color accent = lum < 95 ? Mix(systemAccent, Colors.White, 0.28) : systemAccent;
        Color accentHover = Mix(accent, Colors.White, 0.22);

        Color headerBase = Mix(Color.FromRgb(22, 20, 32), accent, 0.30);
        Color listBase = Mix(Color.FromRgb(16, 15, 22), accent, 0.08);
        Color cardBase = Mix(Color.FromRgb(28, 26, 38), accent, 0.08);
        Color cardSelectedBase = Mix(Color.FromRgb(34, 30, 50), accent, 0.26);
        Color borderBase = Mix(Color.FromRgb(75, 72, 94), accent, 0.32);

        byte headerAlpha = transparentGlass ? (byte)204 : (byte)252;
        byte listAlpha = transparentGlass ? (byte)216 : (byte)253;
        byte borderAlpha = transparentGlass ? (byte)165 : (byte)230;

        return new FluentThemePalette
        {
            Accent = accent,
            AccentHover = accentHover,
            HeaderBand = Color.FromArgb(headerAlpha, headerBase.R, headerBase.G, headerBase.B),
            ListBand = Color.FromArgb(listAlpha, listBase.R, listBase.G, listBase.B),
            CardBg = Color.FromArgb(transparentGlass ? (byte)118 : (byte)220, cardBase.R, cardBase.G, cardBase.B),
            CardSelectedBg = Color.FromArgb(transparentGlass ? (byte)176 : (byte)242, cardSelectedBase.R, cardSelectedBase.G, cardSelectedBase.B),
            PanelBorder = Color.FromArgb(borderAlpha, borderBase.R, borderBase.G, borderBase.B),
            TrackUnfilled = Color.FromArgb(135, 165, 160, 190),
        };
    }

    public static void SetAcrylicBlur(Window window, bool enabled)
    {
        try
        {
            var helper = new WindowInteropHelper(window);
            IntPtr hwnd = helper.Handle;
            if (hwnd == IntPtr.Zero) return;

            int dark = 1;
            DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int));

            int squareCorners = 1; // DWMWCP_DONOTROUND (cantos retos estilo Mixers)
            DwmSetWindowAttribute(hwnd, 33, ref squareCorners, sizeof(int));

            var accent = new AccentPolicy
            {
                AccentState = enabled ? 4 : 0, // ACCENT_ENABLE_ACRYLICBLURBEHIND
                AccentFlags = 2,
                GradientColor = enabled ? 0x01101018u : 0x00000000u
            };
            int size = Marshal.SizeOf(accent);
            IntPtr ptr = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(accent, ptr, false);
                var data = new WindowCompositionAttributeData
                {
                    Attribute = 19, // WCA_ACCENT_POLICY
                    SizeOfData = size,
                    Data = ptr
                };
                SetWindowCompositionAttribute(hwnd, ref data);
            }
            finally
            {
                Marshal.FreeHGlobal(ptr);
            }
        }
        catch
        {
        }
    }

    public static bool IsOurProcessForeground()
    {
        try
        {
            IntPtr fg = GetForegroundWindow();
            if (fg == IntPtr.Zero) return false;
            GetWindowThreadProcessId(fg, out uint pid);
            return pid == (uint)Environment.ProcessId;
        }
        catch
        {
            return true;
        }
    }

    public static bool IsAutostartEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, false);
            return key?.GetValue(AppRegName) != null;
        }
        catch
        {
            return false;
        }
    }

    public static bool SetAutostart(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, true);
            if (key == null) return false;
            if (enabled)
            {
                string exePath = Process.GetCurrentProcess().MainModule?.FileName ?? Environment.ProcessPath ?? "";
                if (string.IsNullOrEmpty(exePath)) return false;
                key.SetValue(AppRegName, $"\"{exePath}\" --minimized");
            }
            else
            {
                key.DeleteValue(AppRegName, false);
            }
            return true;
        }
        catch
        {
            return false;
        }
    }
}
