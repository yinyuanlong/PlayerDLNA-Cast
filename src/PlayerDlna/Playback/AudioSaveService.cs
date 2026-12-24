using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;

namespace PlayerDlna.Playback;

public sealed class AudioSaveService
{
    private readonly Action<string> _log;

    public AudioSaveService(Action<string> log)
    {
        _log = log;
    }

    public async Task<AudioSaveResult> SaveAsync(
        AudioSaveRequest request,
        IProgress<AudioSaveProgress> progress,
        CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(request.OutputDirectory);

        var outputPath = GetAvailableOutputPath(request.OutputDirectory, request.BaseFileName, request.Format);
        var executablePath = FfmpegExecutableResolver.Resolve();

        progress.Report(new AudioSaveProgress(0, UiText.AudioSaveStarting));

        var psi = new ProcessStartInfo(executablePath)
        {
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            RedirectStandardInput = false,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        foreach (var arg in GetArguments(request.SourceUrl, outputPath, request.Format))
            psi.ArgumentList.Add(arg);

        using var process = new Process
        {
            StartInfo = psi,
            EnableRaisingEvents = true
        };

        try
        {
            process.Start();
        }
        catch (Exception ex)
        {
            var message = UiText.AudioSaveStartFailed(ex.Message);
            _log($"Audio save failed to start '{executablePath}': {ex.Message}");
            return new AudioSaveResult(false, outputPath, message);
        }

        _log($"Audio save started: {request.SourceUrl} -> {outputPath}");

        var stderrTask = PumpProgressAsync(process, request.DurationMs, progress, cancellationToken);
        var stdoutTask = DrainAsync(process.StandardOutput, cancellationToken);

        try
        {
            await process.WaitForExitAsync(cancellationToken);
            await Task.WhenAll(stderrTask, stdoutTask);
        }
        catch (OperationCanceledException)
        {
            KillProcess(process);
            TryDeletePartialFile(outputPath);
            var message = UiText.AudioSaveCanceled;
            _log("Audio save canceled.");
            return new AudioSaveResult(false, outputPath, message);
        }

        if (process.ExitCode == 0 && File.Exists(outputPath))
        {
            progress.Report(new AudioSaveProgress(100, UiText.AudioSaveCompleted(outputPath)));
            _log($"Audio save completed: {outputPath}");
            return new AudioSaveResult(true, outputPath, UiText.AudioSaveCompleted(outputPath));
        }

        TryDeletePartialFile(outputPath);
        var errorMessage = UiText.AudioSaveFailed(process.ExitCode);
        _log($"Audio save failed with exit code {process.ExitCode}.");
        return new AudioSaveResult(false, outputPath, errorMessage);
    }

    public static string GetDefaultBaseFileName(string sourceUrl)
    {
        try
        {
            if (Uri.TryCreate(sourceUrl, UriKind.Absolute, out var uri))
            {
                var name = Path.GetFileNameWithoutExtension(uri.LocalPath);
                if (!string.IsNullOrWhiteSpace(name))
                    return SanitizeFileName(Uri.UnescapeDataString(name));
            }
        }
        catch
        {
        }

        return "audio_" + DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
    }

    private static IEnumerable<string> GetArguments(string sourceUrl, string outputPath, AudioSaveFormat format)
    {
        var args = new List<string>
        {
            "-hide_banner",
            "-loglevel",
            "warning",
            "-nostdin",
            "-y",
            "-reconnect",
            "1",
            "-reconnect_streamed",
            "1",
            "-reconnect_on_network_error",
            "1",
            "-reconnect_delay_max",
            "2",
            "-i",
            sourceUrl,
            "-vn",
            "-sn",
            "-dn",
            "-map",
            "0:a:0"
        };

        args.AddRange(format switch
        {
            AudioSaveFormat.Mp3 =>
            [
                "-c:a", "libmp3lame",
                "-b:a", "320k",
                "-ar", "48000"
            ],
            AudioSaveFormat.Aac =>
            [
                "-c:a", "aac",
                "-b:a", "256k",
                "-ar", "48000",
                "-f", "adts"
            ],
            AudioSaveFormat.Flac =>
            [
                "-c:a", "flac",
                "-compression_level", "5"
            ],
            AudioSaveFormat.Wav =>
            [
                "-c:a", "pcm_s16le"
            ],
            AudioSaveFormat.Ogg =>
            [
                "-c:a", "libvorbis",
                "-q:a", "8"
            ],
            _ => throw new ArgumentOutOfRangeException(nameof(format), format, null)
        });

        args.AddRange(["-progress", "pipe:2", outputPath]);
        return args;
    }

    private static async Task PumpProgressAsync(
        Process process,
        long durationMs,
        IProgress<AudioSaveProgress> progress,
        CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            var line = await process.StandardError.ReadLineAsync(cancellationToken);
            if (line is null)
                break;

            if (string.IsNullOrWhiteSpace(line))
                continue;

            var parsedPercent = TryParseProgressPercent(line, durationMs);
            if (parsedPercent is not null)
            {
                progress.Report(new AudioSaveProgress(parsedPercent, UiText.AudioSaveInProgress(parsedPercent.Value)));
                continue;
            }

            if (line.StartsWith("progress=end", StringComparison.OrdinalIgnoreCase))
                progress.Report(new AudioSaveProgress(100, UiText.AudioSaveFinalizing));
        }
    }

