using System.IO;
using System.Text.Json;
using LiveCenterWallpaper.Models;

namespace LiveCenterWallpaper.Services;

public sealed class ConfigService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public string ConfigPath { get; }

    public ConfigService()
    {
        string portablePath = Path.Combine(AppContext.BaseDirectory, "config.json");
        if (IsDirectoryWritable(AppContext.BaseDirectory))
        {
            ConfigPath = portablePath;
        }
        else
        {
            string appDataDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "LiveCenterWallpaper");
            Directory.CreateDirectory(appDataDir);
            ConfigPath = Path.Combine(appDataDir, "config.json");
        }
    }

    public AppConfig Load()
    {
        try
        {
            if (File.Exists(ConfigPath))
            {
                string json = File.ReadAllText(ConfigPath);
                var config = JsonSerializer.Deserialize<AppConfig>(json, JsonOptions);
                if (config != null)
                {
                    config.Normalize();
                    return config;
                }
            }
        }
        catch
        {
            // Fall back to defaults on corrupted config
        }

        var defaultConfig = new AppConfig();
        defaultConfig.Normalize();
        return defaultConfig;
    }

    public void Save(AppConfig config)
    {
        try
        {
            config.Normalize();
            string? dir = Path.GetDirectoryName(ConfigPath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            string json = JsonSerializer.Serialize(config, JsonOptions);
            File.WriteAllText(ConfigPath, json);
        }
        catch
        {
            // Avoid crashing on exit if disk is full or locked
        }
    }

    private static bool IsDirectoryWritable(string dir)
    {
        try
        {
            string probe = Path.Combine(dir, $".write_test_{Guid.NewGuid():N}.tmp");
            File.WriteAllText(probe, string.Empty);
            File.Delete(probe);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
