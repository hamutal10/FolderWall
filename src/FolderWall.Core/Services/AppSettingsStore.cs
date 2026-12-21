using System.Text.Json;
using FolderWall.Core.Models;

namespace FolderWall.Core.Services;

public sealed class AppSettingsStore
{
    private readonly string _settingsPath;
    private readonly object _gate = new();
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public AppSettingsStore(string settingsPath)
    {
        _settingsPath = settingsPath;
    }

    public AppSettings Load()
    {
        lock (_gate)
        {
            try
            {
                if (!File.Exists(_settingsPath))
                {
                    return new AppSettings();
                }

                var json = File.ReadAllText(_settingsPath);
                var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                if (loaded is null)
                {
                    return new AppSettings();
                }

                if (string.IsNullOrWhiteSpace(loaded.ProtectedFolder))
                {
                    loaded.ProtectedFolder = FirewallConstants.DefaultProtectedFolder;
                }

                if (loaded.PeriodicScanSeconds < 30)
                {
                    loaded.PeriodicScanSeconds = 300;
                }

                return loaded;
            }
            catch (Exception)
            {
                // Un file di impostazioni corrotto non deve impedire l'avvio.
                try
                {
                    if (File.Exists(_settingsPath))
                    {
                        File.Copy(_settingsPath, _settingsPath + ".invalid", overwrite: true);
                    }
                }
                catch
                {
                    // Best effort.
                }
                return new AppSettings();
            }
        }
    }

    public void Save(AppSettings settings)
    {
        lock (_gate)
        {
            var directory = Path.GetDirectoryName(_settingsPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var json = JsonSerializer.Serialize(settings, JsonOptions);
            var temp = _settingsPath + ".tmp";
            File.WriteAllText(temp, json);
            File.Move(temp, _settingsPath, overwrite: true);
        }
    }
}
