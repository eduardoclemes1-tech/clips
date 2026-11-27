using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using Clips.Models;

namespace Clips.Services;

/// <summary>
/// Escuta eventos nativos do Windows (WM_CLIPBOARDUPDATE via AddClipboardFormatListener)
/// com 0% de uso de CPU em segundo plano, identifica o aplicativo de origem,
/// respeita flags de privacidade de gerenciadores de senha e faz colagem automática.
/// </summary>
public sealed class ClipboardService : IDisposable
{
    private const int WmClipboardUpdate = 0x031D;
    private const uint ProcessQueryLimitedInformation = 0x1000;

    private const uint InputKeyboard = 1;
    private const uint KeyEventFKeyUp = 0x0002;
    private const ushort VkControl = 0x11;
    private const ushort VkV = 0x56;

    // Formatos oficiais do Windows 10/11 que gerenciadores de senha usam para bloquear histórico
    private const string FormatExcludeFromMonitor = "ExcludeClipboardContentFromMonitorProcessing";
    private const string FormatCanIncludeInHistory = "CanIncludeInClipboardHistory";

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool AddClipboardFormatListener(IntPtr hwnd);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RemoveClipboardFormatListener(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, uint dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageName(IntPtr hProcess, int dwFlags, StringBuilder lpExeName, ref int lpdwSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public InputUnion u;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
        [FieldOffset(0)] public HARDWAREINPUT hi;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HARDWAREINPUT
    {
        public uint uMsg;
        public ushort wParamL;
        public ushort wParamH;
    }

    private readonly SettingsService _settings;
    private readonly StorageService _storage;
    private HwndSource? _source;
    private IntPtr _hwnd;
    private IntPtr _previousForegroundWindow;
    private DateTime _suppressUntilUtc = DateTime.MinValue;
    private string _lastCapturedHash = "";
    private DateTime _lastCapturedUtc = DateTime.MinValue;

    public event Action<ClipItem>? ClipCaptured;

    public ClipboardService(SettingsService settings, StorageService storage)
    {
        _settings = settings;
        _storage = storage;
    }

    public void Attach(Window window)
    {
        var helper = new WindowInteropHelper(window);
        _hwnd = helper.EnsureHandle();
        _source = HwndSource.FromHwnd(_hwnd);
        _source?.AddHook(WndProc);
        AddClipboardFormatListener(_hwnd);
    }

    public void CapturePreviousForegroundWindow()
    {
        IntPtr fg = GetForegroundWindow();
        if (fg == IntPtr.Zero) return;

        GetWindowThreadProcessId(fg, out uint pid);
        if (pid != (uint)Environment.ProcessId)
        {
            _previousForegroundWindow = fg;
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmClipboardUpdate)
        {
            OnClipboardUpdated();
        }
        return IntPtr.Zero;
    }

    private void OnClipboardUpdated()
    {
        if (_settings.Settings.CapturePaused) return;
        if (DateTime.UtcNow < _suppressUntilUtc) return;

        var (appName, exePath, processName) = GetForegroundAppInfo();

        if (_settings.Settings.IgnorePasswordManagers && IsAppIgnored(processName, appName))
            return;

        // Pequena tentativa segura: às vezes o app de origem ainda está soltando o lock do clipboard
        for (int attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                if (_settings.Settings.IgnorePasswordManagers && HasSensitiveClipboardMarker())
                    return;

                if (System.Windows.Clipboard.ContainsText())
                {
                    string rawText = System.Windows.Clipboard.GetText();
                    if (string.IsNullOrWhiteSpace(rawText)) return;

                    string hash = ComputeSha256("TXT:" + rawText);
                    if (IsRapidDuplicate(hash)) return;

                    var (clipType, colorHex) = TextTransformService.ClassifyText(rawText);
                    var item = new ClipItem
                    {
                        Type = clipType,
                        Content = rawText,
                        PreviewText = TextTransformService.BuildPreview(rawText),
                        ColorHex = colorHex,
                        ContentHash = hash,
                        SourceAppName = appName,
                        SourceExePath = exePath,
                        CreatedAtUtc = DateTime.UtcNow,
                        LastUsedAtUtc = DateTime.UtcNow
                    };

                    var saved = _storage.UpsertClip(item, _settings.Settings.MaxHistoryItems);
                    ClipCaptured?.Invoke(saved);
                    return;
                }

                if (_settings.Settings.CaptureImages && System.Windows.Clipboard.ContainsImage())
                {
                    BitmapSource? bmp = System.Windows.Clipboard.GetImage();
                    if (bmp == null) return;

                    byte[] pngBytes = EncodePng(bmp);
                    if (pngBytes.Length == 0) return;

                    string hash = ComputeSha256(pngBytes);
                    if (IsRapidDuplicate(hash)) return;

                    string fileName = $"{hash[..24]}.png";
                    string fullPath = Path.Combine(_storage.ImagesDir, fileName);
                    if (!File.Exists(fullPath))
                    {
                        File.WriteAllBytes(fullPath, pngBytes);
                    }

                    var item = new ClipItem
                    {
                        Type = ClipType.Image,
                        Content = "",
                        PreviewText = $"Imagem {bmp.PixelWidth}×{bmp.PixelHeight}",
                        ImagePath = fullPath,
                        ImageWidth = bmp.PixelWidth,
                        ImageHeight = bmp.PixelHeight,
                        ContentHash = hash,
                        SourceAppName = appName,
                        SourceExePath = exePath,
                        CreatedAtUtc = DateTime.UtcNow,
                        LastUsedAtUtc = DateTime.UtcNow
                    };

                    var saved = _storage.UpsertClip(item, _settings.Settings.MaxHistoryItems);
                    ClipCaptured?.Invoke(saved);
                    return;
                }

                return;
            }
            catch (COMException)
            {
                System.Threading.Thread.Sleep(25);
            }
            catch (Exception ex)
            {
                App.LogError("ClipboardService.OnClipboardUpdated", ex);
                return;
            }
        }
    }

    public bool CopyItemToClipboard(ClipItem item, bool plainText = false, string? customTextOverride = null)
    {
        _suppressUntilUtc = DateTime.UtcNow.AddMilliseconds(700);

        for (int attempt = 0; attempt < 4; attempt++)
        {
            try
            {
                if (customTextOverride != null)
                {
                    System.Windows.Clipboard.SetText(customTextOverride);
                    return true;
                }

                if (item.Type == ClipType.Image && !string.IsNullOrEmpty(item.ImagePath) && File.Exists(item.ImagePath))
                {
                    var bmp = new BitmapImage();
                    bmp.BeginInit();
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.UriSource = new Uri(item.ImagePath, UriKind.Absolute);
                    bmp.EndInit();
                    bmp.Freeze();
                    System.Windows.Clipboard.SetImage(bmp);
                    _storage.TouchUsed(item.Id);
                    return true;
                }

                string textToSet = plainText
                    ? TextTransformService.ToPlainTrimmed(item.Content)
                    : item.Content;

                System.Windows.Clipboard.SetText(textToSet);
                _storage.TouchUsed(item.Id);
                return true;
            }
            catch (COMException)
            {
                System.Threading.Thread.Sleep(25);
            }
            catch (Exception ex)
            {
                App.LogError("ClipboardService.CopyItemToClipboard", ex);
                return false;
            }
        }

        return false;
    }

    public async Task RestoreFocusAndPasteAsync()
    {
        IntPtr target = _previousForegroundWindow;
        if (target != IntPtr.Zero)
        {
            SetForegroundWindow(target);
        }

        await Task.Delay(75);
        SendCtrlV();
    }

    private static void SendCtrlV()
    {
        var inputs = new INPUT[4];

        inputs[0] = new INPUT
        {
            type = InputKeyboard,
            u = new InputUnion { ki = new KEYBDINPUT { wVk = VkControl, dwFlags = 0 } }
        };
        inputs[1] = new INPUT
        {
            type = InputKeyboard,
            u = new InputUnion { ki = new KEYBDINPUT { wVk = VkV, dwFlags = 0 } }
        };
        inputs[2] = new INPUT
        {
            type = InputKeyboard,
            u = new InputUnion { ki = new KEYBDINPUT { wVk = VkV, dwFlags = KeyEventFKeyUp } }
        };
        inputs[3] = new INPUT
        {
            type = InputKeyboard,
            u = new InputUnion { ki = new KEYBDINPUT { wVk = VkControl, dwFlags = KeyEventFKeyUp } }
        };

        SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
    }

    private static bool HasSensitiveClipboardMarker()
    {
        try
        {
            if (System.Windows.Clipboard.ContainsData(FormatExcludeFromMonitor))
                return true;

            if (System.Windows.Clipboard.ContainsData(FormatCanIncludeInHistory))
            {
                object? val = System.Windows.Clipboard.GetData(FormatCanIncludeInHistory);
                if (val is MemoryStream ms && ms.Length >= 4)
                {
                    byte[] buf = ms.ToArray();
                    if (BitConverter.ToInt32(buf, 0) == 0)
                        return true;
                }
            }
        }
        catch
        {
        }
        return false;
    }

    private bool IsAppIgnored(string processName, string appName)
    {
        var ignored = _settings.Settings.IgnoredApps;
        if (ignored == null || ignored.Count == 0) return false;
        if (!string.IsNullOrEmpty(processName) && ignored.Contains(processName)) return true;
        if (!string.IsNullOrEmpty(appName) && ignored.Contains(appName)) return true;
        return false;
    }

    private bool IsRapidDuplicate(string hash)
    {
        var now = DateTime.UtcNow;
        if (hash == _lastCapturedHash && (now - _lastCapturedUtc).TotalMilliseconds < 450)
            return true;

        _lastCapturedHash = hash;
        _lastCapturedUtc = now;
        return false;
    }

    private static (string AppName, string ExePath, string ProcessName) GetForegroundAppInfo()
    {
        try
        {
            IntPtr fg = GetForegroundWindow();
            if (fg == IntPtr.Zero) return ("Windows", "", "");

            GetWindowThreadProcessId(fg, out uint pid);
            if (pid == 0 || pid == (uint)Environment.ProcessId) return ("Clips", "", "clips");

            string exePath = "";
            IntPtr hProc = OpenProcess(ProcessQueryLimitedInformation, false, pid);
            if (hProc != IntPtr.Zero)
            {
                try
                {
                    var sb = new StringBuilder(1024);
                    int size = sb.Capacity;
                    if (QueryFullProcessImageName(hProc, 0, sb, ref size))
                    {
                        exePath = sb.ToString();
                    }
                }
                finally
                {
                    CloseHandle(hProc);
                }
            }

            string procName = "";
            if (!string.IsNullOrEmpty(exePath))
            {
                procName = Path.GetFileNameWithoutExtension(exePath);
                try
                {
                    var info = FileVersionInfo.GetVersionInfo(exePath);
                    string friendly = !string.IsNullOrWhiteSpace(info.FileDescription)
                        ? info.FileDescription.Trim()
                        : (!string.IsNullOrWhiteSpace(info.ProductName) ? info.ProductName.Trim() : procName);
                    return (NormalizeAppName(friendly, procName), exePath, procName);
                }
                catch
                {
                    return (NormalizeAppName(procName, procName), exePath, procName);
                }
            }

            using var proc = Process.GetProcessById((int)pid);
            procName = proc.ProcessName;
            return (NormalizeAppName(procName, procName), "", procName);
        }
        catch
        {
            return ("Windows", "", "");
        }
    }

    private static string NormalizeAppName(string friendly, string fallback)
    {
        string raw = string.IsNullOrWhiteSpace(friendly) ? fallback : friendly;
        if (raw.Length > 26) raw = raw[..26].TrimEnd();
        return string.IsNullOrWhiteSpace(raw) ? "Windows" : raw;
    }

    private static byte[] EncodePng(BitmapSource bmp)
    {
        using var ms = new MemoryStream();
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bmp));
        encoder.Save(ms);
        return ms.ToArray();
    }

    public static string ComputeSha256(string text)
        => ComputeSha256(Encoding.UTF8.GetBytes(text));

    public static string ComputeSha256(byte[] data)
    {
        byte[] hash = SHA256.HashData(data);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public void Dispose()
    {
        if (_hwnd != IntPtr.Zero)
        {
            RemoveClipboardFormatListener(_hwnd);
        }
        _source?.RemoveHook(WndProc);
    }
}
