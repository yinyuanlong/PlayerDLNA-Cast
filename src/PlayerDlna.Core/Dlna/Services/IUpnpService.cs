namespace PlayerDlna.Dlna.Services;

public interface IUpnpService
{
    string ServiceType { get; }
    string ServiceId { get; }
    string ControlUrl { get; }
    string EventSubUrl { get; }
    string ScpdUrl { get; }
    string ScpdXml { get; }
    Dictionary<string, string> HandleAction(string action, Dictionary<string, string> args);
    Dictionary<string, string> GetStateVariables();
}
