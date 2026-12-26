using CommunityToolkit.Mvvm.ComponentModel;
using PlayerDlna.Playback;

namespace PlayerDlna;

public sealed record PlaybackProfileOption(PlaybackProfile Profile, string Display);

public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly VlcPlayerHost _playerHost;
    private readonly AppSettingsStore _settingsStore;
    private bool _suppressProfileChanged;

    public IReadOnlyList<PlaybackProfileOption> PlaybackProfiles { get; } =
    [
        new(PlaybackProfile.StableContinuous, UiText.SettingsProfileStable),
        new(PlaybackProfile.FastStart, UiText.SettingsProfileFastStart)
    ];

    [ObservableProperty] private PlaybackProfileOption? _selectedPlaybackProfile;
    [ObservableProperty] private string _rememberedVolumeText = "80%";

    public SettingsViewModel(VlcPlayerHost playerHost, AppSettingsStore settingsStore)
    {
        _playerHost = playerHost;
        _settingsStore = settingsStore;
        Refresh();
    }

    public void Refresh()
    {
        _suppressProfileChanged = true;
        try
        {
            var settings = _settingsStore.Load();
            var profile = AppSettingsStore.ParsePlaybackProfile(settings.PlaybackProfile);
            SelectedPlaybackProfile = PlaybackProfiles.FirstOrDefault(p => p.Profile == profile) ?? PlaybackProfiles[0];
            RememberedVolumeText = $"{settings.Volume}%";
        }
        finally
        {
            _suppressProfileChanged = false;
        }
    }

    partial void OnSelectedPlaybackProfileChanged(PlaybackProfileOption? value)
    {
        if (_suppressProfileChanged || value is null)
            return;

        _settingsStore.Update(s => s.PlaybackProfile = value.Profile.ToString());
        _playerHost.UpdatePlaybackProfile(value.Profile);
    }
}
