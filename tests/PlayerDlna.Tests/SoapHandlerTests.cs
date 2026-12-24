using System.Text;
using System.Xml.Linq;
using PlayerDlna.Dlna;
using PlayerDlna.Dlna.Services;

namespace PlayerDlna.Tests;

public class SoapHandlerTests
{
    private const string Avt = "urn:schemas-upnp-org:service:AVTransport:1";
    private const string ControlPath = "/AVTransport/control";

    private static SoapHandler Create(AVTransportService? transport = null)
    {
        var handler = new SoapHandler();
        handler.RegisterService(transport ?? new AVTransportService());
        return handler;
    }

    private static string Body(string action, params (string Name, string Value)[] args)
    {
        var arguments = string.Concat(args.Select(a => $"<{a.Name}>{a.Value}</{a.Name}>"));
        return "<?xml version=\"1.0\"?>" +
               "<s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\" s:encodingStyle=\"http://schemas.xmlsoap.org/soap/encoding/\">" +
               $"<s:Body><u:{action} xmlns:u=\"{Avt}\"><InstanceID>0</InstanceID>{arguments}</u:{action}></s:Body></s:Envelope>";
    }

    private static string ErrorCodeOf(string faultXml) =>
        XDocument.Parse(faultXml).Descendants().First(e => e.Name.LocalName == "errorCode").Value;

    [Theory]
    [InlineData("\"urn:schemas-upnp-org:service:AVTransport:1#GetTransportInfo")]
    [InlineData("urn:schemas-upnp-org:service:AVTransport:1#GetTransportInfo")]
    public void ResolvesTheActionFromTheSoapActionHeaderWithOrWithoutQuotes(string soapAction)
    {
        var (status, response) = Create().HandleRequest(soapAction, Body("GetTransportInfo"), ControlPath);

        Assert.Equal(200, status);
        Assert.Equal("NO_MEDIA_PRESENT", XDocument.Parse(response).Descendants().First(e => e.Name.LocalName == "CurrentTransportState").Value);
    }

    [Fact]
    public void FallsBackToTheRequestBodyWhenTheHeaderDoesNotNameAKnownService()
    {
        var (status, _) = Create().HandleRequest("", Body("GetTransportInfo"), ControlPath);

        Assert.Equal(200, status);
    }

    [Fact]
    public void UnknownActionsBecomeUpnpFaults()
    {
        var (status, response) = Create().HandleRequest($"\"{Avt}#MakeCoffee\"", Body("MakeCoffee"), ControlPath);

        Assert.Equal(500, status);
        Assert.Equal("401", ErrorCodeOf(response));
    }

    [Fact]
    public void ServiceFaultsKeepTheirUpnpErrorCode()
    {
        var (status, response) = Create().HandleRequest($"\"{Avt}#Play\"", Body("Play", ("Speed", "1")), ControlPath);

        Assert.Equal(500, status);
        Assert.Equal("701", ErrorCodeOf(response));
    }

    [Fact]
    public void MetadataSurvivesTheRoundTripThroughTheXml()
    {
        // A controller embeds the DIDL metadata XML-escaped into the SOAP argument; a title with an
        // ampersand ends up escaped twice on the wire.
        const string sent = "&lt;DIDL-Lite&gt;&lt;item&gt;&lt;dc:title&gt;Tom &amp;amp; Jerry&lt;/dc:title&gt;&lt;/item&gt;&lt;/DIDL-Lite&gt;";
        const string logical = "<DIDL-Lite><item><dc:title>Tom &amp; Jerry</dc:title></item></DIDL-Lite>";
        var transport = new AVTransportService();
        transport.UriReceived += (_, _) => { };
        var handler = Create(transport);
        var (setStatus, _) = handler.HandleRequest($"\"{Avt}#SetAVTransportURI\"",
            Body("SetAVTransportURI", ("CurrentURI", "http://192.168.1.10/v.mp4"), ("CurrentURIMetaData", sent)), ControlPath);
        var (status, position) = handler.HandleRequest($"\"{Avt}#GetPositionInfo\"", Body("GetPositionInfo"), ControlPath);

        Assert.Equal(200, setStatus);
        Assert.Equal(200, status);
        Assert.Equal(logical, XDocument.Parse(position).Descendants().First(e => e.Name.LocalName == "TrackMetaData").Value);
    }

    [Fact]
    public void ArgumentValuesAreUnescapedBeforeTheyReachTheService()
    {
        var transport = new AVTransportService();
        string? received = null;
        transport.UriReceived += (uri, _) => received = uri;

        Create(transport).HandleRequest($"\"{Avt}#SetAVTransportURI\"",
            Body("SetAVTransportURI", ("CurrentURI", "http://192.168.1.10/a.mp4?token=1&amp;t=2")), ControlPath);

        Assert.Equal("http://192.168.1.10/a.mp4?token=1&t=2", received);
    }
}
