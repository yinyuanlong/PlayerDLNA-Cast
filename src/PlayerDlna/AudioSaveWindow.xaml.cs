using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PlayerDlna.Playback;
using Forms = System.Windows.Forms;

namespace PlayerDlna;

public partial class AudioSaveWindow : Window
{
    public AudioSaveWindow(AudioSaveWindowViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
        viewModel.RequestClose += (_, _) => Close();
    }
}

public partial class AudioSaveWindowViewModel : ObservableObject
{
    private readonly AudioSaveService _audioSaveService;
    private readonly AppSettingsStore _settingsStore;
    private readonly string _sourceUrl;
    private readonly string _baseFileName;
    private readonly long _durationMs;
    private CancellationTokenSource? _saveCts;

    [ObservableProperty] private AudioSaveFormatOption _selectedFormat;
    [ObservableProperty] private string _outputDirectory;
    [ObservableProperty] private double _progressPercent;
    [ObservableProperty] private bool _isProgressIndeterminate;
    [ObservableProperty] private string _statusText = UiText.ReadyToSaveAudio;
    [ObservableProperty] private bool _isSaving;

    public event EventHandler? RequestClose;

    public AudioSaveWindowViewModel(
        AudioSaveService audioSaveService,
        AppSettingsStore settingsStore,
        string sourceUrl,
        string initialDirectory,
        long durationMs)
    {
        _audioSaveService = audioSaveService;
        _settingsStore = settingsStore;
        _sourceUrl = sourceUrl;
        _baseFileName = AudioSaveService.GetDefaultBaseFileName(sourceUrl);
        _durationMs = durationMs;

        Formats =
        [
            new AudioSaveFormatOption(AudioSaveFormat.Mp3, "MP3"),
            new AudioSaveFormatOption(AudioSaveFormat.Aac, "AAC"),
            new AudioSaveFormatOption(AudioSaveFormat.Flac, "FLAC"),
            new AudioSaveFormatOption(AudioSaveFormat.Wav, "WAV"),
            new AudioSaveFormatOption(AudioSaveFormat.Ogg, "OGG")
        ];

        _selectedFormat = Formats[0];
        _outputDirectory = initialDirectory;
    }

    public ObservableCollection<AudioSaveFormatOption> Formats { get; }

    public bool IsNotSaving => !IsSaving;

    partial void OnIsSavingChanged(bool value)
    {
        OnPropertyChanged(nameof(IsNotSaving));
        SaveCommand.NotifyCanExecuteChanged();
        BrowseCommand.NotifyCanExecuteChanged();
    }

    partial void OnOutputDirectoryChanged(string value)
    {
        SaveCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(CanBrowse))]
    private void Browse()
    {
        using var dialog = new Forms.FolderBrowserDialog
        {
            Description = UiText.SelectAudioSaveDirectory,
            UseDescriptionForTitle = true,
            SelectedPath = Directory.Exists(OutputDirectory)
                ? OutputDirectory
                : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
        };

        if (dialog.ShowDialog() == Forms.DialogResult.OK && !string.IsNullOrWhiteSpace(dialog.SelectedPath))
            OutputDirectory = dialog.SelectedPath;
    }

    private bool CanBrowse()
    {
        return !IsSaving;
    }

    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task SaveAsync()
    {
        if (!Directory.Exists(OutputDirectory))
        {
            StatusText = UiText.AudioSaveInvalidDirectory;
            return;
        }

        IsSaving = true;
        ProgressPercent = 0;
        IsProgressIndeterminate = _durationMs <= 0;
        _saveCts = new CancellationTokenSource();

        var settings = _settingsStore.Load();
        settings.LastAudioSaveDirectory = OutputDirectory;
        _settingsStore.Save(settings);

        var progress = new Progress<AudioSaveProgress>(UpdateProgress);
        var request = new AudioSaveRequest(_sourceUrl, OutputDirectory, _baseFileName, SelectedFormat.Format, _durationMs);

        try
        {
            var result = await Task.Run(() => _audioSaveService.SaveAsync(request, progress, _saveCts.Token));
            StatusText = result.Message;
            if (result.Success)
            {
                ProgressPercent = 100;
                IsProgressIndeterminate = false;
            }
        }
        finally
        {
            IsSaving = false;
            _saveCts.Dispose();
            _saveCts = null;
        }
    }

    private bool CanSave()
    {
        return !IsSaving && !string.IsNullOrWhiteSpace(OutputDirectory);
    }

    [RelayCommand]
    private void Cancel()
    {
        if (IsSaving)
        {
            _saveCts?.Cancel();
            return;
        }

        RequestClose?.Invoke(this, EventArgs.Empty);
    }

    private void UpdateProgress(AudioSaveProgress progress)
    {
        if (progress.Percent is { } percent)
        {
            ProgressPercent = percent;
            IsProgressIndeterminate = false;
        }

        StatusText = progress.Status;
    }
}

public sealed record AudioSaveFormatOption(AudioSaveFormat Format, string DisplayName)
{
    public override string ToString()
    {
        return DisplayName;
    }
}
