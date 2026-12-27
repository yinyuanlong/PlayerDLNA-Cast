using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PlayerDlna.Dlna;
using PlayerDlna.Playback;

namespace PlayerDlna;

// Backing data for the diagnostics window: what the service is doing, whether the firewall lets
// phones in, and a one-click diagnostics bundle for bug reports.
public partial class DiagnosticsViewModel : ObservableObject
{
    private const string LogFolderFallback = "PlayerDlna\\logs";

    private readonly DmrDevice _device;
    private readonly VlcPlayerHost _playerHost;
    private readonly AppSettingsStore _settingsStore;
    private readonly FileLog? _fileLog;
    private readonly Action<string> _log;

    [ObservableProperty] private string _serviceState = "";
    [ObservableProperty] private string _deviceName = "";
    [ObservableProperty] private string _endpoint = "";
    [ObservableProperty] private string _transportState = "";
    [ObservableProperty] private string _currentUrl = "";
    [ObservableProperty] private string _playerState = "";
    [ObservableProperty] private string _firewallStatus = "";
    [ObservableProperty] private bool _firewallOk;
    [ObservableProperty] private string _exportStatus = "";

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
        DeviceName = _device.FriendlyName;
        ServiceState = UiText.LocalizeServiceState(_device.ServiceState);
        Endpoint = _device.IpAddress is null
            ? UiText.NotStarted
            : $"http://{_device.IpAddress}:{_device.Port}";
        TransportState = _device.TransportState;
        PlayerState = _playerHost.State.ToString();
        CurrentUrl = string.IsNullOrWhiteSpace(_playerHost.CurrentUrl) ? "-" : _playerHost.CurrentUrl;

        var exe = Environment.ProcessPath ?? "";
        FirewallOk = Firewall.HasInboundAllowRule(exe);
        FirewallStatus = FirewallOk ? UiText.FirewallOk : UiText.FirewallBlocked;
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
        var sb = new StringBuilder();
        sb.AppendLine($"PlayerDlna {ApplicationInfo.Version} diagnostics  {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"OS:              {Environment.OSVersion.VersionString} ({(Environment.Is64BitOperatingSystem ? "x64" : "x86")})");
        sb.AppendLine($"Service:         {_device.ServiceState}");
        sb.AppendLine($"Endpoint:        {(_device.IpAddress is null ? "n/a" : $"http://{_device.IpAddress}:{_device.Port}/description.xml")}");
        sb.AppendLine($"Transport:       {_device.TransportState}");
        sb.AppendLine($"Player:          {_playerHost.State}");
        sb.AppendLine($"Media:           {_playerHost.CurrentUrl ?? "-"}");
        sb.AppendLine($"Firewall rule:   {(Firewall.HasInboundAllowRule(Environment.ProcessPath ?? "") ? "present" : "MISSING")}");
        sb.AppendLine("Adapters:");
        try
        {
            foreach (var adapter in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
            {
                foreach (var unicast in adapter.GetIPProperties().UnicastAddresses)
                {
                    if (unicast.Address.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork ||
                        System.Net.IPAddress.IsLoopback(unicast.Address))
                        continue;

                    sb.AppendLine($"  {adapter.Name,-40} {unicast.Address,-16} {adapter.NetworkInterfaceType} {adapter.OperationalStatus}");
                }
            }
        }
        catch (Exception ex)
        {
            sb.AppendLine($"  (unavailable: {ex.Message})");
        }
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
