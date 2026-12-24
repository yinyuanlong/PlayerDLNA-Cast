using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace PlayerDlna.ControllerSim;

internal sealed class Options
{
    public string? Renderer { get; set; }
    public string? Media { get; set; }
    public string? Unicast { get; set; }
    public int ObserveSeconds { get; set; } = 5;
    public int Port { get; set; } = 0;

    public const string Usage = """
        ControllerSim - a scripted DLNA controller ("virtual phone") for testing PlayerDlna

        usage:
          ControllerSim discover  [--unicast <ip>]
          ControllerSim cast      [--renderer <location-url>] [--media <url>] [--seconds 5]
          ControllerSim scenario  [--renderer <location-url>] [--media <url>] [--seconds 5]
          ControllerSim serve     [--port <port>]

        Without --renderer the tool discovers a renderer through SSDP M-SEARCH.
        Without --media the tool serves a quiet generated WAV itself.
        """;

    public static Options Parse(string[] args)
    {
        var options = new Options();
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--renderer" when i + 1 < args.Length:
                    options.Renderer = args[++i];
                    break;
                case "--media" when i + 1 < args.Length:
                    options.Media = args[++i];
                    break;
                case "--unicast" when i + 1 < args.Length:
                    options.Unicast = args[++i];
                    break;
                case "--seconds" when i + 1 < args.Length:
                    options.ObserveSeconds = int.Parse(args[++i]);
                    break;
                case "--port" when i + 1 < args.Length:
                    options.Port = int.Parse(args[++i]);
                    break;
                default:
                    throw new ArgumentException($"Unknown or incomplete option '{args[i]}'.");
            }
        }

        return options;
    }
}

internal sealed class CheckList
{
    private int _passed;
    private readonly List<string> _failures = [];

    public void Check(string name, bool ok, string detail = "")
    {
        if (ok)
        {
            _passed++;
            Console.WriteLine($"  [PASS] {name}{(detail.Length > 0 ? $"  ({detail})" : "")}");
        }
        else
        {
            _failures.Add(name);
            Console.WriteLine($"  [FAIL] {name}{(detail.Length > 0 ? $"  ({detail})" : "")}");
        }
    }

    public void Info(string text) => Console.WriteLine($"  [INFO] {text}");

    public int Failures => _failures.Count;

    public void PrintSummary()
    {
        Console.WriteLine();
        Console.WriteLine(_failures.Count == 0
            ? $"==== {_passed} checks passed ===="
            : $"==== {_passed} passed, {_failures.Count} FAILED: {string.Join("; ", _failures)} ====");
    }
}

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        if (args.Length == 0 || args[0] is "help" or "--help" or "-h")
        {
            Console.WriteLine(Options.Usage);
            return 0;
        }

        try
        {
            switch (args[0])
            {
                case "discover":
                    return await DiscoverAsync(Options.Parse(args[1..]));
                case "serve":
                    return await ServeAsync(Options.Parse(args[1..]));
                case "cast":
                    return await Scenario.RunAsync(Options.Parse(args[1..]), fullRegression: false);
                case "scenario":
                    return await Scenario.RunAsync(Options.Parse(args[1..]), fullRegression: true);
                default:
                    Console.Error.WriteLine($"Unknown command '{args[0]}'.");
                    Console.Error.WriteLine(Options.Usage);
                    return 2;
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"FAILED: {ex.GetType().Name}: {ex.Message}");
            return 1;
        }
    }

    private static async Task<int> DiscoverAsync(Options options)
    {
        var stopwatch = Stopwatch.StartNew();
        var discovery = await Ssdp.DiscoverAsync(TimeSpan.FromSeconds(3), options.Unicast);
        Console.WriteLine($"{discovery.Responders.Count} response(s) after {stopwatch.ElapsedMilliseconds} ms " +
                          $"(multicast answered: {discovery.MulticastAnswered}, unicast answered: {discovery.UnicastAnswered})");
        foreach (var responder in discovery.Responders)
            Console.WriteLine($"  {responder.SearchTarget,-52} {responder.Location}");
        return discovery.Responders.Count > 0 ? 0 : 1;
    }

    private static async Task<int> ServeAsync(Options options)
    {
        var localIp = LocalIpAddress();
        await using var server = MediaServer.Start(IPAddress.Any, options.Port);
        server.AddFile("/tone.wav", Wav.Tone(600));
        Console.WriteLine("Serving a 10 minute quiet tone:");
        Console.WriteLine($"  http://{localIp}:{server.BaseUri.Port}/tone.wav   (cast this URL from a phone)");
        Console.WriteLine("Press Enter to stop.");
        Console.ReadLine();
        return 0;
    }

    // The address this machine uses towards the internet, i.e. the one a phone on the LAN can reach.
    internal static string LocalIpAddress()
    {
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, 0);
        socket.Connect("8.8.8.8", 65530);
        return (socket.LocalEndPoint as IPEndPoint)?.Address.ToString() ?? "127.0.0.1";
    }
}
