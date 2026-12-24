using System.Net.Http;
using System.Text;
using System.Xml.Linq;

namespace PlayerDlna.Dlna;

public class EventManager : IDisposable
{
    private static readonly XNamespace EventNs = "urn:schemas-upnp-org:event-1-0";

    private class Subscription
    {
        public string Sid { get; set; } = "";
        public Uri CallbackUrl { get; set; } = null!;
        public DateTime Expires { get; set; }
        public int Seq { get; set; }
    }

    private readonly Dictionary<string, List<Subscription>> _subscriptions = new();
    private readonly Dictionary<string, Func<Dictionary<string, string>>> _stateProviders = new();
    private readonly object _lock = new();
    private readonly HttpClient _httpClient;
    private Action<string>? _log;

    public EventManager()
    {
        _httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
    }

    public void SetLogger(Action<string> log) => _log = log;

    public void RegisterStateProvider(string serviceId, Func<Dictionary<string, string>> provider)
    {
        _stateProviders[serviceId] = provider;
    }

    public (string sid, int timeout) Subscribe(string serviceId, string callback, int requestedTimeout)
    {
        var timeout = Math.Min(requestedTimeout > 0 ? requestedTimeout : 1800, 7200);
        var sid = "uuid:" + Guid.NewGuid().ToString();

        var callbackUrl = ParseCallbackUrl(callback);
        if (callbackUrl == null)
        {
            _log?.Invoke($"EVENT: Invalid callback URL: {callback}");
            throw new UpnpException(412, "Precondition Failed");
        }

        var sub = new Subscription
        {
            Sid = sid,
            CallbackUrl = callbackUrl,
            Expires = DateTime.UtcNow.AddSeconds(timeout),
            Seq = 0
        };

        lock (_lock)
        {
            if (!_subscriptions.ContainsKey(serviceId))
                _subscriptions[serviceId] = new List<Subscription>();
            _subscriptions[serviceId].Add(sub);
        }

        _log?.Invoke($"EVENT: Subscribed {serviceId} -> {callbackUrl} SID={sid}");
        return (sid, timeout);
    }

    public void Unsubscribe(string serviceId, string sid)
    {
        lock (_lock)
        {
            if (_subscriptions.TryGetValue(serviceId, out var subs))
                subs.RemoveAll(s => s.Sid == sid);
        }
        _log?.Invoke($"EVENT: Unsubscribed {serviceId} SID={sid}");
    }

    public async Task SendInitialEventAsync(string serviceId, string newsid)
    {
        if (!_stateProviders.TryGetValue(serviceId, out var provider))
            return;

        var variables = provider();
        var xml = BuildPropertySet(variables);

        Subscription? sub;
        lock (_lock)
        {
            if (!_subscriptions.TryGetValue(serviceId, out var subs))
                return;
            sub = subs.FirstOrDefault(s => s.Sid == newsid);
        }

        if (sub == null) return;

        await SendNotifyAsync(sub, xml);
    }

    public async Task NotifySubscribersAsync(string serviceId, Dictionary<string, string> variables)
    {
        List<Subscription> subs;
        lock (_lock)
        {
            if (!_subscriptions.TryGetValue(serviceId, out var allSubs))
            {
                _log?.Invoke($"EVENT: No subscribers for {serviceId}");
                return;
            }

            allSubs.RemoveAll(s => s.Expires < DateTime.UtcNow);
            subs = allSubs.ToList();
        }

        if (subs.Count == 0)
        {
            _log?.Invoke($"EVENT: No active subscribers for {serviceId}");
            return;
        }

        var xml = BuildPropertySet(variables);
        _log?.Invoke($"EVENT: Notifying {subs.Count} subscriber(s) for {serviceId}");

        foreach (var sub in subs)
            await SendNotifyAsync(sub, xml);
    }

    private async Task SendNotifyAsync(Subscription sub, string xml)
    {
        try
        {
            var request = new HttpRequestMessage(new HttpMethod("NOTIFY"), sub.CallbackUrl)
            {
                Content = new StringContent(xml, Encoding.UTF8, "text/xml")
            };
            request.Headers.TryAddWithoutValidation("NT", "upnp:event");
            request.Headers.TryAddWithoutValidation("NTS", "upnp:propchange");
            request.Headers.TryAddWithoutValidation("SID", sub.Sid);
            request.Headers.TryAddWithoutValidation("SEQ", sub.Seq.ToString());

            var resp = await _httpClient.SendAsync(request);
            _log?.Invoke($"EVENT: NOTIFY -> {sub.CallbackUrl} SEQ={sub.Seq} => {resp.StatusCode}");
            sub.Seq++;
        }
        catch (Exception ex)
        {
            _log?.Invoke($"EVENT: NOTIFY -> {sub.CallbackUrl} FAILED: {ex.Message}");
        }
    }

    private static Uri? ParseCallbackUrl(string callback)
    {
        var url = callback.Trim();
        if (url.StartsWith('<'))
        {
            var end = url.IndexOf('>');
            if (end > 0)
                url = url[1..end];
        }

        return Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri : null;
    }

    private static string BuildPropertySet(Dictionary<string, string> variables)
    {
        var sb = new StringBuilder();
        sb.Append("<e:propertyset xmlns:e=\"urn:schemas-upnp-org:event-1-0\">");
        foreach (var kv in variables)
        {
            sb.Append("<e:property>");
            sb.Append($"<{kv.Key}>{EscapeXml(kv.Value)}</{kv.Key}>");
            sb.Append("</e:property>");
        }
        sb.Append("</e:propertyset>");
        return sb.ToString();
    }

    private static string EscapeXml(string value)
    {
        return value
            .Replace("&", "&amp;")
            .Replace("<", "&lt;")
            .Replace(">", "&gt;")
            .Replace("\"", "&quot;");
    }

    public void Dispose()
    {
        _httpClient.Dispose();
    }
}