    private static double? TryParseProgressPercent(string line, long durationMs)
    {
        if (durationMs <= 0 || !line.StartsWith("out_time_ms=", StringComparison.OrdinalIgnoreCase))
            return null;

        var valueText = line["out_time_ms=".Length..].Trim();
        if (!long.TryParse(valueText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var microseconds))
            return null;

        var outputMs = microseconds / 1000.0;
        return Math.Clamp(outputMs / durationMs * 100.0, 0, 99.9);
    }

    private static async Task DrainAsync(StreamReader reader, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            var line = await reader.ReadLineAsync(cancellationToken);
            if (line is null)
                break;
        }
    }

    private static string GetAvailableOutputPath(string directory, string baseFileName, AudioSaveFormat format)
    {
        var extension = GetExtension(format);
        var cleanBaseName = SanitizeFileName(baseFileName);
        var candidate = Path.Combine(directory, cleanBaseName + extension);
        if (!File.Exists(candidate))
            return candidate;

        for (var i = 1; i < 1000; i++)
        {
            candidate = Path.Combine(directory, $"{cleanBaseName}_{i}{extension}");
            if (!File.Exists(candidate))
                return candidate;
        }

        return Path.Combine(directory, $"{cleanBaseName}_{DateTime.Now:yyyyMMdd_HHmmss}{extension}");
    }

    private static string GetExtension(AudioSaveFormat format)
    {
        return format switch
        {
            AudioSaveFormat.Mp3 => ".mp3",
            AudioSaveFormat.Aac => ".aac",
            AudioSaveFormat.Flac => ".flac",
            AudioSaveFormat.Wav => ".wav",
            AudioSaveFormat.Ogg => ".ogg",
            _ => throw new ArgumentOutOfRangeException(nameof(format), format, null)
        };
    }

    private static string SanitizeFileName(string fileName)
    {
        var sanitized = Regex.Replace(fileName.Trim(), $"[{Regex.Escape(new string(Path.GetInvalidFileNameChars()))}]", "_");
        return string.IsNullOrWhiteSpace(sanitized) ? "audio" : sanitized;
    }

    private static void KillProcess(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch
        {
        }
    }

    private static void TryDeletePartialFile(string outputPath)
    {
        try
        {
            if (File.Exists(outputPath))
                File.Delete(outputPath);
        }
        catch
        {
        }
    }
}
