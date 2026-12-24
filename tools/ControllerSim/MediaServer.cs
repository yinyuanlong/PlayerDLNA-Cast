using System.Net;
using System.Net.Sockets;
using System.Text;

namespace PlayerDlna.ControllerSim;

/// Serves in-memory files over HTTP with Range support, standing in for the media server a
/// casting app runs on the phone. Plain TcpListener: no URL reservation, any local address.
internal sealed class MediaServer : IAsyncDisposable
{
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _acceptLoop;
    private readonly Dictionary<string, byte[]> _files = new(StringComparer.OrdinalIgnoreCase);

    public Uri BaseUri { get; }

    private MediaServer(TcpListener listener, Uri baseUri)
    {
        _listener = listener;
        BaseUri = baseUri;
        _acceptLoop = Task.Run(AcceptLoopAsync);
    }

    public static MediaServer Start(IPAddress address, int port = 0)
    {
        var listener = new TcpListener(address, port);
        listener.Start();
        var actualPort = ((IPEndPoint)listener.LocalEndpoint).Port;
        return new MediaServer(listener, new Uri($"http://{address}:{actualPort}/"));
    }

    public Uri AddFile(string path, byte[] content)
    {
        _files[path] = content;
        return new Uri(BaseUri, path);
    }

    private async Task AcceptLoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(_cts.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (ObjectDisposedException)
            {
                return;
            }
            catch (SocketException)
            {
                continue;
            }

            _ = Task.Run(() => HandleAsync(client));
        }
    }

    private async Task HandleAsync(TcpClient client)
    {
        using var _ = client;
        try
        {
            var stream = client.GetStream();
            var head = new StringBuilder();
            var buffer = new byte[1];
            while (!head.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
            {
                var read = await stream.ReadAsync(buffer);
                if (read == 0)
                    return;

                head.Append((char)buffer[0]);
            }

            var lines = head.ToString().Split("\r\n");
            var requestLine = lines[0].Split(' ');
            if (requestLine.Length < 2 || (requestLine[0] != "GET" && requestLine[0] != "HEAD"))
            {
                await WriteAsync(stream, "HTTP/1.1 405 Method Not Allowed\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
                return;
            }

            var path = Uri.UnescapeDataString(requestLine[1]);
            if (!_files.TryGetValue(path, out var content))
            {
                await WriteAsync(stream, "HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
                return;
            }

            var rangeHeader = lines.Skip(1)
                .Where(l => l.StartsWith("Range:", StringComparison.OrdinalIgnoreCase))
                .Select(l => l["Range:".Length..].Trim())
                .FirstOrDefault();
            var (start, end) = ParseRange(rangeHeader, content.Length);

            var response = new StringBuilder();
            response.Append(rangeHeader is null ? "HTTP/1.1 200 OK\r\n" : "HTTP/1.1 206 Partial Content\r\n");
            response.Append($"Content-Type: {ContentType(path)}\r\n");
            response.Append("Accept-Ranges: bytes\r\n");
            if (rangeHeader is not null)
                response.Append($"Content-Range: bytes {start}-{end}/{content.Length}\r\n");
            response.Append($"Content-Length: {end - start + 1}\r\n");
            response.Append("Connection: close\r\n\r\n");

            await WriteAsync(stream, response.ToString());
            if (requestLine[0] == "GET")
                await stream.WriteAsync(content.AsMemory((int)start, (int)(end - start + 1)));
        }
        catch (Exception)
        {
            // The player closed the connection (seek, stop); nothing to report.
        }
    }

    private static (long Start, long End) ParseRange(string? rangeHeader, long length)
    {
        if (rangeHeader is null || !rangeHeader.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase))
            return (0, length - 1);

        var spec = rangeHeader["bytes=".Length..].Split('-');
        if (spec.Length != 2 || !long.TryParse(spec[0], out var start))
            return (0, length - 1);

        start = Math.Clamp(start, 0, length - 1);
        var end = long.TryParse(spec[1], out var requestedEnd) ? Math.Clamp(requestedEnd, start, length - 1) : length - 1;
        return (start, end);
    }

    private static string ContentType(string path)
    {
        if (path.EndsWith(".wav", StringComparison.OrdinalIgnoreCase))
            return "audio/wav";
        if (path.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase))
            return "video/mp4";
        if (path.EndsWith(".m4a", StringComparison.OrdinalIgnoreCase))
            return "audio/mp4";

        return "application/octet-stream";
    }

    private static async Task WriteAsync(NetworkStream stream, string text)
    {
        var bytes = Encoding.ASCII.GetBytes(text);
        await stream.WriteAsync(bytes);
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        _listener.Stop();
        try
        {
            await _acceptLoop;
        }
        catch
        {
        }

        _cts.Dispose();
    }
}

internal static class Wav
{
    /// A single-channel 16-bit PCM tone. The amplitude is kept very low so a test run is nearly silent.
    public static byte[] Tone(int seconds, int sampleRate = 16000, double frequency = 440, double amplitude = 0.01)
    {
        var sampleCount = seconds * sampleRate;
        var dataSize = sampleCount * 2;
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);

        writer.Write(Encoding.ASCII.GetBytes("RIFF"));
        writer.Write(36 + dataSize);
        writer.Write(Encoding.ASCII.GetBytes("WAVE"));
        writer.Write(Encoding.ASCII.GetBytes("fmt "));
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(sampleRate);
        writer.Write(sampleRate * 2);
        writer.Write((short)2);
        writer.Write((short)16);
        writer.Write(Encoding.ASCII.GetBytes("data"));
        writer.Write(dataSize);

        for (var i = 0; i < sampleCount; i++)
        {
            var sample = Math.Sin(2 * Math.PI * frequency * i / sampleRate) * amplitude * short.MaxValue;
            writer.Write((short)sample);
        }

        writer.Flush();
        return stream.ToArray();
    }
}
