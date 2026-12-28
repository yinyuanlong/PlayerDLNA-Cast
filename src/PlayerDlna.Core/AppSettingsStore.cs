using System.IO;
using System.Text.Json;
using PlayerDlna.Playback;

namespace PlayerDlna;

public sealed class AppSettingsStore
{
    private readonly object _sync = new();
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
        lock (_sync)
            return LoadUnlocked();
    }

    public void Save(PlayerDlnaSettings settings)
    {
        lock (_sync)
            SaveUnlocked(settings);
    }

    public PlayerDlnaSettings Update(Action<PlayerDlnaSettings> mutate)
    {
        lock (_sync)
        {
            var settings = LoadUnlocked();
            mutate(settings);
            Normalize(settings);
            SaveUnlocked(settings);
            return settings;
        }
    }

    public static PlaybackProfile ParsePlaybackProfile(string? value)
    {
        return Enum.TryParse<PlaybackProfile>(value, ignoreCase: true, out var profile) &&
               Enum.IsDefined(profile)
            ? profile
            : PlaybackProfile.StableContinuous;
    }

    private PlayerDlnaSettings LoadUnlocked()
    {
        try
        {
            if (!File.Exists(_settingsPath))
                return new PlayerDlnaSettings();

            var json = File.ReadAllText(_settingsPath);
            var settings = JsonSerializer.Deserialize<PlayerDlnaSettings>(json) ?? new PlayerDlnaSettings();
            Normalize(settings);
            return settings;
        }
        catch (Exception ex)
        {
            _log($"Settings load failed: {ex.Message}");
            return new PlayerDlnaSettings();
        }
    }

    private void SaveUnlocked(PlayerDlnaSettings settings)
    {
        try
        {
            Normalize(settings);
            var json = JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(_settingsPath, json);
        }
        catch (Exception ex)
        {
            _log($"Settings save failed: {ex.Message}");
        }
    }

    private static void Normalize(PlayerDlnaSettings settings)
    {
        settings.Volume = Math.Clamp(settings.Volume, 0, 100);
        settings.PlaybackProfile = ParsePlaybackProfile(settings.PlaybackProfile).ToString();
    }
}

public sealed class PlayerDlnaSettings
{
    public const int DefaultVolume = 80;

    public string? LastAudioSaveDirectory { get; set; }

    public int Volume { get; set; } = DefaultVolume;

    public string PlaybackProfile { get; set; } = nameof(Playback.PlaybackProfile.StableContinuous);

    // Tray mode: the window parks in the tray instead of exiting, and only shows while casting.
    public bool TrayMode { get; set; }
}
