using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace PlayerDlna.Playback;

public sealed class FfmpegRelaySession : IDisposable
{
    private readonly string _sourceUrl;
    private readonly Action<string> _log;
    private readonly CancellationTokenSource _cts = new();
    private readonly TcpListener _listener;
    private readonly Task _listenTask;
    private readonly object _processLock = new();

    private Process? _process;
    private Task? _stderrTask;
    private int _servedClients;
    private bool _disposed;

    public string LocalUrl { get; }

    public FfmpegRelaySession(string sourceUrl, Action<string> log)
    {
        _sourceUrl = sourceUrl;
        _log = log;

        var port = GetAvailableLoopbackPort();
        _listener = new TcpListener(IPAddress.Loopback, port);
        _listener.Start();
        LocalUrl = $"http://127.0.0.1:{port}/live.ts";
        _listenTask = Task.Run(ListenAsync);
    }

    private async Task ListenAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            try
            {
                var client = await _listener.AcceptTcpClientAsync(_cts.Token);
                _ = Task.Run(() => HandleClientAsync(client), _cts.Token);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (Exception ex)
            {
                _log($"FFmpeg relay listener error: {ex.Message}");
            }
        }
    }

    private async Task HandleClientAsync(TcpClient client)
    {
        using var _ = client;

        try
        {
            using var stream = client.GetStream();
            using var reader = new StreamReader(stream, Encoding.ASCII, false, 4096, leaveOpen: true);

            var requestLine = await reader.ReadLineAsync();
            if (string.IsNullOrWhiteSpace(requestLine))
                return;

            var parts = requestLine.Split(' ');
            if (parts.Length < 2 || !string.Equals(parts[0], "GET", StringComparison.OrdinalIgnoreCase))
            {
                await WriteSimpleResponseAsync(stream, 405, "Method Not Allowed", "Only GET is supported.");
                return;
            }

            while (true)
            {
                var headerLine = await reader.ReadLineAsync();
                if (string.IsNullOrEmpty(headerLine))
                    break;
            }

            if (Interlocked.Increment(ref _servedClients) != 1)
            {
                await WriteSimpleResponseAsync(stream, 409, "Conflict", "Relay already has an active client.");
                return;
            }

            await stream.WriteAsync(Encoding.ASCII.GetBytes(
                "HTTP/1.1 200 OK\r\n" +
                "Content-Type: video/mp2t\r\n" +
                "Connection: close\r\n" +
                "\r\n"));
            await stream.FlushAsync();

            using var process = StartRelayProcess();
            using var stdout = process.StandardOutput.BaseStream;

            _log($"FFmpeg relay started for {_sourceUrl}");
            await stdout.CopyToAsync(stream, 64 * 1024, _cts.Token);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            _log($"FFmpeg relay client error: {ex.Message}");
        }
        finally
        {
            StopProcess();
        }
    }

    private Process StartRelayProcess()
    {
        lock (_processLock)
        {
            StopProcess();

            var executablePath = FfmpegExecutableResolver.Resolve();
            var psi = new ProcessStartInfo(executablePath)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = false,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            foreach (var arg in GetArguments(_sourceUrl))
                psi.ArgumentList.Add(arg);

            var process = new Process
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
                _log($"FFmpeg relay failed to start '{executablePath}': {ex.Message}");
                throw;
            }

            _process = process;
            _stderrTask = Task.Run(() => PumpStderrAsync(process, _cts.Token), _cts.Token);
            _log($"FFmpeg relay executable: {executablePath}");
            return process;
        }
    }

    private static IEnumerable<string> GetArguments(string sourceUrl)
    {
        return
        [
            "-hide_banner",
            "-loglevel",
            "warning",
            "-fflags",
            "+genpts+discardcorrupt",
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
            "-map",
            "0:v:0?",
            "-map",
            "0:a:0?",
            "-dn",
            "-sn",
            "-c",
            "copy",
            "-mpegts_flags",
            "+resend_headers",
            "-muxpreload",
            "0",
            "-muxdelay",
            "0",
            "-max_interleave_delta",
            "0",
            "-f",
            "mpegts",
            "pipe:1"
        ];
    }

    private async Task PumpStderrAsync(Process process, CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested && !process.StandardError.EndOfStream)
            {
                var line = await process.StandardError.ReadLineAsync(cancellationToken);
                if (string.IsNullOrWhiteSpace(line))
                    continue;

                _log($"FFmpeg relay: {line}");
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            _log($"FFmpeg stderr pump error: {ex.Message}");
        }
    }

    private void StopProcess()
    {
        lock (_processLock)
        {
            if (_process is null)
                return;

            try
            {
                if (!_process.HasExited)
                    _process.Kill(entireProcessTree: true);
            }
            catch
            {
            }

            try
            {
                _process.Dispose();
            }
            catch
            {
            }

            _process = null;
            _stderrTask = null;
        }
    }

    private static async Task WriteSimpleResponseAsync(NetworkStream stream, int statusCode, string statusText, string body)
    {
        var bodyBytes = Encoding.UTF8.GetBytes(body);
        var header =
            $"HTTP/1.1 {statusCode} {statusText}\r\n" +
            "Content-Type: text/plain; charset=utf-8\r\n" +
            $"Content-Length: {bodyBytes.Length}\r\n" +
            "Connection: close\r\n" +
            "\r\n";

        await stream.WriteAsync(Encoding.ASCII.GetBytes(header));
        await stream.WriteAsync(bodyBytes);
        await stream.FlushAsync();
    }

    private static int GetAvailableLoopbackPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _cts.Cancel();

        try
        {
            _listener.Stop();
        }
        catch
        {
        }

        StopProcess();

        try
        {
            _listenTask.Wait(TimeSpan.FromSeconds(2));
        }
        catch
        {
        }

        _cts.Dispose();
    }
}
