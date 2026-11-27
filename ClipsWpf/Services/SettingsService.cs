using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace Clips.Services;

public class UserSettings
{
    public double Alpha { get; set; } = 0.94;
    public bool TransparentGlass { get; set; } = true;
    public bool Animations { get; set; } = true;
    public bool ShowInTaskbar { get; set; } = false;

    public string OpenHotkey { get; set; } = "Alt+V";
    public string PauseHotkey { get; set; } = "";
    public string PastePlainHotkey { get; set; } = "";

    public bool OpenNearCursor { get; set; } = true;
    public bool AutoPasteOnSelect { get; set; } = true;
    public bool PastePlainByDefault { get; set; } = false;
    public bool CaptureImages { get; set; } = true;
    public bool CapturePaused { get; set; } = false;
    public bool IgnorePasswordManagers { get; set; } = true;
    public int MaxHistoryItems { get; set; } = 300;

    public HashSet<string> IgnoredApps { get; set; } = CreateDefaultIgnoredApps();

    public static HashSet<string> CreateDefaultIgnoredApps() => new(StringComparer.OrdinalIgnoreCase)
    {
        "keepass",
        "keepassxc",
        "bitwarden",
        "1password",
        "lastpass",
        "dashlane",
        "enpass",
        "nordpass",
        "protonpass",
        "roboform"
    };
}

public class SettingsService
{
    private readonly string _baseDir;
    private readonly string _settingsPath;

    public UserSettings Settings { get; private set; } = new();

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public SettingsService()
    {
        _baseDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Clips");
        _settingsPath = Path.Combine(_baseDir, "settings.json");
        Load();
    }

    public string BaseDir => _baseDir;

    public void Load()
    {
        try
        {
            if (File.Exists(_settingsPath))
            {
                string json = File.ReadAllText(_settingsPath);
                var loaded = JsonSerializer.Deserialize<UserSettings>(json, JsonOpts);
                if (loaded != null)
                {
                    loaded.IgnoredApps ??= UserSettings.CreateDefaultIgnoredApps();
                    loaded.MaxHistoryItems = Math.Clamp(loaded.MaxHistoryItems, 50, 2000);
                    Settings = loaded;
                }
            }
        }
        catch
        {
            Settings = new UserSettings();
        }
    }

    public void SaveSettings()
    {
        try
        {
            Directory.CreateDirectory(_baseDir);
            File.WriteAllText(_settingsPath, JsonSerializer.Serialize(Settings, JsonOpts));
        }
        catch
        {
        }
    }
}
