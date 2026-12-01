using System.IO;
using System.Text.Json;
using Microsoft.Win32;

namespace ProcessResourceMonitor.Services;

public sealed class AppSettings
{
    public string Theme { get; set; } = "system";
    public int RetentionDays { get; set; } = 7;
    public string? DataDirectory { get; set; }

    /// <summary>上区高度（像素）。为 null 时使用默认值。</summary>
    public double? OverviewHeight { get; set; }

    public bool OverviewCollapsed { get; set; }

    public bool ProcessCollapsed { get; set; }

    public static string SettingsPath => Path.Combine(AppContext.BaseDirectory, "settings.json");

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                var json = File.ReadAllText(SettingsPath);
                var settings = JsonSerializer.Deserialize<AppSettings>(json);
                if (settings is not null)
                    return settings;
            }
        }
        catch { }
        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            var json = JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true });
            var temp = SettingsPath + ".tmp";
            File.WriteAllText(temp, json);
            File.Move(temp, SettingsPath, overwrite: true);
        }
        catch { }
    }

    public static bool SystemUsesLightTheme()
    {
        try
        {
            var value = Registry.GetValue(
                @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "AppsUseLightTheme", 1);
            return value is int i && i != 0;
        }
        catch
        {
            return true;
        }
    }
}
