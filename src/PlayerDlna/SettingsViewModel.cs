using CommunityToolkit.Mvvm.ComponentModel;
using PlayerDlna.Playback;

namespace PlayerDlna;

public sealed record PlaybackProfileOption(PlaybackProfile Profile, string Display);

public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly VlcPlayerHost _playerHost;
    private readonly AppSettingsStore _settingsStore;
    private bool _loadingUi;

    public IReadOnlyList<PlaybackProfileOption> PlaybackProfiles { get; } =
    [
        new(PlaybackProfile.StableContinuous, UiText.SettingsProfileStable),
        new(PlaybackProfile.FastStart, UiText.SettingsProfileFastStart)
    ];

    [ObservableProperty] private PlaybackProfileOption? _selectedPlaybackProfile;
    [ObservableProperty] private string _rememberedVolumeText = "80%";
    [ObservableProperty] private bool _autoStartEnabled;
    [ObservableProperty] private bool _trayModeEnabled;

    public SettingsViewModel(VlcPlayerHost playerHost, AppSettingsStore settingsStore)
    {
        _playerHost = playerHost;
        _settingsStore = settingsStore;
        Refresh();
    }

    public void Refresh()
    {
        _loadingUi = true;
        try
        {
            var settings = _settingsStore.Load();
            var profile = AppSettingsStore.ParsePlaybackProfile(settings.PlaybackProfile);
            SelectedPlaybackProfile = PlaybackProfiles.FirstOrDefault(p => p.Profile == profile) ?? PlaybackProfiles[0];
            RememberedVolumeText = $"{settings.Volume}%";
            // The registry is the single source of truth for auto-start (an entry with a stale
            // exe path counts as off, so re-checking the box refreshes the path).
            AutoStartEnabled = AutoStart.IsEnabled();
            TrayModeEnabled = settings.TrayMode;
        }
        finally
        {
            _loadingUi = false;
        }
    }

    partial void OnSelectedPlaybackProfileChanged(PlaybackProfileOption? value)
    {
        if (_loadingUi || value is null)
            return;

        _settingsStore.Update(s => s.PlaybackProfile = value.Profile.ToString());
        _playerHost.UpdatePlaybackProfile(value.Profile);
    }

    partial void OnAutoStartEnabledChanged(bool value)
    {
        if (_loadingUi)
            return;

        AutoStart.SetEnabled(value);
    }

    partial void OnTrayModeEnabledChanged(bool value)
    {
        if (_loadingUi)
            return;

        _settingsStore.Update(s => s.TrayMode = value);
    }
}
