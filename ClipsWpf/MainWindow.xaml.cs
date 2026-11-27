using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using Clips.Controls;
using Clips.Models;
using Clips.Services;
using Forms = System.Windows.Forms;

namespace Clips;

public partial class MainWindow : Window
{
    private const double BaseWindowWidth = 392;
    private const double BaseWindowHeight = 530;

    private static readonly SolidColorBrush PrimaryTextBrush = CreateFrozenBrush(Color.FromRgb(244, 244, 248));
    private static readonly SolidColorBrush SecondaryTextBrush = CreateFrozenBrush(Color.FromRgb(208, 204, 224));
    private static readonly SolidColorBrush MutedTextBrush = CreateFrozenBrush(Color.FromRgb(142, 138, 166));
    private static readonly SolidColorBrush LinkTextBrush = CreateFrozenBrush(Color.FromRgb(147, 197, 253));
    private static readonly SolidColorBrush CodeBgBrush = CreateFrozenBrush(Color.FromArgb(110, 10, 10, 16));
    private static readonly SolidColorBrush BadgeBgBrush = CreateFrozenBrush(Color.FromArgb(34, 255, 255, 255));
    private static readonly SolidColorBrush AmberBrush = CreateFrozenBrush(Color.FromRgb(251, 191, 36));

    private static SolidColorBrush CreateFrozenBrush(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    private readonly SettingsService _settings = new();
    private readonly StorageService _storage;
    private readonly ClipboardService _clipboard;
    private readonly HotkeyService _hotkey = new();
    private readonly TrayService _tray;
    private readonly OsdWindow _osd = new();
    private FluentThemePalette _theme;

    private readonly DispatcherTimer _searchDebounceTimer;
    private readonly DispatcherTimer _settingsSaveTimer;
    private readonly Dictionary<string, BitmapImage> _thumbCache = new(StringComparer.OrdinalIgnoreCase);

    private List<ClipItem> _items = new();
    private readonly List<Border> _cardBorders = new();
    private int _selectedIndex = -1;
    private string _activeFilter = "all";
    private bool _isVisible;
    private bool _settingsOpen;
    private bool _pinnedWindow;
    private int _recordingHotkeyId;
    private UpdateInfo? _pendingUpdate;

    public MainWindow(bool startMinimized)
    {
        InitializeComponent();

        _storage = new StorageService(_settings.BaseDir);
        _clipboard = new ClipboardService(_settings, _storage);

        Icon = TrayService.CreateWindowIconSource();
        ShowInTaskbar = _settings.Settings.ShowInTaskbar;

        _theme = WindowsThemeService.BuildPalette(
            WindowsThemeService.GetWindowsAccentColor(),
            _settings.Settings.TransparentGlass);
        ApplyTheme();

        VersionBadgeText.Text = $"v{App.AppVersion}";
        StatusText.Text = $"Clips v{App.AppVersion}";
        SyncSettingsControls();

        OpacitySlider.Minimum = 0.45;
        OpacitySlider.Maximum = 1.0;
        OpacitySlider.Value = Math.Clamp(_settings.Settings.Alpha, 0.45, 1.0);
        OpacityPercentText.Text = $"{(int)Math.Round(OpacitySlider.Value * 100)}%";
        OpacitySlider.ValueChanged += OnOpacitySliderChanged;

        _tray = new TrayService(
            onToggle: () => Dispatcher.Invoke(() => ToggleFlyout(nearCursor: false)),
            onTogglePause: () => Dispatcher.Invoke(TogglePauseCapture),
            onClearHistory: () => Dispatcher.Invoke(ClearUnpinnedHistory),
            onToggleAutostart: () => Dispatcher.Invoke(ToggleAutostartFromTray),
            isPaused: () => _settings.Settings.CapturePaused,
            isAutostart: WindowsThemeService.IsAutostartEnabled,
            onCheckUpdates: () => Dispatcher.Invoke(() => _ = CheckUpdatesAsync(showUpToDateMsg: true)),
            onQuit: () => Dispatcher.Invoke(QuitApplication));

        _searchDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(55) };
        _searchDebounceTimer.Tick += (_, _) =>
        {
            _searchDebounceTimer.Stop();
            RefreshClipsList();
        };

        _settingsSaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        _settingsSaveTimer.Tick += (_, _) =>
        {
            _settingsSaveTimer.Stop();
            _settings.SaveSettings();
        };

        SourceInitialized += OnSourceInitialized;
        Deactivated += OnWindowDeactivated;
        PreviewKeyDown += OnWindowPreviewKeyDown;
        SystemEvents.UserPreferenceChanged += OnSystemPreferenceChanged;

        _clipboard.ClipCaptured += OnClipCaptured;

        // Garante HWND criado mesmo iniciando minimizado para escutar WM_CLIPBOARDUPDATE e hotkeys
        _ = new System.Windows.Interop.WindowInteropHelper(this).EnsureHandle();
        _hotkey.Attach(this);
        _clipboard.Attach(this);
        RegisterAllHotkeys();

        UpdatePauseIndicators();
        UpdateActiveFilterTabStyles();
        RefreshClipsList();

        // Verifica atualizações silenciosamente após 4s
        _ = Task.Run(async () =>
        {
            await Task.Delay(4000);
            await Dispatcher.InvokeAsync(() => _ = CheckUpdatesAsync(showUpToDateMsg: false));
        });

        if (startMinimized)
        {
            Hide();
            _isVisible = false;
        }
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        WindowsThemeService.SetAcrylicBlur(this, _settings.Settings.TransparentGlass);
    }

