using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PlayerDlna.Dlna;
using PlayerDlna.Playback;

namespace PlayerDlna;

public sealed record AdapterOption(string Display, string? Ip);

// Backing data for the diagnostics window: what the service is doing, which adapter it binds to,
// whether the firewall lets phones in, and a one-click diagnostics bundle for bug reports.
public partial class DiagnosticsViewModel : ObservableObject
{
    private const string LogFolderFallback = "PlayerDlna\\logs";

    private readonly DmrDevice _device;
    private readonly VlcPlayerHost _playerHost;
    private readonly AppSettingsStore _settingsStore;
    private readonly FileLog? _fileLog;
    private readonly Action<string> _log;
    private bool _suppressAdapterChanged;

    [ObservableProperty] private string _serviceState = "";
    [ObservableProperty] private string _deviceName = "";
    [ObservableProperty] private string _endpoint = "";
    [ObservableProperty] private string _transportState = "";
    [ObservableProperty] private string _currentUrl = "";
    [ObservableProperty] private string _playerState = "";
    [ObservableProperty] private string _firewallStatus = "";
    [ObservableProperty] private bool _firewallOk;
    [ObservableProperty] private AdapterOption? _selectedAdapter;
    [ObservableProperty] private string _exportStatus = "";

    public ObservableCollection<AdapterOption> Adapters { get; } = [];

    public DiagnosticsViewModel(
        DmrDevice device,
        VlcPlayerHost playerHost,
        AppSettingsStore settingsStore,
        FileLog? fileLog,
        Action<string> log)
    {
        _device = device;
        _playerHost = playerHost;
        _settingsStore = settingsStore;
        _fileLog = fileLog;
        _log = log;
        Refresh();
    }

    [RelayCommand]
    public void Refresh()
    {
        _suppressAdapterChanged = true;
        try
        {
            DeviceName = _device.FriendlyName;
            ServiceState = UiText.LocalizeServiceState(_device.ServiceState);
            Endpoint = _device.IpAddress is null
                ? UiText.NotStarted
                : $"http://{_device.IpAddress}:{_device.Port}";
            TransportState = _device.TransportState;
            PlayerState = _playerHost.State.ToString();
            CurrentUrl = string.IsNullOrWhiteSpace(_playerHost.CurrentUrl) ? "-" : _playerHost.CurrentUrl;

            Adapters.Clear();
            Adapters.Add(new AdapterOption(UiText.AdapterAuto, null));
            foreach (var adapter in NetworkAdapters.ListIpv4().Where(a => a.Status == System.Net.NetworkInformation.OperationalStatus.Up))
                Adapters.Add(new AdapterOption($"{adapter.Name}  ({adapter.Address})", adapter.Address));

            var preferred = _settingsStore.Load().PreferredAdapterIp;
            SelectedAdapter = Adapters.FirstOrDefault(a => a.Ip == preferred) ?? Adapters[0];

            var exe = Environment.ProcessPath ?? "";
            FirewallOk = Firewall.HasInboundAllowRule(exe);
            FirewallStatus = FirewallOk ? UiText.FirewallOk : UiText.FirewallBlocked;
        }
        finally
        {
            _suppressAdapterChanged = false;
        }
    }

    partial void OnSelectedAdapterChanged(AdapterOption? value)
    {
        if (_suppressAdapterChanged || value is null)
            return;

        var settings = _settingsStore.Load();
        if (settings.PreferredAdapterIp == value.Ip)
            return;

        settings.PreferredAdapterIp = value.Ip;
        _settingsStore.Save(settings);
        _device.SetPreferredIpAddress(value.Ip);
    }

    [RelayCommand]
    private void FixFirewall()
    {
        var executable = Environment.ProcessPath;
        if (executable is null || FirewallOk)
            return;

        _log("diagnostics: firewall fix requested");
        Firewall.AddAllowRule(executable, _log);

        // The UAC dialog and netsh run out of process; re-check shortly afterwards.
        _ = Task.Run(async () =>
        {
            await Task.Delay(4000);
            var application = System.Windows.Application.Current;
            application?.Dispatcher.BeginInvoke(Refresh);
        });
    }

    [RelayCommand]
    private void OpenLogFolder()
    {
        var directory = _fileLog?.DirectoryPath;
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
            directory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), LogFolderFallback);

        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{directory}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _log($"diagnostics: opening log folder failed: {ex.Message}");
        }
    }

    [RelayCommand]
    private void ExportDiagnostics()
    {
        try
        {
            var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            var archivePath = Path.Combine(desktop, $"PlayerDlna-diagnostics-{DateTime.Now:yyyyMMdd-HHmmss}.zip");

            using (var archive = ZipFile.Open(archivePath, ZipArchiveMode.Create))
            {
                if (_fileLog is not null)
                {
                    foreach (var file in _fileLog.ListFiles())
                        archive.CreateEntryFromFile(file, Path.GetFileName(file));
                }

                var settingsPath = _settingsStore.SettingsPath;
                if (File.Exists(settingsPath))
                    archive.CreateEntryFromFile(settingsPath, Path.GetFileName(settingsPath));

                var summary = archive.CreateEntry("diagnostics.txt");
                using var writer = new StreamWriter(summary.Open(), Encoding.UTF8);
                writer.Write(BuildSummary());
            }

            ExportStatus = UiText.DiagnosticsExported(archivePath);
            _log($"diagnostics: exported {archivePath}");

            try
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{archivePath}\"") { UseShellExecute = true });
            }
            catch
            {
            }
        }
        catch (Exception ex)
        {
            ExportStatus = $"Export failed: {ex.Message}";
            _log($"diagnostics: export failed: {ex.Message}");
        }
    }

    private string BuildSummary()
    {
        var settings = _settingsStore.Load();
        var sb = new StringBuilder();
        sb.AppendLine($"PlayerDlna {ApplicationInfo.Version} diagnostics  {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"OS:              {Environment.OSVersion.VersionString} ({(Environment.Is64BitOperatingSystem ? "x64" : "x86")})");
        sb.AppendLine($"Service:         {_device.ServiceState}");
        sb.AppendLine($"Endpoint:        {(_device.IpAddress is null ? "n/a" : $"http://{_device.IpAddress}:{_device.Port}/description.xml")}");
        sb.AppendLine($"Transport:       {_device.TransportState}");
        sb.AppendLine($"Player:          {_playerHost.State}");
        sb.AppendLine($"Media:           {_playerHost.CurrentUrl ?? "-"}");
        sb.AppendLine($"Adapter pref:    {settings.PreferredAdapterIp ?? "automatic"}");
        sb.AppendLine($"Firewall rule:   {(Firewall.HasInboundAllowRule(Environment.ProcessPath ?? "") ? "present" : "MISSING")}");
        sb.AppendLine("Adapters:");
        foreach (var adapter in NetworkAdapters.ListIpv4())
            sb.AppendLine($"  {adapter.Name,-40} {adapter.Address,-16} {adapter.Type} {adapter.Status}");
        sb.AppendLine();

        var logPath = _fileLog?.CurrentFilePath;
        if (logPath is not null && File.Exists(logPath))
        {
            sb.AppendLine($"--- last 60 log lines ({Path.GetFileName(logPath)}) ---");
            try
            {
                var lines = File.ReadAllLines(logPath);
                foreach (var line in lines.Skip(Math.Max(0, lines.Length - 60)))
                    sb.AppendLine(line);
            }
            catch (Exception ex)
            {
                sb.AppendLine($"(log tail unavailable: {ex.Message})");
            }
        }

        return sb.ToString();
    }
}
