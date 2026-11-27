using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Forms = System.Windows.Forms;

namespace Clips.Services;

public sealed class TrayService : IDisposable
{
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    private readonly Forms.NotifyIcon _notifyIcon;
    private readonly Forms.ToolStripMenuItem _pauseItem;
    private readonly Forms.ToolStripMenuItem _autostartItem;
    private readonly Func<bool> _isPaused;
    private readonly Func<bool> _isAutostart;
    private readonly Dictionary<bool, Icon> _iconCache = new();
    private bool? _lastPausedState;

    public TrayService(
        Action onToggle,
        Action onTogglePause,
        Action onClearHistory,
        Action onToggleAutostart,
        Func<bool> isPaused,
        Func<bool> isAutostart,
        Action onCheckUpdates,
        Action onQuit)
    {
        _isPaused = isPaused;
        _isAutostart = isAutostart;

        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Abrir / Ocultar Clips", null, (_, _) => onToggle());

        _pauseItem = new Forms.ToolStripMenuItem("Pausar captura")
        {
            Checked = isPaused()
        };
        _pauseItem.Click += (_, _) =>
        {
            onTogglePause();
            _pauseItem.Checked = _isPaused();
        };
        menu.Items.Add(_pauseItem);
        menu.Items.Add("Limpar histórico (manter fixados)", null, (_, _) => onClearHistory());
        menu.Items.Add(new Forms.ToolStripSeparator());

        _autostartItem = new Forms.ToolStripMenuItem("Iniciar com o Windows")
        {
            Checked = isAutostart()
        };
        _autostartItem.Click += (_, _) =>
        {
            onToggleAutostart();
            _autostartItem.Checked = _isAutostart();
        };
        menu.Items.Add(_autostartItem);
        menu.Items.Add("Verificar atualizações", null, (_, _) => onCheckUpdates());
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Sair", null, (_, _) => onQuit());

        menu.Opening += (_, _) =>
        {
            _pauseItem.Checked = _isPaused();
            _autostartItem.Checked = _isAutostart();
        };

        _notifyIcon = new Forms.NotifyIcon
        {
            Icon = GetOrCreateIcon(isPaused()),
            Text = "Clips — Gerenciador de Clipboard",
            ContextMenuStrip = menu,
            Visible = true
        };
        _lastPausedState = isPaused();

        _notifyIcon.MouseClick += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Left)
            {
                onToggle();
            }
        };
    }

    public void UpdateIconState(bool paused)
    {
        if (_lastPausedState == paused) return;
        _lastPausedState = paused;

        _notifyIcon.Icon = GetOrCreateIcon(paused);
        _notifyIcon.Text = paused
            ? "Clips — Captura pausada"
            : "Clips — Gerenciador de Clipboard";
    }

    public static ImageSource CreateWindowIconSource()
    {
        using var bmp = RenderIconBitmap(paused: false, size: 64);
        IntPtr hIcon = bmp.GetHicon();
        try
        {
            var src = Imaging.CreateBitmapSourceFromHIcon(
                hIcon,
                Int32Rect.Empty,
                BitmapSizeOptions.FromWidthAndHeight(64, 64));
            src.Freeze();
            return src;
        }
        finally
        {
            DestroyIcon(hIcon);
        }
    }

    private static Bitmap RenderIconBitmap(bool paused, int size)
    {
        var bmp = new Bitmap(size, size);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(System.Drawing.Color.Transparent);

        float s = size / 32f;
        var accentCol = paused
            ? System.Drawing.Color.FromArgb(235, 245, 158, 11)
            : System.Drawing.Color.FromArgb(230, 139, 92, 246);

        using var bgBrush = new SolidBrush(System.Drawing.Color.FromArgb(245, 22, 20, 34));
        using var borderPen = new System.Drawing.Pen(accentCol, 1.8f * s);
        g.FillEllipse(bgBrush, 2 * s, 2 * s, size - 4 * s, size - 4 * s);
        g.DrawEllipse(borderPen, 2 * s, 2 * s, size - 4 * s, size - 4 * s);

        // Corpo da prancheta
        using var boardPen = new System.Drawing.Pen(System.Drawing.Color.FromArgb(235, 236, 234, 248), 1.8f * s);
        g.DrawRectangle(boardPen, 9.5f * s, 9.5f * s, 13f * s, 15f * s);

        // Clipe superior
        using var clipBrush = new SolidBrush(accentCol);
        g.FillRectangle(clipBrush, 12.5f * s, 7.2f * s, 7f * s, 3.2f * s);

        // Linhas de conteúdo
        using var linePen = new System.Drawing.Pen(System.Drawing.Color.FromArgb(200, 195, 190, 225), 1.5f * s);
        g.DrawLine(linePen, 12.2f * s, 14.5f * s, 19.8f * s, 14.5f * s);
        g.DrawLine(linePen, 12.2f * s, 18.0f * s, 19.8f * s, 18.0f * s);
        g.DrawLine(linePen, 12.2f * s, 21.5f * s, 17.0f * s, 21.5f * s);

        if (paused)
        {
            using var dotBg = new SolidBrush(System.Drawing.Color.FromArgb(255, 245, 158, 11));
            using var dotRing = new System.Drawing.Pen(System.Drawing.Color.FromArgb(255, 18, 16, 26), 1.5f * s);
            g.FillEllipse(dotBg, 20f * s, 20f * s, 10f * s, 10f * s);
            g.DrawEllipse(dotRing, 20f * s, 20f * s, 10f * s, 10f * s);
        }

        return bmp;
    }

    private Icon GetOrCreateIcon(bool paused)
    {
        if (_iconCache.TryGetValue(paused, out var existing)) return existing;
        using var bmp = RenderIconBitmap(paused, 32);
        IntPtr hIcon = bmp.GetHicon();
        var ico = Icon.FromHandle(hIcon);
        _iconCache[paused] = ico;
        return ico;
    }

    public void Dispose()
    {
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        foreach (var ico in _iconCache.Values)
        {
            try { ico.Dispose(); } catch { }
        }
        _iconCache.Clear();
    }
}
