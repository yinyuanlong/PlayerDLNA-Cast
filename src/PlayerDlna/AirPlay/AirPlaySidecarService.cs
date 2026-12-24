using System.Diagnostics;
using System.IO;

namespace PlayerDlna.AirPlay;

public sealed class AirPlaySidecarService : IDisposable
{
    private const string DefaultFriendlyName = "PlayerDlna-AirPlay";
    private const string DefaultExtraArguments = "-d -hls 3";
    private const string PathEnvironmentVariable = "PLAYERDLNA_UXPLAY_PATH";
    private const string ArgumentsEnvironmentVariable = "PLAYERDLNA_UXPLAY_ARGS";

    private readonly object _sync = new();
    private Process? _process;
    private bool _disposed;
    private string _status = "Not started";

    public event Action<string>? Log;
    public event Action<string>? StatusChanged;

    public string FriendlyName { get; }
    public string? ExecutablePath { get; }
    public IReadOnlyList<string> ExtraArguments { get; }
    public string Status => _status;
    public bool IsAvailable => !string.IsNullOrWhiteSpace(ExecutablePath) && IsRuntimeComplete(ExecutablePath);
    public bool IsRunning => _process is { HasExited: false };

    public AirPlaySidecarService(string? friendlyName = null, string? executablePath = null)
    {
        FriendlyName = string.IsNullOrWhiteSpace(friendlyName) ? DefaultFriendlyName : friendlyName;
        ExecutablePath = ResolveExecutablePath(executablePath);
        ExtraArguments = ResolveExtraArguments();
    }

    public void Start()
    {
        lock (_sync)
        {
            ThrowIfDisposed();

            if (IsRunning)
                return;

            if (string.IsNullOrWhiteSpace(ExecutablePath))
            {
                UpdateStatus("Unavailable");
                OnLog($"AirPlay sidecar unavailable. Set {PathEnvironmentVariable} or install uxplay-windows.exe.");
                return;
            }

            var startInfo = new ProcessStartInfo
            {
                FileName = ExecutablePath,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = false,
                CreateNoWindow = true
            };

            startInfo.ArgumentList.Add("-n");
            startInfo.ArgumentList.Add(FriendlyName);
            foreach (var argument in ExtraArguments)
                startInfo.ArgumentList.Add(argument);

            var process = new Process
            {
                StartInfo = startInfo,
                EnableRaisingEvents = true
            };

            process.OutputDataReceived += (_, e) =>
            {
                if (!string.IsNullOrWhiteSpace(e.Data))
                    OnLog($"AirPlay: {e.Data}");
            };
            process.ErrorDataReceived += (_, e) =>
            {
                if (!string.IsNullOrWhiteSpace(e.Data))
                    OnLog($"AirPlay: {e.Data}");
            };
            process.Exited += (_, _) =>
            {
                var exitCode = TryGetExitCode(process);
                UpdateStatus(exitCode is null ? "Stopped" : $"Stopped ({exitCode})");
                OnLog(exitCode is null
                    ? "AirPlay sidecar stopped"
                    : $"AirPlay sidecar exited with code {exitCode}");
            };

            if (!process.Start())
                throw new InvalidOperationException("Failed to start AirPlay sidecar.");

            _process = process;
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            UpdateStatus("Running");
            OnLog($"AirPlay sidecar started: {ExecutablePath}");
            OnLog($"AirPlay receiver name: {FriendlyName}");
            if (ExtraArguments.Count > 0)
                OnLog($"AirPlay extra arguments: {string.Join(' ', ExtraArguments)}");
        }
    }

    public void Stop()
    {
        lock (_sync)
        {
            if (_process is null)
            {
                UpdateStatus(IsAvailable ? "Stopped" : "Unavailable");
                return;
            }

            try
            {
                if (!_process.HasExited)
                    _process.Kill(entireProcessTree: true);
            }
            catch (Exception ex)
            {
                OnLog($"AirPlay sidecar stop error: {ex.Message}");
            }
            finally
            {
                try
                {
                    _process.Dispose();
                }
                catch
                {
                }

                _process = null;
                UpdateStatus(IsAvailable ? "Stopped" : "Unavailable");
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        Stop();
    }

    private static string? ResolveExecutablePath(string? explicitPath)
    {
        var candidates = new[]
        {
            explicitPath,
            Environment.GetEnvironmentVariable(PathEnvironmentVariable),
            Path.Combine(AppContext.BaseDirectory, "tools", "uxplay", "uxplay-windows.exe"),
            Path.Combine(AppContext.BaseDirectory, "uxplay-windows.exe"),
            Path.Combine(AppContext.BaseDirectory, "tools", "uxplay-windows", "uxplay-windows.exe")
        };

        return candidates
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(path => Path.GetFullPath(path!))
            .FirstOrDefault(File.Exists);
    }

    private static bool IsRuntimeComplete(string? executablePath)
    {
        if (string.IsNullOrWhiteSpace(executablePath) || !File.Exists(executablePath))
            return false;

        var directory = Path.GetDirectoryName(executablePath);
        if (string.IsNullOrWhiteSpace(directory))
            return false;

        var requiredPaths = new[]
        {
            Path.Combine(directory, "dnssd.dll"),
            Path.Combine(directory, "mDNSResponder.exe"),
            Path.Combine(directory, "Qt6Core.dll"),
            Path.Combine(directory, "Qt6Network.dll"),
            Path.Combine(directory, "platforms", "qwindows.dll")
        };

        return requiredPaths.All(File.Exists);
    }

    private static string[] ResolveExtraArguments()
    {
        var configuredArguments = Environment.GetEnvironmentVariable(ArgumentsEnvironmentVariable);
        return SplitArguments(string.IsNullOrWhiteSpace(configuredArguments)
            ? DefaultExtraArguments
            : configuredArguments);
    }

    private static string[] SplitArguments(string? arguments)
    {
        if (string.IsNullOrWhiteSpace(arguments))
            return [];

        var result = new List<string>();
        var current = new StringWriter();
        var inQuotes = false;

        foreach (var ch in arguments)
        {
            if (ch == '"')
            {
                inQuotes = !inQuotes;
                continue;
            }

            if (char.IsWhiteSpace(ch) && !inQuotes)
            {
                FlushCurrentArgument(result, current);
                continue;
            }

            current.Write(ch);
        }

        FlushCurrentArgument(result, current);
        return [.. result];
    }

    private static void FlushCurrentArgument(ICollection<string> result, StringWriter current)
    {
        var value = current.ToString();
        if (!string.IsNullOrWhiteSpace(value))
            result.Add(value);

        current.GetStringBuilder().Clear();
    }

    private static int? TryGetExitCode(Process process)
    {
        try
        {
            return process.ExitCode;
        }
        catch
        {
            return null;
        }
    }

    private void UpdateStatus(string status)
    {
        _status = status;
        StatusChanged?.Invoke(status);
    }

    private void OnLog(string message)
    {
        Log?.Invoke($"[{DateTime.Now:HH:mm:ss}] {message}");
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }
}