    private void OnSystemPreferenceChanged(object? sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.Color)
        {
            Dispatcher.Invoke(() =>
            {
                _theme = WindowsThemeService.BuildPalette(
                    WindowsThemeService.GetWindowsAccentColor(),
                    _settings.Settings.TransparentGlass);
                ApplyTheme();
                RefreshClipsList(preserveSelection: true);
            });
        }
    }

    private void ApplyTheme()
    {
        var accentBrush = CreateFrozenBrush(_theme.Accent);
        var headerBrush = CreateFrozenBrush(_theme.HeaderBand);
        var listBrush = CreateFrozenBrush(_theme.ListBand);
        var borderBrush = CreateFrozenBrush(_theme.PanelBorder);

        System.Windows.Application.Current.Resources["AccentBrush"] = accentBrush;

        RootBorder.BorderBrush = borderBrush;
        HeaderBand.Background = headerBrush;
        ClipsListBand.Background = listBrush;
        FooterBand.Background = headerBrush;

        SettingsHeaderBand.Background = headerBrush;
        SettingsBodyBand.Background = listBrush;
        SettingsFooterBand.Background = headerBrush;

        OpacitySlider.SetThemeColors(_theme.Accent, _theme.AccentHover, _theme.TrackUnfilled);
        _osd.ApplyTheme(_theme);
        UpdateActiveFilterTabStyles();
        UpdateHistoryLimitButtons();

        if (IsLoaded)
        {
            WindowsThemeService.SetAcrylicBlur(this, _settings.Settings.TransparentGlass);
        }
    }

    private void SyncSettingsControls()
    {
        var s = _settings.Settings;
        TransparentGlassCheck.IsChecked = s.TransparentGlass;
        OpenNearCursorCheck.IsChecked = s.OpenNearCursor;
        AutoPasteCheck.IsChecked = s.AutoPasteOnSelect;
        PastePlainDefaultCheck.IsChecked = s.PastePlainByDefault;
        CaptureImagesCheck.IsChecked = s.CaptureImages;
        IgnorePasswordsCheck.IsChecked = s.IgnorePasswordManagers;
        AnimationsCheck.IsChecked = s.Animations;
        ShowInTaskbarCheck.IsChecked = s.ShowInTaskbar;
        AutostartCheck.IsChecked = WindowsThemeService.IsAutostartEnabled();
        PinWindowCheck.IsChecked = _pinnedWindow;
        IgnoredAppsBox.Text = string.Join(", ", s.IgnoredApps.OrderBy(x => x, StringComparer.OrdinalIgnoreCase));
        UpdateHistoryLimitButtons();
    }

    private void RegisterAllHotkeys()
    {
        var s = _settings.Settings;

        var r1 = _hotkey.Register(HotkeyService.OpenHotkeyId, s.OpenHotkey, () => ToggleFlyout(nearCursor: s.OpenNearCursor));
        OpenHotkeyBtn.Content = string.IsNullOrEmpty(s.OpenHotkey) ? "Clique para definir" : (r1.Ok ? _hotkey.GetHotkeyLabel(HotkeyService.OpenHotkeyId) : s.OpenHotkey);
        ShortcutHintText.Text = string.IsNullOrEmpty(s.OpenHotkey) ? "Tray" : OpenHotkeyBtn.Content.ToString();

        var r2 = _hotkey.Register(HotkeyService.PauseHotkeyId, s.PauseHotkey, TogglePauseCapture);
        PauseHotkeyBtn.Content = string.IsNullOrEmpty(s.PauseHotkey) ? "Clique para definir" : (r2.Ok ? _hotkey.GetHotkeyLabel(HotkeyService.PauseHotkeyId) : s.PauseHotkey);

        var r3 = _hotkey.Register(HotkeyService.PastePlainHotkeyId, s.PastePlainHotkey, () => _ = QuickPasteLatestPlainAsync());
        PastePlainHotkeyBtn.Content = string.IsNullOrEmpty(s.PastePlainHotkey) ? "Clique para definir" : (r3.Ok ? _hotkey.GetHotkeyLabel(HotkeyService.PastePlainHotkeyId) : s.PastePlainHotkey);
    }

    // ==================== MOSTRAR / OCULTAR FLYOUT ====================

    public void ToggleFlyout(bool nearCursor)
    {
        if (_isVisible && IsVisible)
        {
            HideFlyout();
        }
        else
        {
            ShowFlyout(nearCursor);
        }
    }

    public void ShowFlyout(bool nearCursor)
    {
        _clipboard.CapturePreviousForegroundWindow();

        _settingsOpen = false;
        SettingsView.Visibility = Visibility.Collapsed;
        ClipboardView.Visibility = Visibility.Visible;
        NewSnippetBand.Visibility = Visibility.Collapsed;

        Width = BaseWindowWidth;
        Height = BaseWindowHeight;

        PositionFlyout(nearCursor);

        RefreshClipsList();
        _isVisible = true;
        Show();
        Activate();
        WindowsThemeService.SetAcrylicBlur(this, _settings.Settings.TransparentGlass);

        double targetAlpha = Math.Clamp(_settings.Settings.Alpha, 0.45, 1.0);
        if (_settings.Settings.Animations)
        {
            Opacity = 0;
            RootTranslate.Y = 10;

            var fadeIn = new DoubleAnimation(0, targetAlpha, TimeSpan.FromMilliseconds(140))
            {
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
            };
            var slideIn = new DoubleAnimation(10, 0, TimeSpan.FromMilliseconds(150))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            BeginAnimation(OpacityProperty, fadeIn);
            RootTranslate.BeginAnimation(TranslateTransform.YProperty, slideIn);
        }
        else
        {
            BeginAnimation(OpacityProperty, null);
            RootTranslate.BeginAnimation(TranslateTransform.YProperty, null);
            Opacity = targetAlpha;
            RootTranslate.Y = 0;
        }

        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            SearchBox.Focus();
            SearchBox.SelectAll();
        }));
    }

    public void HideFlyout()
    {
        if (!_isVisible) return;
        _isVisible = false;
        _recordingHotkeyId = 0;
        NewSnippetBand.Visibility = Visibility.Collapsed;

        if (_settings.Settings.Animations)
        {
            var fadeOut = new DoubleAnimation(Opacity, 0, TimeSpan.FromMilliseconds(110));
            fadeOut.Completed += (_, _) =>
            {
                if (!_isVisible) Hide();
            };
            BeginAnimation(OpacityProperty, fadeOut);
        }
        else
        {
            Hide();
        }
    }

    private void PositionFlyout(bool nearCursor)
    {
        double dpiX = 1.0, dpiY = 1.0;
        var src = PresentationSource.FromVisual(this);
        if (src?.CompositionTarget != null)
        {
            dpiX = src.CompositionTarget.TransformFromDevice.M11;
            dpiY = src.CompositionTarget.TransformFromDevice.M22;
        }

        var cursorPx = Forms.Cursor.Position;
        var screen = Forms.Screen.FromPoint(cursorPx);
        var wa = screen.WorkingArea;

        double waLeft = wa.Left * dpiX;
        double waTop = wa.Top * dpiY;
        double waRight = wa.Right * dpiX;
        double waBottom = wa.Bottom * dpiY;

        if (nearCursor)
        {
            double targetLeft = cursorPx.X * dpiX - 24;
            double targetTop = cursorPx.Y * dpiY + 14;

            if (targetLeft + BaseWindowWidth > waRight - 8)
                targetLeft = waRight - BaseWindowWidth - 8;
            if (targetLeft < waLeft + 8)
                targetLeft = waLeft + 8;

            if (targetTop + BaseWindowHeight > waBottom - 8)
                targetTop = cursorPx.Y * dpiY - BaseWindowHeight - 14;
            if (targetTop < waTop + 8)
                targetTop = waTop + 8;

            Left = targetLeft;
            Top = targetTop;
        }
        else
        {
            Left = waRight - BaseWindowWidth - 10;
            Top = waBottom - BaseWindowHeight - 10;
        }
    }

    private void OnWindowDeactivated(object? sender, EventArgs e)
    {
        if (_pinnedWindow || _recordingHotkeyId != 0) return;

        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            if (!_pinnedWindow && _recordingHotkeyId == 0 && !WindowsThemeService.IsOurProcessForeground())
            {
                HideFlyout();
            }
        }));
    }

    // ==================== EVENTOS DO CLIPBOARD ====================

    private void OnClipCaptured(ClipItem item)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (_isVisible)
            {
                RefreshClipsList();
            }
        });
    }

    private async Task QuickPasteLatestPlainAsync()
    {
        var latest = _storage.GetLatestTextClip();
        if (latest == null)
        {
            _osd.ShowMessage("\uE7BA", "Nenhum texto recente");
            return;
        }

        _clipboard.CapturePreviousForegroundWindow();
        if (_clipboard.CopyItemToClipboard(latest, plainText: true))
        {
            await _clipboard.RestoreFocusAndPasteAsync();
            _osd.ShowMessage("\uE77F", "Colado como texto puro");
        }
    }

    // ==================== LISTA E CARDS ====================

    private void RefreshClipsList(bool preserveSelection = false)
    {
        long prevSelectedId = (preserveSelection && _selectedIndex >= 0 && _selectedIndex < _items.Count)
            ? _items[_selectedIndex].Id
            : -1;

        string query = SearchBox.Text;
        _items = _storage.QueryClips(query, _activeFilter, limit: 120);

        var (total, pinned) = _storage.GetCounts();
        CountBadgeText.Text = _activeFilter == "pinned"
            ? $"{pinned} fixado{(pinned == 1 ? "" : "s")}"
            : $"{total} {(total == 1 ? "item" : "itens")}";

        ClipsPanel.Children.Clear();
        _cardBorders.Clear();

        if (_items.Count == 0)
        {
            EmptyStatePanel.Visibility = Visibility.Visible;
            if (!string.IsNullOrWhiteSpace(query))
            {
                EmptyStateTitle.Text = "Nenhum resultado encontrado";
                EmptyStateSub.Text = "Tente outro termo ou troque a aba de filtro.";
            }
            else if (_activeFilter == "pinned")
            {
                EmptyStateTitle.Text = "Nenhum snippet fixado";
                EmptyStateSub.Text = "Clique em + no topo ou no alfinete de qualquer item para fixar.";
            }
            else
            {
                EmptyStateTitle.Text = "Nenhum item por aqui ainda";
                EmptyStateSub.Text = "Copie qualquer texto, link, cor ou print com Ctrl+C.";
            }
            _selectedIndex = -1;
            return;
        }

        EmptyStatePanel.Visibility = Visibility.Collapsed;

        int nextSelected = 0;
        for (int i = 0; i < _items.Count; i++)
        {
            var item = _items[i];
            if (prevSelectedId != -1 && item.Id == prevSelectedId)
                nextSelected = i;

            var card = BuildClipCard(item, i);
            _cardBorders.Add(card);
            ClipsPanel.Children.Add(card);
        }

        SelectCard(nextSelected, scrollIntoView: false);
    }

    private Border BuildClipCard(ClipItem item, int index)
    {
        var cardBorder = new Border
        {
            Background = CreateFrozenBrush(_theme.CardBg),
            BorderBrush = CreateFrozenBrush(Color.FromArgb(30, 255, 255, 255)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(3),
            Padding = new Thickness(10, 8, 8, 8),
            Margin = new Thickness(0, 0, 0, 6),
            Cursor = Cursors.Hand,
            Tag = index
        };

        var rootStack = new StackPanel();

        // Linha 1: Ícone app + Nome app + Badge tipo + Tempo + Ações rápidas
        var metaGrid = new Grid { Margin = new Thickness(0, 0, 0, 5) };
        metaGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        metaGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var leftMeta = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

        var appIcon = IconService.GetExeIcon(item.SourceExePath);
        if (appIcon != null)
        {
            leftMeta.Children.Add(new Image
            {
                Source = appIcon,
                Width = 14,
                Height = 14,
                Margin = new Thickness(0, 0, 5, 0),
                VerticalAlignment = VerticalAlignment.Center
            });
        }
        else
        {
            leftMeta.Children.Add(new TextBlock
            {
                Text = item.IsPinned ? "\uE718" : "\uE77F",
                FontFamily = new FontFamily("Segoe MDL2 Assets"),
                FontSize = 11,
                Foreground = item.IsPinned ? CreateFrozenBrush(_theme.Accent) : MutedTextBrush,
                Margin = new Thickness(0, 0, 5, 0),
                VerticalAlignment = VerticalAlignment.Center
            });
        }

        string titleOrApp = !string.IsNullOrWhiteSpace(item.SnippetTitle)
            ? item.SnippetTitle
            : (string.IsNullOrWhiteSpace(item.SourceAppName) ? "Windows" : item.SourceAppName);

        leftMeta.Children.Add(new TextBlock
        {
            Text = titleOrApp,
            Foreground = !string.IsNullOrWhiteSpace(item.SnippetTitle) ? PrimaryTextBrush : MutedTextBrush,
            FontFamily = new FontFamily("Segoe UI"),
            FontSize = 10.5,
            FontWeight = !string.IsNullOrWhiteSpace(item.SnippetTitle) ? FontWeights.SemiBold : FontWeights.Normal,
            MaxWidth = 135,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        });

        var typePill = new Border
        {
            Background = BadgeBgBrush,
            CornerRadius = new CornerRadius(2),
            Padding = new Thickness(4, 1, 4, 1),
            Margin = new Thickness(6, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = item.TypeBadge(),
                Foreground = SecondaryTextBrush,
                FontFamily = new FontFamily("Segoe UI"),
                FontSize = 9,
                FontWeight = FontWeights.SemiBold
            }
        };
        leftMeta.Children.Add(typePill);

        leftMeta.Children.Add(new TextBlock
        {
            Text = item.FriendlyRelativeTime(),
            Foreground = MutedTextBrush,
            FontFamily = new FontFamily("Segoe UI"),
            FontSize = 10,
            Margin = new Thickness(6, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center
        });

        Grid.SetColumn(leftMeta, 0);
        metaGrid.Children.Add(leftMeta);

        // Botões de ação rápida no card
        var actionsPanel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

        if (item.Type == ClipType.Image)
        {
            var ocrBtn = CreateCardActionButton("\uE8C1", "Extrair texto da imagem (OCR offline)", SecondaryTextBrush);
            ocrBtn.Click += async (_, e) =>
            {
                e.Handled = true;
                await RunOcrOnItemAsync(item);
            };
            actionsPanel.Children.Add(ocrBtn);
        }
        else
        {
            var transformBtn = CreateCardActionButton("\uE8AB", "Transformar e colar (JSON, MAIÚSCULA, limpar link...)", SecondaryTextBrush);
            transformBtn.Click += (_, e) =>
            {
                e.Handled = true;
                OpenTransformMenu(transformBtn, item);
            };
            actionsPanel.Children.Add(transformBtn);
        }

        var pinBtn = CreateCardActionButton(
            "\uE718",
            item.IsPinned ? "Desafixar snippet (Ctrl+P)" : "Fixar como snippet (Ctrl+P)",
            item.IsPinned ? CreateFrozenBrush(_theme.Accent) : MutedTextBrush);
        pinBtn.Click += (_, e) =>
        {
            e.Handled = true;
            TogglePinItem(item);
        };
        actionsPanel.Children.Add(pinBtn);

        var delBtn = CreateCardActionButton("\uE711", "Remover item (Delete)", MutedTextBrush);
        delBtn.Click += (_, e) =>
        {
            e.Handled = true;
            DeleteItem(item);
        };
        actionsPanel.Children.Add(delBtn);

        Grid.SetColumn(actionsPanel, 1);
        metaGrid.Children.Add(actionsPanel);
        rootStack.Children.Add(metaGrid);

        // Linha 2: Corpo do Card (Imagem, Cor, Código ou Texto/Link)
        if (item.Type == ClipType.Image && !string.IsNullOrEmpty(item.ImagePath) && File.Exists(item.ImagePath))
        {
            var thumb = LoadThumbnail(item.ImagePath);
            if (thumb != null)
            {
                var imgBorder = new Border
                {
                    CornerRadius = new CornerRadius(3),
                    ClipToBounds = true,
                    Background = CodeBgBrush,
                    MaxHeight = 92,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Child = new Image
                    {
                        Source = thumb,
                        Stretch = Stretch.Uniform,
                        MaxHeight = 90,
                        MaxWidth = 340
                    }
                };
                rootStack.Children.Add(imgBorder);
            }
            else
            {
                rootStack.Children.Add(new TextBlock
                {
                    Text = item.PreviewText,
                    Foreground = SecondaryTextBrush,
                    FontFamily = new FontFamily("Segoe UI"),
                    FontSize = 12
                });
            }
        }
        else if (item.Type == ClipType.Color && !string.IsNullOrEmpty(item.ColorHex))
        {
            var colorRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            SolidColorBrush swatchBrush = CreateFrozenBrush(_theme.Accent);
            try
            {
                var parsed = (Color)ColorConverter.ConvertFromString(item.ColorHex);
                swatchBrush = CreateFrozenBrush(parsed);
            }
            catch
            {
            }

            colorRow.Children.Add(new Border
            {
                Width = 26,
                Height = 26,
                CornerRadius = new CornerRadius(3),
                Background = swatchBrush,
                BorderBrush = CreateFrozenBrush(Color.FromArgb(120, 255, 255, 255)),
                BorderThickness = new Thickness(1),
                Margin = new Thickness(0, 0, 10, 0)
            });

            var colorTextStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            colorTextStack.Children.Add(new TextBlock
            {
                Text = item.Content.Trim(),
                Foreground = PrimaryTextBrush,
                FontFamily = new FontFamily("Consolas"),
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold
            });
            if (!item.Content.Trim().Equals(item.ColorHex, StringComparison.OrdinalIgnoreCase))
            {
                colorTextStack.Children.Add(new TextBlock
                {
                    Text = item.ColorHex,
                    Foreground = MutedTextBrush,
                    FontFamily = new FontFamily("Consolas"),
                    FontSize = 10.5
                });
            }
            colorRow.Children.Add(colorTextStack);
            rootStack.Children.Add(colorRow);
        }
        else if (item.Type == ClipType.Code)
        {
            string codePreview = BuildMultilinePreview(item.Content, maxLines: 3, maxChars: 240);
            rootStack.Children.Add(new Border
            {
                Background = CodeBgBrush,
                CornerRadius = new CornerRadius(2),
                Padding = new Thickness(7, 5, 7, 5),
                Child = new TextBlock
                {
                    Text = codePreview,
                    Foreground = SecondaryTextBrush,
                    FontFamily = new FontFamily("Consolas"),
                    FontSize = 11,
                    TextWrapping = TextWrapping.Wrap,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    MaxHeight = 52
                }
            });
        }
        else
        {
            string textPreview = BuildMultilinePreview(item.Content, maxLines: 3, maxChars: 240);
            rootStack.Children.Add(new TextBlock
            {
                Text = textPreview,
                Foreground = item.Type == ClipType.Link ? LinkTextBrush : PrimaryTextBrush,
                FontFamily = new FontFamily("Segoe UI"),
                FontSize = 12,
                LineHeight = 16.5,
                TextWrapping = TextWrapping.Wrap,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxHeight = 52
            });
        }

        cardBorder.Child = rootStack;

        cardBorder.MouseEnter += (_, _) =>
        {
            if (index != _selectedIndex)
            {
                SelectCard(index, scrollIntoView: false);
            }
        };

        cardBorder.MouseLeftButtonUp += async (_, e) =>
        {
            if (e.Handled) return;
            bool shiftPlain = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
            await PasteItemAsync(item, forcePlain: shiftPlain);
        };

        return cardBorder;
    }

    private Button CreateCardActionButton(string glyph, string tooltip, Brush fg)
    {
        return new Button
        {
            Style = (Style)FindResource("IconButtonStyle"),
            Width = 22,
            Height = 20,
            Margin = new Thickness(2, 0, 0, 0),
            ToolTip = tooltip,
            Content = new TextBlock
            {
                Text = glyph,
                FontFamily = new FontFamily("Segoe MDL2 Assets"),
                FontSize = 10.5,
                Foreground = fg
            }
        };
    }

    private void SelectCard(int index, bool scrollIntoView)
    {
        if (_cardBorders.Count == 0)
        {
            _selectedIndex = -1;
            return;
        }

        index = Math.Clamp(index, 0, _cardBorders.Count - 1);
        _selectedIndex = index;

        var normalBg = CreateFrozenBrush(_theme.CardBg);
        var selectedBg = CreateFrozenBrush(_theme.CardSelectedBg);
        var normalBorder = CreateFrozenBrush(Color.FromArgb(26, 255, 255, 255));
        var selectedBorder = CreateFrozenBrush(_theme.Accent);

        for (int i = 0; i < _cardBorders.Count; i++)
        {
            bool isSel = i == _selectedIndex;
            _cardBorders[i].Background = isSel ? selectedBg : normalBg;
            _cardBorders[i].BorderBrush = isSel ? selectedBorder : normalBorder;
        }

        if (scrollIntoView)
        {
            _cardBorders[_selectedIndex].BringIntoView();
        }
    }

    private BitmapImage? LoadThumbnail(string path)
    {
        if (_thumbCache.TryGetValue(path, out var cached)) return cached;

        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.DecodePixelWidth = 340;
            bmp.UriSource = new Uri(path, UriKind.Absolute);
            bmp.EndInit();
            bmp.Freeze();

            if (_thumbCache.Count > 60) _thumbCache.Clear();
            _thumbCache[path] = bmp;
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    private static string BuildMultilinePreview(string content, int maxLines, int maxChars)
    {
        if (string.IsNullOrEmpty(content)) return "";
        var lines = content.Replace("\r\n", "\n").Split('\n')
            .Select(l => l.TrimEnd())
            .Where(l => l.Length > 0)
            .Take(maxLines);
        string joined = string.Join("\n", lines);
        return joined.Length <= maxChars ? joined : joined[..maxChars] + "…";
    }

    // ==================== AÇÕES SOBRE ITENS ====================

    private async Task PasteItemAsync(ClipItem item, bool forcePlain = false, string? customTextOverride = null)
    {
        bool usePlain = forcePlain || _settings.Settings.PastePlainByDefault;
        if (!_clipboard.CopyItemToClipboard(item, plainText: usePlain, customTextOverride: customTextOverride))
        {
            _osd.ShowMessage("\uE7BA", "Erro ao acessar área de transferência");
            return;
        }

        if (_settings.Settings.AutoPasteOnSelect && !_pinnedWindow)
        {
            HideFlyout();
            await _clipboard.RestoreFocusAndPasteAsync();
        }
        else
        {
            _osd.ShowMessage("\uE8C8", usePlain ? "Copiado (texto puro)" : "Copiado para o clipboard");
            if (!_pinnedWindow) HideFlyout();
        }
    }

    private void TogglePinItem(ClipItem item)
    {
        bool nowPinned = _storage.TogglePin(item.Id);
        RefreshClipsList(preserveSelection: true);
        _osd.ShowMessage("\uE718", nowPinned ? "Item fixado nos snippets" : "Item desafixado");
    }

    private void DeleteItem(ClipItem item)
    {
        _storage.DeleteClip(item.Id);
        RefreshClipsList();
    }

    private async Task RunOcrOnItemAsync(ClipItem item)
    {
        _osd.ShowMessage("\uE8C1", "Lendo texto da imagem...");
        var (ok, textOrError) = await OcrService.ExtractTextFromImageAsync(item.ImagePath);
        if (!ok)
        {
            _osd.ShowMessage("\uE7BA", textOrError);
            return;
        }

        var (clipType, colorHex) = TextTransformService.ClassifyText(textOrError);
        var extractedClip = new ClipItem
        {
            Type = clipType,
            Content = textOrError,
            PreviewText = TextTransformService.BuildPreview(textOrError),
            ColorHex = colorHex,
            ContentHash = ClipboardService.ComputeSha256("TXT:" + textOrError),
            SourceAppName = "Clips OCR",
            CreatedAtUtc = DateTime.UtcNow,
            LastUsedAtUtc = DateTime.UtcNow
        };
        _storage.UpsertClip(extractedClip, _settings.Settings.MaxHistoryItems);
        _clipboard.CopyItemToClipboard(extractedClip, plainText: false);
        RefreshClipsList();
        _osd.ShowMessage("\uE8C1", "Texto extraído e copiado!");
    }

    private void OpenTransformMenu(Button anchor, ClipItem item)
    {
        var menu = new ContextMenu();

        void AddTransform(string header, Func<string, string?> fn)
        {
            var mi = new MenuItem { Header = header };
            mi.Click += async (_, _) =>
            {
                string? result = fn(item.Content);
                if (string.IsNullOrEmpty(result))
                {
                    _osd.ShowMessage("\uE7BA", "Transformação não aplicável");
                    return;
                }
                await PasteItemAsync(item, forcePlain: true, customTextOverride: result);
            };
            menu.Items.Add(mi);
        }

        AddTransform("Colar texto puro (limpo)", TextTransformService.ToPlainTrimmed);
        AddTransform("MAIÚSCULAS", TextTransformService.ToUpper);
        AddTransform("minúsculas", TextTransformService.ToLower);
        AddTransform("Primeiras Letras Maiúsculas", TextTransformService.ToTitleCase);
        AddTransform("Extrair apenas números (CPF/CNPJ/Tel)", TextTransformService.DigitsOnly);

        if (item.Type == ClipType.Link)
        {
            AddTransform("Limpar rastreio da URL (?utm_...)", TextTransformService.CleanTrackingUrl);
        }

        if (TextTransformService.TryPrettyJson(item.Content, out string prettyJson))
        {
            AddTransform("Formatar JSON (identado)", _ => prettyJson);
        }

        menu.PlacementTarget = anchor;
        menu.IsOpen = true;
    }

    // ==================== TECLADO & GRAVAÇÃO DE ATALHOS ====================

    private async void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_recordingHotkeyId != 0)
        {
            HandleHotkeyRecording(e);
            return;
        }

        if (_settingsOpen)
        {
            if (e.Key == Key.Escape)
            {
                BackToMainBtn_Click(this, new RoutedEventArgs());
                e.Handled = true;
            }
            return;
        }

        if (NewSnippetBand.Visibility == Visibility.Visible)
        {
            if (e.Key == Key.Escape)
            {
                NewSnippetBand.Visibility = Visibility.Collapsed;
                SearchBox.Focus();
                e.Handled = true;
            }
            else if (e.Key == Key.Enter && Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
            {
                SaveSnippetBtn_Click(this, new RoutedEventArgs());
                e.Handled = true;
            }
            return;
        }

        switch (e.Key)
        {
            case Key.Escape:
                if (!string.IsNullOrEmpty(SearchBox.Text))
                {
                    SearchBox.Text = "";
                }
                else
                {
                    HideFlyout();
                }
                e.Handled = true;
                break;

            case Key.Down:
                if (_items.Count > 0)
                {
                    SelectCard((_selectedIndex + 1) % _items.Count, scrollIntoView: true);
                    e.Handled = true;
                }
                break;

            case Key.Up:
                if (_items.Count > 0)
                {
                    SelectCard((_selectedIndex - 1 + _items.Count) % _items.Count, scrollIntoView: true);
                    e.Handled = true;
                }
                break;

            case Key.Enter:
                if (_selectedIndex >= 0 && _selectedIndex < _items.Count)
                {
                    bool shiftPlain = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
                    e.Handled = true;
                    await PasteItemAsync(_items[_selectedIndex], forcePlain: shiftPlain);
                }
                break;

            case Key.P when Keyboard.Modifiers.HasFlag(ModifierKeys.Control):
                if (_selectedIndex >= 0 && _selectedIndex < _items.Count)
                {
                    TogglePinItem(_items[_selectedIndex]);
                    e.Handled = true;
                }
                break;

            case Key.Delete when string.IsNullOrEmpty(SearchBox.Text) || Keyboard.Modifiers.HasFlag(ModifierKeys.Shift):
                if (_selectedIndex >= 0 && _selectedIndex < _items.Count)
                {
                    DeleteItem(_items[_selectedIndex]);
                    e.Handled = true;
                }
                break;
        }
    }

    private void HandleHotkeyRecording(KeyEventArgs e)
    {
        e.Handled = true;
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;

        if (key == Key.Escape)
        {
            _recordingHotkeyId = 0;
            RegisterAllHotkeys();
            return;
        }

        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt
            or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin)
        {
            return;
        }

        var parts = new List<string>();
        var mods = Keyboard.Modifiers;
        if (mods.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
        if (mods.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
        if (mods.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
        if (mods.HasFlag(ModifierKeys.Windows)) parts.Add("Win");

        string keyName = key.ToString();
        if (keyName.Length == 2 && keyName[0] == 'D' && char.IsDigit(keyName[1]))
            keyName = keyName[1].ToString();

        parts.Add(keyName);
        string combo = string.Join("+", parts);

        int id = _recordingHotkeyId;
        _recordingHotkeyId = 0;

        if (id == HotkeyService.OpenHotkeyId) _settings.Settings.OpenHotkey = combo;
        else if (id == HotkeyService.PauseHotkeyId) _settings.Settings.PauseHotkey = combo;
        else if (id == HotkeyService.PastePlainHotkeyId) _settings.Settings.PastePlainHotkey = combo;

        _settings.SaveSettings();
        RegisterAllHotkeys();
        StatusText.Text = $"Atalho salvo: {combo}";
    }

    // ==================== EVENTOS DE UI ====================

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        bool hasText = !string.IsNullOrEmpty(SearchBox.Text);
        SearchPlaceholder.Visibility = hasText ? Visibility.Collapsed : Visibility.Visible;
        ClearSearchBtn.Visibility = hasText ? Visibility.Visible : Visibility.Collapsed;
        _searchDebounceTimer.Stop();
        _searchDebounceTimer.Start();
    }

    private void ClearSearchBtn_Click(object sender, RoutedEventArgs e)
    {
        SearchBox.Text = "";
        SearchBox.Focus();
    }

    private void FilterTab_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string tag)
        {
            _activeFilter = tag;
            UpdateActiveFilterTabStyles();
            RefreshClipsList();
        }
    }

    private void UpdateActiveFilterTabStyles()
    {
        var tabs = new[] { TabAllBtn, TabPinnedBtn, TabImagesBtn, TabLinksBtn, TabColorsBtn, TabCodeBtn };
        var activeBg = CreateFrozenBrush(_theme.Accent);

        foreach (var btn in tabs)
        {
            bool active = string.Equals(btn.Tag as string, _activeFilter, StringComparison.OrdinalIgnoreCase);
            btn.Background = active ? activeBg : Brushes.Transparent;
            btn.Foreground = active ? PrimaryTextBrush : MutedTextBrush;
        }
    }

    private void AddSnippetBtn_Click(object sender, RoutedEventArgs e)
    {
        bool show = NewSnippetBand.Visibility != Visibility.Visible;
        NewSnippetBand.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (show)
        {
            SnippetTitleBox.Text = "";
            SnippetContentBox.Text = "";
            SnippetTitleBox.Focus();
        }
    }

    private void CancelSnippetBtn_Click(object sender, RoutedEventArgs e)
    {
        NewSnippetBand.Visibility = Visibility.Collapsed;
        SearchBox.Focus();
    }

    private void SaveSnippetBtn_Click(object sender, RoutedEventArgs e)
    {
        string content = SnippetContentBox.Text;
        if (string.IsNullOrWhiteSpace(content))
        {
            _osd.ShowMessage("\uE7BA", "Digite o conteúdo do snippet");
            return;
        }

        string title = SnippetTitleBox.Text.Trim();
        var (clipType, colorHex) = TextTransformService.ClassifyText(content);

        var item = new ClipItem
        {
            Type = clipType,
            Content = content,
            PreviewText = TextTransformService.BuildPreview(content),
            ColorHex = colorHex,
            ContentHash = ClipboardService.ComputeSha256("TXT:" + content),
            SourceAppName = "Snippet",
            SnippetTitle = title,
            IsPinned = true,
            CreatedAtUtc = DateTime.UtcNow,
            LastUsedAtUtc = DateTime.UtcNow
        };

        var saved = _storage.UpsertClip(item, _settings.Settings.MaxHistoryItems);
        if (!saved.IsPinned) _storage.TogglePin(saved.Id);

        NewSnippetBand.Visibility = Visibility.Collapsed;
        _activeFilter = "pinned";
        UpdateActiveFilterTabStyles();
        RefreshClipsList();
        _osd.ShowMessage("\uE718", "Snippet salvo e fixado!");
    }

    private void PauseBtn_Click(object sender, RoutedEventArgs e) => TogglePauseCapture();

    private void TogglePauseCapture()
    {
        _settings.Settings.CapturePaused = !_settings.Settings.CapturePaused;
        _settings.SaveSettings();
        UpdatePauseIndicators();
        _osd.ShowMessage(
            _settings.Settings.CapturePaused ? "\uE769" : "\uE768",
            _settings.Settings.CapturePaused ? "Captura pausada (modo privado)" : "Captura retomada");
    }

    private void UpdatePauseIndicators()
    {
        bool paused = _settings.Settings.CapturePaused;
        PausedBadge.Visibility = paused ? Visibility.Visible : Visibility.Collapsed;
        PauseGlyph.Text = paused ? "\uE768" : "\uE769";
        PauseGlyph.Foreground = paused ? AmberBrush : SecondaryTextBrush;
        _tray.UpdateIconState(paused);
    }

    private void ClearHistoryBtn_Click(object sender, RoutedEventArgs e) => ClearUnpinnedHistory();

    private void ClearUnpinnedHistory()
    {
        int removed = _storage.ClearHistory(keepPinned: true);
        _thumbCache.Clear();
        RefreshClipsList();
        _osd.ShowMessage("\uE74D", removed > 0 ? $"{removed} itens removidos (fixados mantidos)" : "Histórico já está limpo");
    }

    private void SettingsBtn_Click(object sender, RoutedEventArgs e)
    {
        _settingsOpen = true;
        SyncSettingsControls();
        ClipboardView.Visibility = Visibility.Collapsed;
        SettingsView.Visibility = Visibility.Visible;
    }

    private void BackToMainBtn_Click(object sender, RoutedEventArgs e)
    {
        _recordingHotkeyId = 0;
        _settingsOpen = false;
        SettingsView.Visibility = Visibility.Collapsed;
        ClipboardView.Visibility = Visibility.Visible;
        SearchBox.Focus();
    }

    private void HideBtn_Click(object sender, RoutedEventArgs e) => HideFlyout();

    // ==================== AJUSTES ====================

    private void OnOpacitySliderChanged(double val)
    {
        _settings.Settings.Alpha = Math.Clamp(val, 0.45, 1.0);
        Opacity = _settings.Settings.Alpha;
        OpacityPercentText.Text = $"{(int)Math.Round(_settings.Settings.Alpha * 100)}%";
        ScheduleSaveSettings();
    }

    private void ScheduleSaveSettings()
    {
        _settingsSaveTimer.Stop();
        _settingsSaveTimer.Start();
    }

    private void TransparentGlassCheck_Click(object sender, RoutedEventArgs e)
    {
        _settings.Settings.TransparentGlass = TransparentGlassCheck.IsChecked == true;
        _theme = WindowsThemeService.BuildPalette(
            WindowsThemeService.GetWindowsAccentColor(),
            _settings.Settings.TransparentGlass);
        ApplyTheme();
        RefreshClipsList(preserveSelection: true);
        _settings.SaveSettings();
    }

    private void OpenNearCursorCheck_Click(object sender, RoutedEventArgs e)
    {
        _settings.Settings.OpenNearCursor = OpenNearCursorCheck.IsChecked == true;
        _settings.SaveSettings();
    }

    private void AutoPasteCheck_Click(object sender, RoutedEventArgs e)
    {
        _settings.Settings.AutoPasteOnSelect = AutoPasteCheck.IsChecked == true;
        _settings.SaveSettings();
    }

    private void PastePlainDefaultCheck_Click(object sender, RoutedEventArgs e)
    {
        _settings.Settings.PastePlainByDefault = PastePlainDefaultCheck.IsChecked == true;
        _settings.SaveSettings();
    }

    private void CaptureImagesCheck_Click(object sender, RoutedEventArgs e)
    {
        _settings.Settings.CaptureImages = CaptureImagesCheck.IsChecked == true;
        _settings.SaveSettings();
    }

    private void IgnorePasswordsCheck_Click(object sender, RoutedEventArgs e)
    {
        _settings.Settings.IgnorePasswordManagers = IgnorePasswordsCheck.IsChecked == true;
        _settings.SaveSettings();
    }

    private void AnimationsCheck_Click(object sender, RoutedEventArgs e)
    {
        _settings.Settings.Animations = AnimationsCheck.IsChecked == true;
        _settings.SaveSettings();
    }

    private void ShowInTaskbarCheck_Click(object sender, RoutedEventArgs e)
    {
        _settings.Settings.ShowInTaskbar = ShowInTaskbarCheck.IsChecked == true;
        ShowInTaskbar = _settings.Settings.ShowInTaskbar;
        _settings.SaveSettings();
    }

    private void AutostartCheck_Click(object sender, RoutedEventArgs e)
    {
        bool enable = AutostartCheck.IsChecked == true;
        WindowsThemeService.SetAutostart(enable);
        AutostartCheck.IsChecked = WindowsThemeService.IsAutostartEnabled();
    }

    private void ToggleAutostartFromTray()
    {
        bool next = !WindowsThemeService.IsAutostartEnabled();
        WindowsThemeService.SetAutostart(next);
        AutostartCheck.IsChecked = WindowsThemeService.IsAutostartEnabled();
    }

    private void PinWindowCheck_Click(object sender, RoutedEventArgs e)
    {
        _pinnedWindow = PinWindowCheck.IsChecked == true;
    }

    private void OpenHotkeyBtn_Click(object sender, RoutedEventArgs e)
    {
        _recordingHotkeyId = HotkeyService.OpenHotkeyId;
        OpenHotkeyBtn.Content = "Pressione a tecla... (Esc cancela)";
    }

    private void ClearOpenHotkeyBtn_Click(object sender, RoutedEventArgs e)
    {
        _settings.Settings.OpenHotkey = "";
        _settings.SaveSettings();
        RegisterAllHotkeys();
    }

    private void PauseHotkeyBtn_Click(object sender, RoutedEventArgs e)
    {
        _recordingHotkeyId = HotkeyService.PauseHotkeyId;
        PauseHotkeyBtn.Content = "Pressione a tecla... (Esc cancela)";
    }

    private void ClearPauseHotkeyBtn_Click(object sender, RoutedEventArgs e)
    {
        _settings.Settings.PauseHotkey = "";
        _settings.SaveSettings();
        RegisterAllHotkeys();
    }

    private void PastePlainHotkeyBtn_Click(object sender, RoutedEventArgs e)
    {
        _recordingHotkeyId = HotkeyService.PastePlainHotkeyId;
        PastePlainHotkeyBtn.Content = "Pressione a tecla... (Esc cancela)";
    }

    private void ClearPastePlainHotkeyBtn_Click(object sender, RoutedEventArgs e)
    {
        _settings.Settings.PastePlainHotkey = "";
        _settings.SaveSettings();
        RegisterAllHotkeys();
    }

    private void HistoryLimitBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && int.TryParse(btn.Tag as string, out int limit))
        {
            _settings.Settings.MaxHistoryItems = limit;
            _settings.SaveSettings();
            UpdateHistoryLimitButtons();
            StatusText.Text = $"Limite salvo: {limit} itens";
        }
    }

    private void UpdateHistoryLimitButtons()
    {
        var buttons = new[] { Limit100Btn, Limit300Btn, Limit500Btn, Limit1000Btn };
        var activeBg = CreateFrozenBrush(_theme.Accent);
        var inactiveBg = CreateFrozenBrush(Color.FromArgb(34, 255, 255, 255));

        foreach (var b in buttons)
        {
            bool active = int.TryParse(b.Tag as string, out int val) && val == _settings.Settings.MaxHistoryItems;
            b.Background = active ? activeBg : inactiveBg;
        }
    }

    private void SaveIgnoredAppsBtn_Click(object sender, RoutedEventArgs e)
    {
        var entries = IgnoredAppsBox.Text
            .Split(new[] { ',', ';', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(x => x.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? x[..^4] : x)
            .Where(x => !string.IsNullOrWhiteSpace(x));

        _settings.Settings.IgnoredApps = new HashSet<string>(entries, StringComparer.OrdinalIgnoreCase);
        _settings.SaveSettings();
        StatusText.Text = $"Privacidade salva ({_settings.Settings.IgnoredApps.Count} apps)";
        _osd.ShowMessage("\uE72E", "Lista de privacidade atualizada");
    }

    // ==================== ATUALIZAÇÕES & SAÍDA ====================

    private void CheckUpdatesBtn_Click(object sender, RoutedEventArgs e)
        => _ = CheckUpdatesAsync(showUpToDateMsg: true);

    private async Task CheckUpdatesAsync(bool showUpToDateMsg)
    {
        if (showUpToDateMsg) StatusText.Text = "Verificando atualizações...";

        try
        {
            var info = await UpdateService.CheckForUpdateAsync();
            if (info != null)
            {
                _pendingUpdate = info;
                UpdateBannerText.Text = $"Nova versão v{info.Version} disponível!";
                UpdateBanner.Visibility = Visibility.Visible;
                StatusText.Text = $"Atualização v{info.Version} pronta";
            }
            else if (showUpToDateMsg)
            {
                StatusText.Text = $"Clips v{App.AppVersion} está atualizado";
            }
        }
        catch
        {
            if (showUpToDateMsg) StatusText.Text = "Nenhuma release publicada ainda";
        }
    }

    private async void UpdateNowBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_pendingUpdate == null) return;
        UpdateNowBtn.IsEnabled = false;
        UpdateBannerText.Text = "Baixando atualização...";

        try
        {
            bool applied = await UpdateService.DownloadAndApplyAsync(
                _pendingUpdate,
                pct => Dispatcher.BeginInvoke(() => UpdateBannerText.Text = $"Baixando v{_pendingUpdate.Version}... {pct}%"));
            if (applied)
            {
                QuitApplication();
            }
        }
        catch (Exception ex)
        {
            App.LogError("MainWindow.UpdateNowBtn_Click", ex);
            UpdateBannerText.Text = "Falha ao baixar atualização";
            UpdateNowBtn.IsEnabled = true;
        }
    }

    private void QuitBtn_Click(object sender, RoutedEventArgs e) => QuitApplication();

    private void QuitApplication()
    {
        try
        {
            SystemEvents.UserPreferenceChanged -= OnSystemPreferenceChanged;
            _settings.SaveSettings();
            _clipboard.Dispose();
            _hotkey.Dispose();
            _tray.Dispose();
            _storage.Dispose();
            _osd.Close();
        }
        catch
        {
        }
        System.Windows.Application.Current.Shutdown();
    }
}
