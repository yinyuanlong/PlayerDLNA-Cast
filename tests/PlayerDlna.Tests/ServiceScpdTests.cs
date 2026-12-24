using System.Xml.Linq;
using PlayerDlna.Dlna;
using PlayerDlna.Dlna.Services;

namespace PlayerDlna.Tests;

// The SCPD is the contract a controller reads. Anything advertised there must really exist,
// otherwise a controller fails at runtime on exactly the call it trusted.
public class ServiceScpdTests
{
    private static string Child(XElement parent, string name) =>
        parent.Elements().First(e => e.Name.LocalName == name).Value;

    public static IEnumerable<object[]> Services()
    {
        yield return [new AVTransportService()];
        yield return [new RenderingControlService()];
        yield return [new ConnectionManagerService()];
    }

    private static XDocument Scpd(IUpnpService service) => XDocument.Parse(service.ScpdXml);

    private static IEnumerable<XElement> Actions(IUpnpService service) =>
        Scpd(service).Descendants().Where(e => e.Name.LocalName == "action");

    [Theory]
    [MemberData(nameof(Services))]
    public void EveryAdvertisedActionIsHandled(IUpnpService service)
    {
        foreach (var action in Actions(service))
        {
            var name = Child(action, "name");
            var error = Record.Exception(() => service.HandleAction(name, new Dictionary<string, string>())) as UpnpException;
            // An empty-argument call may legitimately fail (no media, not seekable), but "no action
            // by that name" means the SCPD advertises something the service does not implement.
            Assert.NotEqual(401, error?.ErrorCode);
        }
    }

    [Theory]
    [MemberData(nameof(Services))]
    public void EveryArgumentReferencesADeclaredStateVariable(IUpnpService service)
    {
        var declared = Scpd(service).Descendants()
            .Where(e => e.Name.LocalName == "stateVariable")
            .Select(ChildName)
            .ToHashSet();

        foreach (var argument in Scpd(service).Descendants().Where(e => e.Name.LocalName == "argument"))
            Assert.Contains(Child(argument, "relatedStateVariable"), declared);
    }

    [Theory]
    [MemberData(nameof(Services))]
    public void EveryOutArgumentIsPresentInTheResponse(IUpnpService service)
    {
        foreach (var action in Actions(service))
        {
            var name = Child(action, "name");
            var outputs = action.Descendants()
                .Where(e => e.Name.LocalName == "direction" && e.Value == "out")
                .Select(direction => ChildName(direction.Parent!))
                .ToList();
            if (outputs.Count == 0)
                continue;

            var response = service.HandleAction(name, new Dictionary<string, string>());
            foreach (var output in outputs)
                Assert.True(response.ContainsKey(output), $"{name} response lacks the declared argument {output}");
        }
    }

    [Theory]
    [MemberData(nameof(Services))]
    public void EventedVariablesMatchTheStateSnapshot(IUpnpService service)
    {
        var evented = Scpd(service).Descendants()
            .Where(e => e.Name.LocalName == "stateVariable" && (string?)e.Attribute("sendEvents") == "yes")
            .Select(ChildName)
            .ToHashSet(StringComparer.Ordinal);
        var reported = service.GetStateVariables().Keys.ToHashSet(StringComparer.Ordinal);

        Assert.True(evented.SetEquals(reported),
            $"evented but not reported: [{string.Join(", ", evented.Except(reported))}]; " +
            $"reported but not evented: [{string.Join(", ", reported.Except(evented))}]");
    }

    private static string ChildName(XElement element) => Child(element, "name");
}
