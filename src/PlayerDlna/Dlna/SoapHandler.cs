using System.Xml.Linq;
using PlayerDlna.Dlna.Services;

namespace PlayerDlna.Dlna;

public class SoapHandler
{
    private static readonly XNamespace SoapNs = "http://schemas.xmlsoap.org/soap/envelope/";
    private readonly Dictionary<string, IUpnpService> _services = new();

    public void RegisterService(IUpnpService service)
    {
        _services[service.ServiceType] = service;
    }

    public IUpnpService? FindServiceByPath(string path)
    {
        foreach (var service in _services.Values)
        {
            if (path.StartsWith(service.ControlUrl, StringComparison.OrdinalIgnoreCase) ||
                path.StartsWith(service.EventSubUrl, StringComparison.OrdinalIgnoreCase) ||
                path.StartsWith(service.ScpdUrl, StringComparison.OrdinalIgnoreCase))
            {
                return service;
            }
        }

        return null;
    }

    public (int statusCode, string response) HandleRequest(string soapAction, string body, string path)
    {
        if (!TryResolveServiceAndAction(soapAction, body, path, out var service, out var serviceType, out var actionName))
            return (500, BuildFault(401, "Invalid action"));

        try
        {
            var args = ParseArgs(body);
            var result = service.HandleAction(actionName, args);
            return (200, BuildResponse(serviceType, actionName, result));
        }
        catch (UpnpException ex)
        {
            return (500, BuildFault(ex.ErrorCode, ex.ErrorDescription));
        }
        catch (Exception ex)
        {
            return (500, BuildFault(501, ex.Message));
        }
    }

    private bool TryResolveServiceAndAction(string soapAction, string body, string path,
        out IUpnpService service, out string serviceType, out string actionName)
    {
        service = null!;
        serviceType = "";
        actionName = "";

        var parts = soapAction.Trim().Trim('"').Split('#', 2, StringSplitOptions.TrimEntries);
        if (parts.Length == 2 &&
            _services.TryGetValue(parts[0], out var resolvedService))
        {
            service = resolvedService;
            serviceType = parts[0];
            actionName = parts[1];
            return true;
        }

        var serviceByPath = FindServiceByPath(path);
        if (serviceByPath == null)
            return false;

        try
        {
            var doc = XDocument.Parse(body);
            var bodyEl = doc.Root?.Element(SoapNs + "Body");
            var actionEl = bodyEl?.Elements().FirstOrDefault();
            if (actionEl == null)
                return false;

            service = serviceByPath;
            serviceType = service.ServiceType;
            actionName = actionEl.Name.LocalName;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static Dictionary<string, string> ParseArgs(string body)
    {
        var args = new Dictionary<string, string>();
        try
        {
            var doc = XDocument.Parse(body);
            var bodyEl = doc.Root?.Element(SoapNs + "Body");
            var actionEl = bodyEl?.Elements().FirstOrDefault();
            if (actionEl == null) return args;

            foreach (var arg in actionEl.Elements())
                args[arg.Name.LocalName] = arg.Value;
        }
        catch { }

        return args;
    }

    private static string BuildResponse(string serviceType, string actionName, Dictionary<string, string> result)
    {
        var ns = XNamespace.Get(serviceType);
        var responseEl = new XElement(ns + actionName + "Response");
        foreach (var kv in result)
            responseEl.Add(new XElement(kv.Key, kv.Value));

        var env = new XElement(SoapNs + "Envelope",
            new XAttribute(XNamespace.Xmlns + "s", SoapNs),
            new XAttribute(SoapNs + "encodingStyle", "http://schemas.xmlsoap.org/soap/encoding/"),
            new XElement(SoapNs + "Body", responseEl));

        return "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n" + env.ToString();
    }

    private static string BuildFault(int errorCode, string errorDescription)
    {
        var upnpNs = XNamespace.Get("urn:schemas-upnp-org:control-1-0");

        var faultDetail = new XElement("detail",
            new XElement(upnpNs + "UPnPError",
                new XElement(upnpNs + "errorCode", errorCode.ToString()),
                new XElement(upnpNs + "errorDescription", errorDescription)));

        var env = new XElement(SoapNs + "Envelope",
            new XAttribute(XNamespace.Xmlns + "s", SoapNs),
            new XAttribute(SoapNs + "encodingStyle", "http://schemas.xmlsoap.org/soap/encoding/"),
            new XElement(SoapNs + "Body",
                new XElement(SoapNs + "Fault",
                    new XElement("faultcode", "s:Client"),
                    new XElement("faultstring", "UPnPError"),
                    faultDetail)));

        return "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n" + env.ToString();
    }
}
