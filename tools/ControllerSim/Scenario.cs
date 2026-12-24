using System.Diagnostics;
using System.Net;
using System.Text;
using System.Xml.Linq;

namespace PlayerDlna.ControllerSim;

/// The regression scenario: everything a casting app does to a renderer, checking at each step the
/// state the app would see. "cast" only plays an item and prints the timeline.
internal static class Scenario
{
    private static readonly string[] ActiveStates = ["TRANSITIONING", "PLAYING"];

    public static async Task<int> RunAsync(Options options, bool fullRegression)
    {
        var checks = new CheckList();
        var clock = Stopwatch.StartNew();
        void Log(string text) => Console.WriteLine($"[{clock.Elapsed.TotalSeconds,6:0.0}s] {text}");
        static string Fmt(TimeSpan time) => Renderer.FormatTime(time);

        // Locate the renderer the way a phone does.
        var discovery = await Ssdp.DiscoverAsync(TimeSpan.FromSeconds(3), options.Unicast ?? Program.LocalIpAddress());
        Log($"SSDP discovery: {discovery.Responders.Count} response(s), multicast answered: {discovery.MulticastAnswered}, unicast answered: {discovery.UnicastAnswered}");

        var location = options.Renderer;
        if (location is null)
        {
            location = discovery.Responders.Select(r => r.Location).Distinct().FirstOrDefault(IsMediaRenderer)
                ?? throw new InvalidOperationException("No MediaRenderer answered M-SEARCH. Is PlayerDlna running and allowed through the firewall?");
        }

        var renderer = await Renderer.FromLocationAsync(location);
        Log($"Renderer: {renderer.FriendlyName} at {renderer.BaseUri}");
        if (fullRegression)
        {
            checks.Check("discovered through multicast M-SEARCH", discovery.MulticastAnswered || options.Renderer is not null);
            checks.Check("discovered through unicast M-SEARCH", discovery.UnicastAnswered || options.Renderer is not null);
        }

        // Media: a quiet tone served by this tool, like the media server a casting app runs on the phone.
        await using var media = options.Media is null ? MediaServer.Start(IPAddress.Parse(renderer.Host)) : null;
        var tone = Wav.Tone(90);
        var mediaUrl = options.Media ?? media!.AddFile("/tone.wav", tone).ToString();
        var nextUrl = media?.AddFile("/next.wav", tone).ToString() ?? mediaUrl;
        Log($"Media: {mediaUrl}");

        await using var events = EventSubscriber.Start();
        var originalVolume = await renderer.GetVolumeAsync();
        string? avtSid = null;
        string? rcSid = null;

        try
        {
            if (!fullRegression)
            {
                await renderer.CallAsync("AVTransport", "SetAVTransportURI", ("CurrentURI", mediaUrl), ("CurrentURIMetaData", ""));
                await renderer.CallAsync("AVTransport", "Play", ("Speed", "1"));
                for (var i = 0; i <= options.ObserveSeconds; i++)
                {
                    var (state, _) = await renderer.GetTransportStateAsync();
                    var position = await renderer.GetPositionAsync();
                    Log($"state={state} rel={Fmt(position.Position)} dur={Fmt(position.Duration)} seekable={position.Seekable}");
                    if (i < options.ObserveSeconds)
                        await Task.Delay(1000);
                }

                return 0;
            }

            Log("-- subscribe to events --");
            var mark = events.Mark();
            var (avtStatus, avtSidIssued) = await events.SubscribeAsync(renderer.Service("AVTransport").EventSubUrl, "/avt");
            avtSid = avtSidIssued;
            checks.Check("SUBSCRIBE AVTransport returns 200 with a SID", avtStatus == 200 && avtSid.Length > 0, $"status={avtStatus}");
            var initialAvt = await events.WaitForEventAsync("/avt", mark, TimeSpan.FromSeconds(3));
            checks.Check("initial AVTransport event arrives with SEQ=0 and TransportState",
                initialAvt is { Seq: 0 } && initialAvt.LastChange.ContainsKey("TransportState"),
                initialAvt is null ? "no event within 3 s" : $"seq={initialAvt.Seq} state={initialAvt.LastChange.GetValueOrDefault("TransportState")}");

            mark = events.Mark();
            var (rcStatus, rcSidIssued) = await events.SubscribeAsync(renderer.Service("RenderingControl").EventSubUrl, "/rc");
            rcSid = rcSidIssued;
            var initialRc = await events.WaitForEventAsync("/rc", mark, TimeSpan.FromSeconds(3));
            checks.Check("SUBSCRIBE RenderingControl returns 200 and the initial event carries Volume",
                rcStatus == 200 && initialRc is not null && initialRc.Properties.ContainsKey("Volume"),
                initialRc is null ? $"status={rcStatus}, no event within 3 s" : $"volume={initialRc.Properties.GetValueOrDefault("Volume")}");

            Log("-- SetAVTransportURI followed by Play, the way controllers chain them --");
            await renderer.CallAsync("AVTransport", "SetAVTransportURI", ("CurrentURI", mediaUrl), ("CurrentURIMetaData", ""));
            var setUriAt = clock.Elapsed;
            var afterSetUri = await renderer.CallAsync("AVTransport", "GetPositionInfo");
            checks.Check("SetAVTransportURI returns 200 and reports the new TrackURI", afterSetUri["TrackURI"] == mediaUrl, $"track={afterSetUri["TrackURI"]}");
            var (reaction, _) = await WaitForStateAsync(renderer, ActiveStates.Contains, TimeSpan.FromSeconds(3));
            checks.Check("renderer reacts within 3 s (TRANSITIONING or PLAYING)", ActiveStates.Contains(reaction),
                $"state={reaction} after {Since(setUriAt)}");

            await renderer.CallAsync("AVTransport", "Play", ("Speed", "1"));
            var playAt = clock.Elapsed;
            var (playing, _) = await WaitForStateAsync(renderer, s => s == "PLAYING", TimeSpan.FromSeconds(20));
            checks.Check("playback reports PLAYING", playing == "PLAYING", $"after {Since(playAt)}");

            var timelineAt = clock.Elapsed;
            var seekable = false;
            var duration = TimeSpan.Zero;
            while (clock.Elapsed - timelineAt < TimeSpan.FromSeconds(10) && !seekable)
            {
                var position = await renderer.GetPositionAsync();
                (duration, seekable) = (position.Duration, position.Seekable && position.Duration > TimeSpan.Zero);
                if (!seekable)
                    await Task.Delay(250);
            }

            var durationOk = seekable && (options.Media is not null || Math.Abs((duration - TimeSpan.FromSeconds(90)).TotalSeconds) <= 1);
            checks.Check("timeline becomes known (duration reported, Seek allowed)", durationOk,
                $"duration={Fmt(duration)} seekable={seekable} after {Since(playAt)}");

            Log($"-- observe {options.ObserveSeconds} s of steady playback --");
            var avtEventsBefore = events.EventsFor("/avt").Count;
            var observeAt = clock.Elapsed;
            var start = await renderer.GetPositionAsync();
            var previous = start.Position;
            var monotonic = true;
            while (clock.Elapsed - observeAt < TimeSpan.FromSeconds(options.ObserveSeconds))
            {
                await Task.Delay(500);
                var (state, status) = await renderer.GetTransportStateAsync();
                var sample = await renderer.GetPositionAsync();
                Log($"state={state} status={status} rel={Fmt(sample.Position)} dur={Fmt(sample.Duration)}");
                if (sample.Position < previous)
                    monotonic = false;

                previous = sample.Position;
            }

            var observed = clock.Elapsed - observeAt;
            var advanced = previous - start.Position;
            checks.Check("RelTime never runs backwards while playing", monotonic);
            checks.Check("RelTime tracks wall-clock time", Math.Abs(advanced.TotalSeconds - observed.TotalSeconds) <= 2.0,
                $"{advanced.TotalSeconds:0.0}s of media in {observed.TotalSeconds:0.0}s");
            var avtEventsDuring = events.EventsFor("/avt").Count - avtEventsBefore;
            checks.Check("steady playback raises no event storm (at most 1 AVTransport NOTIFY)", avtEventsDuring <= 1,
                $"{avtEventsDuring} NOTIFY(s) in {observed.TotalSeconds:0.0}s");

            Log("-- pause and resume --");
            var pauseAt = clock.Elapsed;
            await renderer.CallAsync("AVTransport", "Pause");
            var (paused, _) = await WaitForStateAsync(renderer, s => s == "PAUSED_PLAYBACK", TimeSpan.FromSeconds(3));
            checks.Check("Pause leads to PAUSED_PLAYBACK", paused == "PAUSED_PLAYBACK", $"state={paused} after {Since(pauseAt)}");
            var pausedPosition = await renderer.GetPositionAsync();
            await Task.Delay(2000);
            var (stillState, _) = await renderer.GetTransportStateAsync();
            var stillPosition = await renderer.GetPositionAsync();
            checks.Check("position freezes while paused",
                stillState == "PAUSED_PLAYBACK" && Math.Abs((stillPosition.Position - pausedPosition.Position).TotalSeconds) <= 1.0,
                $"{Fmt(pausedPosition.Position)} -> {Fmt(stillPosition.Position)} in 2 s, state={stillState}");

            await renderer.CallAsync("AVTransport", "Play", ("Speed", "1"));
            var (resumed, _) = await WaitForStateAsync(renderer, s => s == "PLAYING", TimeSpan.FromSeconds(4));
            checks.Check("Play resumes a paused item", resumed == "PLAYING", $"state={resumed}");
            await Task.Delay(1500);
            var resumedPosition = await renderer.GetPositionAsync();
            checks.Check("position advances again after resume", resumedPosition.Position > stillPosition.Position,
                $"{Fmt(stillPosition.Position)} -> {Fmt(resumedPosition.Position)}");

            Log("-- seek --");
            var beforeSeek = await renderer.GetPositionAsync();
            var target = beforeSeek.Position + TimeSpan.FromSeconds(30);
            if (target > beforeSeek.Duration - TimeSpan.FromSeconds(5))
                target = beforeSeek.Duration - TimeSpan.FromSeconds(5);
            await renderer.CallAsync("AVTransport", "Seek", ("Unit", "REL_TIME"), ("Target", Fmt(target)));
            var seekAck = clock.Elapsed;
            var landed = false;
            var jumpedBack = false;
            var landLatency = -1.0;
            while (clock.Elapsed - seekAck < TimeSpan.FromSeconds(6))
            {
                var sample = await renderer.GetPositionAsync();
                var seconds = (clock.Elapsed - seekAck).TotalSeconds;
                if (seconds <= 1.5 && sample.Position < target - TimeSpan.FromSeconds(5))
                    jumpedBack = true;

                if (!landed && Math.Abs((sample.Position - target).TotalSeconds) <= 3.5)
                {
                    landed = true;
                    landLatency = seconds;
                    break;
                }

                await Task.Delay(150);
            }

            checks.Check("Seek lands on the requested position", landed, $"target={Fmt(target)} from {Fmt(beforeSeek.Position)}, latency {landLatency:0.0}s");
            checks.Check("progress bar does not jump back while the seek is performed", !jumpedBack);

            Log("-- volume --");
            mark = events.Mark();
            await renderer.CallAsync("RenderingControl", "SetVolume", ("Channel", "Master"), ("DesiredVolume", "30"));
            checks.Check("SetVolume takes effect", await renderer.GetVolumeAsync() == 30);
            var volumeEvent = await events.WaitForEventAsync("/rc", mark, TimeSpan.FromSeconds(1.5));
            checks.Check("volume change is evented to the controller",
                volumeEvent is not null && volumeEvent.Properties.GetValueOrDefault("Volume") == "30",
                volumeEvent is null ? "no RenderingControl event within 1.5 s" : $"volume={volumeEvent.Properties.GetValueOrDefault("Volume")}");

            Log("-- stop and replay --");
            var stopAt = clock.Elapsed;
            await renderer.CallAsync("AVTransport", "Stop");
            var (stopped, _) = await WaitForStateAsync(renderer, s => s == "STOPPED", TimeSpan.FromSeconds(3));
            checks.Check("Stop leads to STOPPED", stopped == "STOPPED", $"state={stopped} after {Since(stopAt)}");

            var replayAt = clock.Elapsed;
            await renderer.CallAsync("AVTransport", "Play", ("Speed", "1"));
            var (replay, _) = await WaitForStateAsync(renderer, s => s == "PLAYING", TimeSpan.FromSeconds(20));
            checks.Check("Play after Stop replays the item", replay == "PLAYING", $"state={replay} after {Since(replayAt)}");

            Log("-- queue the next item --");
            await renderer.CallAsync("AVTransport", "SetNextAVTransportURI", ("NextURI", nextUrl), ("NextURIMetaData", ""));
            await renderer.CallAsync("AVTransport", "Next");
            var afterNext = await renderer.CallAsync("AVTransport", "GetPositionInfo");
            checks.Check("Next switches to the announced URI", afterNext["TrackURI"] == nextUrl, $"track={afterNext["TrackURI"]}");
            var (nextPlaying, _) = await WaitForStateAsync(renderer, s => s == "PLAYING", TimeSpan.FromSeconds(20));
            checks.Check("Next starts playback", nextPlaying == "PLAYING", $"state={nextPlaying}");

            Log("-- fault codes --");
            checks.Check("Seek with an unsupported unit is refused with 710",
                await renderer.ExpectFaultAsync("AVTransport", "Seek", ("Unit", "TRACK_NR"), ("Target", "1")) == 710);
            checks.Check("Previous is refused with 701 instead of pretending to work",
                await renderer.ExpectFaultAsync("AVTransport", "Previous") == 701);
            checks.Check("Next without a queued item is refused with 701",
                await renderer.ExpectFaultAsync("AVTransport", "Next") == 701);

            Log("-- subscription renewal --");
            var (renewStatus, _) = await events.RenewAsync(renderer.Service("AVTransport").EventSubUrl, avtSid);
            checks.Check("renewing a known subscription returns 200", renewStatus == 200, $"status={renewStatus}");
            var (unknownStatus, _) = await events.RenewAsync(renderer.Service("AVTransport").EventSubUrl, "uuid:00000000-0000-0000-0000-000000000000");
            checks.Check("renewing an unknown SID is rejected with 412", unknownStatus == 412, $"status={unknownStatus}");

            await renderer.CallAsync("AVTransport", "Stop");
            checks.Check("UNSUBSCRIBE returns 200",
                await events.UnsubscribeAsync(renderer.Service("AVTransport").EventSubUrl, avtSid) == 200 &&
                await events.UnsubscribeAsync(renderer.Service("RenderingControl").EventSubUrl, rcSid) == 200);
            avtSid = null;
            rcSid = null;
        }
        finally
        {
            try
            {
                await renderer.CallAsync("AVTransport", "Stop");
            }
            catch
            {
            }

            foreach (var (sid, service) in new[] { (avtSid, "AVTransport"), (rcSid, "RenderingControl") })
            {
                if (sid is null)
                    continue;

                try
                {
                    await events.UnsubscribeAsync(renderer.Service(service).EventSubUrl, sid);
                }
                catch
                {
                }
            }

            try
            {
                await renderer.CallAsync("RenderingControl", "SetVolume", ("Channel", "Master"), ("DesiredVolume", originalVolume.ToString()));
            }
            catch
            {
            }
        }

        checks.PrintSummary();
        return checks.Failures == 0 ? 0 : 1;

        string Since(TimeSpan from) => $"{(clock.Elapsed - from).TotalSeconds:0.0}s";
    }

    private static async Task<(string State, string Status)> WaitForStateAsync(Renderer renderer, Func<string, bool> predicate, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (true)
        {
            var current = await renderer.GetTransportStateAsync();
            if (predicate(current.State) || DateTime.UtcNow >= deadline)
                return current;

            await Task.Delay(200);
        }
    }

    private static bool IsMediaRenderer(string location)
    {
        try
        {
            var description = XDocument.Load(location);
            return description.Descendants().Any(e => e.Name.LocalName == "deviceType" && e.Value.Contains("MediaRenderer", StringComparison.Ordinal));
        }
        catch
        {
            return false;
        }
    }
}
