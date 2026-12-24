using System.Xml.Linq;
using PlayerDlna.Dlna;
using PlayerDlna.Dlna.Services;

namespace PlayerDlna.Tests;

public class AVTransportServiceTests
{
    private const string MediaUri = "http://192.168.1.10:8080/video.mp4";

    private static Dictionary<string, string> Args(params (string Key, string Value)[] pairs) =>
        pairs.ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);

    private static Dictionary<string, string> None() => new();

    private static string Position(AVTransportService service) => service.HandleAction("GetPositionInfo", None())["RelTime"];

    [Fact]
    public void StartsInNoMediaPresent()
    {
        Assert.Equal("NO_MEDIA_PRESENT", new AVTransportService().TransportState);
    }

    [Fact]
    public void PlayWithoutMediaIsRefusedWith701()
    {
        var error = Assert.Throws<UpnpException>(() => new AVTransportService().HandleAction("Play", None()));
        Assert.Equal(701, error.ErrorCode);
    }

    [Fact]
    public void PlayMarksATransitionAndThenFollowsThePlayer()
    {
        var service = new AVTransportService();
        service.PlayRequested += () => true;
        service.HandleAction("SetAVTransportURI", Args(("CurrentURI", MediaUri)));
        service.UpdateTransportState("STOPPED");

        service.HandleAction("Play", None());
        Assert.Equal("TRANSITIONING", service.TransportState);

        service.UpdateTransportState("PLAYING");
        Assert.Equal("PLAYING", service.TransportState);

        // Play while already playing must not start another transition.
        service.HandleAction("Play", None());
        Assert.Equal("PLAYING", service.TransportState);
    }

    [Fact]
    public void PauseThePlayerCannotPerformIsRefusedAndKeepsTheState()
    {
        var service = new AVTransportService();
        service.PauseRequested += () => false;
        service.HandleAction("SetAVTransportURI", Args(("CurrentURI", MediaUri)));
        service.UpdateTransportState("PLAYING");

        var error = Assert.Throws<UpnpException>(() => service.HandleAction("Pause", None()));

        Assert.Equal(701, error.ErrorCode);
        Assert.Equal("PLAYING", service.TransportState);
    }

    [Fact]
    public void StopMarksATransitionUntilThePlayerConfirms()
    {
        var service = new AVTransportService();
        service.HandleAction("SetAVTransportURI", Args(("CurrentURI", MediaUri)));
        service.UpdateTransportState("PLAYING");

        service.HandleAction("Stop", None());
        Assert.Equal("TRANSITIONING", service.TransportState);

        service.UpdateTransportState("STOPPED");
        Assert.Equal("STOPPED", service.TransportState);

        // Stopping an already stopped transport is a no-op, not a stuck transition.
        service.HandleAction("Stop", None());
        Assert.Equal("STOPPED", service.TransportState);
    }

    [Fact]
    public async Task TransitionThePlayerNeverConfirmsIsResynchronizedFromThePlayer()
    {
        var service = new AVTransportService
        {
            TransportStateSource = () => "STOPPED"
        };
        service.PlayRequested += () => true;
        service.HandleAction("SetAVTransportURI", Args(("CurrentURI", MediaUri)));
        service.UpdateTransportState("STOPPED");

        service.HandleAction("Play", None());
        Assert.Equal("TRANSITIONING", service.TransportState);

        await Task.Delay(1900);
        Assert.Equal("STOPPED", service.TransportState);
    }

    [Fact]
    public void PositionChangesAreNotEventedWhileTimelineChangesAre()
    {
        var service = new AVTransportService();
        var changes = 0;
        service.StateChanged += () => changes++;

        service.UpdatePlaybackProgress(1000, 90000, isSeekable: true);
        Assert.Equal(1, changes);

        for (var second = 2; second <= 10; second++)
            service.UpdatePlaybackProgress(second * 1000, 90000, isSeekable: true);

        Assert.Equal(1, changes);
        Assert.Equal("0:00:10", Position(service));
        Assert.Equal("0:01:30", service.HandleAction("GetPositionInfo", None())["TrackDuration"]);
    }

    [Fact]
    public void SeekIsRefusedWithTheFaultThatMatchesTheReason()
    {
        var service = new AVTransportService();
        service.HandleAction("SetAVTransportURI", Args(("CurrentURI", MediaUri)));
        service.SeekRequested += (_, _) => true;

        // No timeline yet (live stream): the seek mode is not supported for this content.
        Assert.Equal(710, Assert.Throws<UpnpException>(() =>
            service.HandleAction("Seek", Args(("Unit", "REL_TIME"), ("Target", "0:00:30")))).ErrorCode);

        service.UpdatePlaybackProgress(0, 90000, isSeekable: true);
        Assert.Equal(710, Assert.Throws<UpnpException>(() =>
            service.HandleAction("Seek", Args(("Unit", "TRACK_NR"), ("Target", "1")))).ErrorCode);

        service.SeekRequested += (_, _) => false;
        Assert.Equal(711, Assert.Throws<UpnpException>(() =>
            service.HandleAction("Seek", Args(("Unit", "REL_TIME"), ("Target", "0:00:30")))).ErrorCode);
    }

    [Fact]
    public void NextSwitchesToTheQueuedItem()
    {
        var service = new AVTransportService();
        var received = new List<string>();
        service.UriReceived += (uri, _) => received.Add(uri);
        const string next = "http://192.168.1.10:8080/episode2.mp4";

        service.HandleAction("SetAVTransportURI", Args(("CurrentURI", MediaUri)));
        service.HandleAction("SetNextAVTransportURI", Args(("NextURI", next)));
        service.HandleAction("Next", None());

        Assert.Equal([MediaUri, next], received);
        Assert.Equal(next, service.HandleAction("GetPositionInfo", None())["TrackURI"]);
        Assert.Equal("", service.HandleAction("GetMediaInfo", None())["NextURI"]);
    }

    [Fact]
    public void NextAndPreviousAreRefusedWhenThereIsNothingToSwitchTo()
    {
        var service = new AVTransportService();
        service.UriReceived += (_, _) => { };

        Assert.Equal(701, Assert.Throws<UpnpException>(() => service.HandleAction("Next", None())).ErrorCode);
        Assert.Equal(701, Assert.Throws<UpnpException>(() => service.HandleAction("Previous", None())).ErrorCode);
    }

    [Fact]
    public void PlaybackErrorIsReportedThroughTheTransportStatus()
    {
        var service = new AVTransportService();
        service.HandleAction("SetAVTransportURI", Args(("CurrentURI", MediaUri)));

        service.UpdateTransportState("STOPPED", "ERROR_OCCURRED");

        var info = service.HandleAction("GetTransportInfo", None());
        Assert.Equal("STOPPED", info["CurrentTransportState"]);
        Assert.Equal("ERROR_OCCURRED", info["CurrentTransportStatus"]);
        Assert.Contains("TransportStatus val=\"ERROR_OCCURRED\"", service.GetStateVariables()["LastChange"]);

        service.UpdateTransportState("TRANSITIONING");
        Assert.Equal("OK", service.HandleAction("GetTransportInfo", None())["CurrentTransportStatus"]);
    }

    [Fact]
    public void LastChangeIsWellFormedXmlAndEscapesTheMetadata()
    {
        var service = new AVTransportService();
        const string metadata = "<DIDL-Lite xmlns=\"urn:schemas-upnp-org:metadata-1-0/DIDL-Lite/\"><item><dc:title>Tom &amp; \"Jerry\" <3</dc:title></item></DIDL-Lite>";
        service.HandleAction("SetAVTransportURI", Args(("CurrentURI", MediaUri), ("CurrentURIMetaData", metadata)));
        service.UpdatePlaybackProgress(65000, 3600000, isSeekable: true);

        var snapshot = service.GetStateVariables();

        var lastChange = XDocument.Parse(snapshot["LastChange"]).Root;
        Assert.NotNull(lastChange);
        var variables = lastChange.Descendants().Where(e => e.Attribute("val") is not null).ToDictionary(e => e.Name.LocalName, e => e.Attribute("val")!.Value);
        Assert.Equal(metadata, variables["AVTransportURIMetaData"]);
        Assert.Equal("0:01:05", variables["RelativeTimePosition"]);
        Assert.Contains("Seek", variables["CurrentTransportActions"]);

        // The same metadata travels inside the GENA property set; it must stay parseable there too.
        var propertySet = XDocument.Parse(EventManager.BuildPropertySet(snapshot));
        Assert.Equal(metadata, propertySet.Descendants().First(e => e.Name.LocalName == "AVTransportURIMetaData").Value);
    }

    [Fact]
    public void LoadingAnItemResetsTheTimeline()
    {
        var service = new AVTransportService();
        service.HandleAction("SetAVTransportURI", Args(("CurrentURI", MediaUri)));
        service.UpdatePlaybackProgress(40000, 90000, isSeekable: true);

        service.HandleAction("SetAVTransportURI", Args(("CurrentURI", "http://192.168.1.10:8080/other.mp4")));

        var position = service.HandleAction("GetPositionInfo", None());
        Assert.Equal("0:00:00", position["RelTime"]);
        Assert.Equal("0:00:00", position["TrackDuration"]);
        Assert.Equal("http://192.168.1.10:8080/other.mp4", position["TrackURI"]);
        Assert.Equal("STOPPED", service.TransportState);
    }
}
