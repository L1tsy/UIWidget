using System.IO;
using System.Text.Json;

namespace OneUIWidget.Models;

public sealed class WidgetConfig
{
    public double? Left { get; set; }
    public double? Top { get; set; }
    public bool IsLocked { get; set; }
    public bool SnapToEdges { get; set; } = true;
    public double Scale { get; set; } = 1.0;
    public bool ShowMiniPlayer { get; set; }
    public string Theme { get; set; } = "oneui";
    public string? LastInstalledAssetUpdatedAt { get; set; }
    public int PhoneHttpPort { get; set; } = 18765;
    public int? LastPhoneBattery { get; set; }
    public bool LastPhoneCharging { get; set; }
    public DateTime? LastPhoneUpdatedUtc { get; set; }
    public string? LastPhoneBluetoothHost { get; set; }
}

public sealed class DailyScreenTime
{
    public string Date { get; set; } = DateTime.Today.ToString("yyyy-MM-dd");
    public Dictionary<string, long> AppSeconds { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public long TotalSeconds => AppSeconds.Values.Sum();
}

public sealed class BatteryStatusSnapshot
{
    public bool HasSystemBattery { get; set; }
    public int SystemPercent { get; set; }
    public bool SystemCharging { get; set; }

    public bool HasPhoneBattery { get; set; }
    public int PhonePercent { get; set; }
    public bool PhoneCharging { get; set; }

    public bool HasHeadphonesBattery { get; set; }
    public int HeadphonesPercent { get; set; }
    public string HeadphonesName { get; set; } = "Наушники";
}

public static class StateStorage
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    public static string AppDataDir
    {
        get
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "OneUIWidget");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    private static string ConfigPath => Path.Combine(AppDataDir, "config.json");
    private static string ScreenTimePath => Path.Combine(AppDataDir, "screentime.json");

    public static WidgetConfig LoadConfig()
    {
        try
        {
            if (File.Exists(ConfigPath))
            {
                var json = File.ReadAllText(ConfigPath);
                return JsonSerializer.Deserialize<WidgetConfig>(json, JsonOptions) ?? new WidgetConfig();
            }
        }
        catch
        {
            // Ignore corrupted config and fall back to defaults.
        }
        return new WidgetConfig();
    }

    public static void SaveConfig(WidgetConfig config)
    {
        try
        {
            File.WriteAllText(ConfigPath, JsonSerializer.Serialize(config, JsonOptions));
        }
        catch
        {
            // Ignore transient IO failures.
        }
    }

    public static DailyScreenTime LoadTodayScreenTime()
    {
        var today = DateTime.Today.ToString("yyyy-MM-dd");
        try
        {
            if (File.Exists(ScreenTimePath))
            {
                var json = File.ReadAllText(ScreenTimePath);
                var data = JsonSerializer.Deserialize<DailyScreenTime>(json, JsonOptions);
                if (data is not null && data.Date == today)
                {
                    return data;
                }
            }
        }
        catch
        {
            // Ignore corrupted screen-time file.
        }
        return new DailyScreenTime { Date = today };
    }

    public static void SaveScreenTime(DailyScreenTime data)
    {
        try
        {
            File.WriteAllText(ScreenTimePath, JsonSerializer.Serialize(data, JsonOptions));
        }
        catch
        {
            // Ignore transient IO failures.
        }
    }
}
