using System.Text;

namespace PlayerDlna.Dlna;

public class EventManager : IDisposable
{
    // A controller that misses this many events in a row is gone (app closed, phone asleep on
    // another network); its subscription is dropped instead of being retried on every event.
    private const int MaxConsecutiveFailures = 8;
    private const int DefaultTimeoutSeconds = 1800;
    private const int MinTimeoutSeconds = 30;
    private const int MaxTimeoutSeconds = 7200;

    private sealed class Subscription
    {
        // Serializes the sends of this subscription so SEQ never repeats or runs backwards when the
        // initial event and a state change overlap.
        public SemaphoreSlim SendGate { get; } = new(1, 1);
        public required string Sid { get; init; }
        public required Uri CallbackUrl { get; init; }
        public DateTime Expires { get; set; }
        public int Seq { get; set; }
        public int ConsecutiveFailures { get; set; }
    }

    private readonly Dictionary<string, List<Subscription>> _subscriptions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Func<Dictionary<string, string>>> _stateProviders = new(StringComparer.Ordinal);
    private readonly object _lock = new();
    private readonly HttpClient _httpClient;
    private Action<string>? _log;
    private bool _disposed;

    public EventManager()
    {
        // Callbacks point at the controller on the LAN. A system-wide proxy (set by VPN, ad-block or
        // download tools) must not intercept them, and one unreachable controller must not hold up
        // the notifications for the others.
        _httpClient = new HttpClient(new SocketsHttpHandler
        {
            UseProxy = false,
            ConnectTimeout = TimeSpan.FromSeconds(2)
        })
        {
            Timeout = TimeSpan.FromSeconds(3)
        };
    }

    public void SetLogger(Action<string> log) => _log = log;

    public void RegisterStateProvider(string serviceId, Func<Dictionary<string, string>> provider)
    {
        _stateProviders[serviceId] = provider;
    }

    public (string sid, int timeout) Subscribe(string serviceId, string callback, int requestedTimeout)
    {
        var timeout = NormalizeTimeout(requestedTimeout);

        var callbackUrl = ParseCallbackUrl(callback);
        if (callbackUrl == null)
        {
            _log?.Invoke($"EVENT: Invalid callback URL: {callback}");
            throw new UpnpException(412, "Precondition Failed");
        }

        var sub = new Subscription
        {
            Sid = "uuid:" + Guid.NewGuid().ToString(),
            CallbackUrl = callbackUrl,
            Expires = DateTime.UtcNow.AddSeconds(timeout)
        };

        lock (_lock)
        {
            if (!_subscriptions.TryGetValue(serviceId, out var subs))
                _subscriptions[serviceId] = subs = [];

            // A controller that subscribes again from the same callback has replaced its old subscription.
            subs.RemoveAll(s => s.CallbackUrl == callbackUrl);
            subs.Add(sub);
        }

        _log?.Invoke($"EVENT: Subscribed {serviceId} -> {callbackUrl} SID={sub.Sid}");
        return (sub.Sid, timeout);
    }

    // Renewal of a subscription the renderer no longer knows (it was restarted in between) is
    // rejected so the controller subscribes again instead of silently receiving no events.
    public bool Renew(string serviceId, string sid, int requestedTimeout, out int actualTimeout)
    {
        var timeout = NormalizeTimeout(requestedTimeout);

        lock (_lock)
        {
            if (_subscriptions.TryGetValue(serviceId, out var subs))
            {
                foreach (var sub in subs)
                {
                    if (sub.Sid != sid)
                        continue;

                    sub.Expires = DateTime.UtcNow.AddSeconds(timeout);
                    actualTimeout = timeout;
                    return true;
                }
            }
        }

        actualTimeout = 0;
        _log?.Invoke($"EVENT: Renewal rejected for unknown SID={sid} ({serviceId})");
        return false;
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

        await SendNotifyAsync(sub, xml).ConfigureAwait(false);
    }

    public async Task NotifySubscribersAsync(string serviceId, Dictionary<string, string> variables)
    {
        List<Subscription> subs;
        lock (_lock)
        {
            if (!_subscriptions.TryGetValue(serviceId, out var allSubs))
                return;

            allSubs.RemoveAll(s => s.Expires < DateTime.UtcNow);
            subs = [.. allSubs];
        }

        if (subs.Count == 0)
            return;

        var xml = BuildPropertySet(variables);
        _log?.Invoke($"EVENT: Notifying {subs.Count} subscriber(s) for {serviceId}");

        await Task.WhenAll(subs.Select(sub => SendNotifyAsync(sub, xml))).ConfigureAwait(false);
    }

    private async Task SendNotifyAsync(Subscription sub, string xml)
    {
        await sub.SendGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed)
                return;

            using var request = new HttpRequestMessage(new HttpMethod("NOTIFY"), sub.CallbackUrl)
            {
                Content = new StringContent(xml, Encoding.UTF8, "text/xml")
            };
            request.Headers.TryAddWithoutValidation("NT", "upnp:event");
            request.Headers.TryAddWithoutValidation("NTS", "upnp:propchange");
            request.Headers.TryAddWithoutValidation("SID", sub.Sid);
            request.Headers.TryAddWithoutValidation("SEQ", sub.Seq.ToString());

            using var resp = await _httpClient.SendAsync(request).ConfigureAwait(false);
            _log?.Invoke($"EVENT: NOTIFY -> {sub.CallbackUrl} SEQ={sub.Seq} => {(int)resp.StatusCode}");
            sub.Seq++;
            sub.ConsecutiveFailures = 0;
        }
        catch (Exception ex)
        {
            sub.ConsecutiveFailures++;
            _log?.Invoke($"EVENT: NOTIFY -> {sub.CallbackUrl} FAILED ({sub.ConsecutiveFailures}): {ex.Message}");

            if (sub.ConsecutiveFailures < MaxConsecutiveFailures)
                return;

            lock (_lock)
            {
                foreach (var subs in _subscriptions.Values)
                    subs.Remove(sub);
            }

            _log?.Invoke($"EVENT: Dropped unresponsive subscriber {sub.CallbackUrl} SID={sub.Sid}");
        }
        finally
        {
            sub.SendGate.Release();
        }
    }

    private static int NormalizeTimeout(int requestedTimeout)
    {
        return Math.Clamp(requestedTimeout > 0 ? requestedTimeout : DefaultTimeoutSeconds, MinTimeoutSeconds, MaxTimeoutSeconds);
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

    internal static string BuildPropertySet(Dictionary<string, string> variables)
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

    internal static string EscapeXml(string value)
    {
        return value
            .Replace("&", "&amp;")
            .Replace("<", "&lt;")
            .Replace(">", "&gt;")
            .Replace("\"", "&quot;");
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _httpClient.Dispose();
    }
}
