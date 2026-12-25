using System.IO;
using System.Text.Json;

namespace PlayerDlna;

public sealed class AppSettingsStore
{
    private readonly string _settingsPath;
    private Action<string> _log;

    public AppSettingsStore(Action<string> log)
    {
        _log = log;
        _settingsPath = Path.Combine(AppContext.BaseDirectory, "PlayerDlna.settings.json");
    }

    public string SettingsPath => _settingsPath;

    public void SetLogger(Action<string> log)
    {
        _log = log;
    }

    public PlayerDlnaSettings Load()
    {
        try
        {
            if (!File.Exists(_settingsPath))
                return new PlayerDlnaSettings();

            var json = File.ReadAllText(_settingsPath);
            return JsonSerializer.Deserialize<PlayerDlnaSettings>(json) ?? new PlayerDlnaSettings();
        }
        catch (Exception ex)
        {
            _log($"Settings load failed: {ex.Message}");
            return new PlayerDlnaSettings();
        }
    }

    public void Save(PlayerDlnaSettings settings)
    {
        try
        {
            var json = JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(_settingsPath, json);
        }
        catch (Exception ex)
        {
            _log($"Settings save failed: {ex.Message}");
        }
    }
}

public sealed class PlayerDlnaSettings
{
    public string? LastAudioSaveDirectory { get; set; }

    // The adapter the renderer binds to; null/empty means automatic.
    public string? PreferredAdapterIp { get; set; }
}
