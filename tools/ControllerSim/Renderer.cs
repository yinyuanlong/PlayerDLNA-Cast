using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Xml.Linq;

namespace PlayerDlna.ControllerSim;

/// A UPnP fault returned by the renderer (errorCode / errorDescription).
internal sealed class UpnpActionException(int code, string description) : Exception($"UPnP {code}: {description}")
{
    public int Code { get; } = code;
}

internal sealed record ServiceInfo(string ServiceType, string ControlUrl, string EventSubUrl);

/// Minimal DLNA control point for one renderer: reads the device description and sends SOAP actions.
internal sealed class Renderer
{
    private static readonly XNamespace SoapNs = "http://schemas.xmlsoap.org/soap/envelope/";
    private static readonly XNamespace UpnpNs = "urn:schemas-upnp-org:control-1-0";
    private static readonly HttpClient PlainHttp = new(new SocketsHttpHandler { UseProxy = false })
    {
        Timeout = TimeSpan.FromSeconds(8)
    };

    private readonly HttpClient _http = new(new SocketsHttpHandler { UseProxy = false })
    {
        Timeout = TimeSpan.FromSeconds(8)
    };

    public string FriendlyName { get; private init; } = "";
    public string Udn { get; private init; } = "";
    public Uri BaseUri { get; private init; } = null!;
    public List<ServiceInfo> Services { get; private init; } = [];

    public string Host => BaseUri.Host;

    public static async Task<Renderer> FromLocationAsync(string location)
    {
        var xml = await PlainHttp.GetStringAsync(location);
        var doc = XDocument.Parse(xml);
        var device = doc.Descendants().First(e => e.Name.LocalName == "device");
        var baseUrl = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "URLBase")?.Value;
        var baseUri = Uri.TryCreate(baseUrl, UriKind.Absolute, out var parsed) && !string.IsNullOrWhiteSpace(baseUrl)
            ? parsed
            : new Uri(new Uri(location), "/");

        var services = doc.Descendants()
            .Where(e => e.Name.LocalName == "service")
            .Select(s => new ServiceInfo(
                s.Elements().First(e => e.Name.LocalName == "serviceType").Value,
                new Uri(new Uri(location), s.Elements().First(e => e.Name.LocalName == "controlURL").Value).ToString(),
                new Uri(new Uri(location), s.Elements().First(e => e.Name.LocalName == "eventSubURL").Value).ToString()))
            .ToList();

        return new Renderer
        {
            FriendlyName = device.Elements().First(e => e.Name.LocalName == "friendlyName").Value,
            Udn = device.Elements().First(e => e.Name.LocalName == "UDN").Value,
            BaseUri = baseUri,
            Services = services
        };
    }

    public ServiceInfo Service(string serviceId)
    {
        var match = Services.FirstOrDefault(s => s.ServiceType.Contains($":service:{serviceId}:", StringComparison.Ordinal))
            ?? throw new InvalidOperationException($"The renderer does not expose {serviceId}");
        return match;
    }

    public async Task<Dictionary<string, string>> CallAsync(string serviceId, string action, params (string Name, string Value)[] args)
    {
        var service = Service(serviceId);
        var actionElement = new XElement(XName.Get(action, service.ServiceType), new XElement("InstanceID", "0"));
        foreach (var (name, value) in args)
            actionElement.Add(new XElement(name, value));

        var envelope = new XElement(SoapNs + "Envelope",
            new XAttribute(XNamespace.Xmlns + "s", SoapNs),
            new XAttribute(SoapNs + "encodingStyle", "http://schemas.xmlsoap.org/soap/encoding/"),
            new XElement(SoapNs + "Body", actionElement));

        using var request = new HttpRequestMessage(HttpMethod.Post, service.ControlUrl)
        {
            Content = new StringContent(envelope.ToString(), Encoding.UTF8, "text/xml")
        };
        request.Headers.TryAddWithoutValidation("SOAPACTION", $"\"{service.ServiceType}#{action}\"");

        using var response = await _http.SendAsync(request);
        var body = await response.Content.ReadAsStringAsync();
        if (!response.IsSuccessStatusCode)
        {
            var fault = XDocument.Parse(body).Descendants().FirstOrDefault(e => e.Name.LocalName == "UPnPError");
            if (fault is null)
                throw new InvalidOperationException($"{action} failed with HTTP {(int)response.StatusCode}: {body}");

            throw new UpnpActionException(
                int.Parse(fault.Element(UpnpNs + "errorCode")?.Value ?? "0"),
                fault.Element(UpnpNs + "errorDescription")?.Value ?? "");
        }

        var result = XDocument.Parse(body).Descendants(SoapNs + "Body").Elements().First();
        return result.Elements().ToDictionary(e => e.Name.LocalName, e => e.Value);
    }

    public async Task<int> ExpectFaultAsync(string serviceId, string action, params (string Name, string Value)[] args)
    {
        try
        {
            await CallAsync(serviceId, action, args);
            return 0;
        }
        catch (UpnpActionException ex)
        {
            return ex.Code;
        }
    }

    public async Task<int> GetVolumeAsync()
    {
        return int.Parse((await CallAsync("RenderingControl", "GetVolume", ("Channel", "Master")))["CurrentVolume"]);
    }

    public async Task<(string State, string Status)> GetTransportStateAsync()
    {
        var info = await CallAsync("AVTransport", "GetTransportInfo");
        return (info["CurrentTransportState"], info["CurrentTransportStatus"]);
    }

    public async Task<(TimeSpan Position, TimeSpan Duration, string TrackUri, bool Seekable)> GetPositionAsync()
    {
        var info = await CallAsync("AVTransport", "GetPositionInfo");
        var actions = (await CallAsync("AVTransport", "GetCurrentTransportActions"))["Actions"];
        return (ParseTime(info["RelTime"]), ParseTime(info["TrackDuration"]), info["TrackURI"], actions.Contains("Seek", StringComparison.Ordinal));
    }

    internal static TimeSpan ParseTime(string value)
    {
        var parts = value.Split(':');
        if (parts.Length != 3 || !int.TryParse(parts[0], out var h) || !int.TryParse(parts[1], out var m) || !double.TryParse(parts[2], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var s))
            return TimeSpan.Zero;

        return new TimeSpan(h, m, 0) + TimeSpan.FromSeconds(s);
    }

    internal static string FormatTime(TimeSpan time)
    {
        return $"{(int)time.TotalHours}:{time.Minutes:00}:{time.Seconds:00}";
    }
}
