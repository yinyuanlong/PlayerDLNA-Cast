namespace PlayerDlna.Dlna.Services;

public class ConnectionManagerService : IUpnpService
{
    public string ServiceType => "urn:schemas-upnp-org:service:ConnectionManager:1";
    public string ServiceId => "urn:upnp-org:serviceId:ConnectionManager";
    public string ControlUrl => "/ConnectionManager/control";
    public string EventSubUrl => "/ConnectionManager/event";
    public string ScpdUrl => "/ConnectionManager/scpd.xml";

    private const string SinkProtocolInfo =
        "http-get:*:*:*," +
        "http-get:*:application/octet-stream:*," +
        "http-get:*:application/vnd.apple.mpegurl:*," +
        "http-get:*:application/x-mpegURL:*," +
        "http-get:*:video/mp4:*," +
        "http-get:*:video/x-matroska:*," +
        "http-get:*:video/x-msvideo:*," +
        "http-get:*:video/mpeg:*," +
        "http-get:*:video/x-ms-wmv:*," +
        "http-get:*:video/quicktime:*," +
        "http-get:*:video/x-flv:*," +
        "http-get:*:video/webm:*," +
        "http-get:*:audio/mpeg:*," +
        "http-get:*:audio/mp4:*," +
        "http-get:*:audio/x-ms-wma:*," +
        "http-get:*:audio/flac:*," +
        "http-get:*:audio/aac:*," +
        "http-get:*:audio/wav:*," +
        "http-get:*:image/jpeg:*," +
        "http-get:*:image/png:*";

    private string _currentProtocolInfo = "http-get:*:*:*";
    private string _currentConnectionIds = "0";

    public Dictionary<string, string> HandleAction(string action, Dictionary<string, string> args)
    {
        return action switch
        {
            "GetProtocolInfo" => GetProtocolInfo(),
            "GetCurrentConnectionIDs" => GetCurrentConnectionIDs(),
            "GetCurrentConnectionInfo" => GetCurrentConnectionInfo(),
            "PrepareForConnection" => PrepareForConnection(args),
            "ConnectionComplete" => ConnectionComplete(args),
            _ => throw new UpnpException(401, "No action by that name")
        };
    }

    private Dictionary<string, string> GetProtocolInfo()
    {
        return new Dictionary<string, string>
        {
            ["Source"] = "",
            ["Sink"] = SinkProtocolInfo
        };
    }

    private Dictionary<string, string> GetCurrentConnectionIDs()
    {
        return new Dictionary<string, string>
        {
            ["ConnectionIDs"] = _currentConnectionIds
        };
    }

    private Dictionary<string, string> GetCurrentConnectionInfo()
    {
        return new Dictionary<string, string>
        {
            ["RcsID"] = "0",
            ["AVTransportID"] = "0",
            ["ProtocolInfo"] = _currentProtocolInfo,
            ["PeerConnectionManager"] = "",
            ["PeerConnectionID"] = "-1",
            ["Direction"] = "Input",
            ["Status"] = "OK"
        };
    }

    private Dictionary<string, string> PrepareForConnection(Dictionary<string, string> args)
    {
        var remoteProtocolInfo = args.GetValueOrDefault("RemoteProtocolInfo", "");
        if (!string.IsNullOrWhiteSpace(remoteProtocolInfo))
            _currentProtocolInfo = remoteProtocolInfo;

        return new Dictionary<string, string>
        {
            ["ConnectionID"] = "0",
            ["AVTransportID"] = "0",
            ["RcsID"] = "0"
        };
    }

    private Dictionary<string, string> ConnectionComplete(Dictionary<string, string> args)
    {
        return new Dictionary<string, string>();
    }

    public Dictionary<string, string> GetStateVariables()
    {
        return new Dictionary<string, string>
        {
            ["SourceProtocolInfo"] = "",
            ["SinkProtocolInfo"] = SinkProtocolInfo,
            ["CurrentConnectionIDs"] = _currentConnectionIds,
            ["A_ARG_TYPE_ConnectionStatus"] = "OK",
            ["A_ARG_TYPE_ConnectionManager"] = "",
            ["A_ARG_TYPE_Direction"] = "Input",
            ["A_ARG_TYPE_ProtocolInfo"] = _currentProtocolInfo,
            ["A_ARG_TYPE_ConnectionID"] = "0",
            ["A_ARG_TYPE_AVTransportID"] = "0",
            ["A_ARG_TYPE_RcsID"] = "0"
        };
    }

    public void UpdateCurrentProtocolInfo(string protocolInfo)
    {
        if (string.IsNullOrWhiteSpace(protocolInfo))
            return;

        _currentProtocolInfo = protocolInfo;
        _currentConnectionIds = "0";
    }

    public string ScpdXml =>
        @"<?xml version=""1.0"" encoding=""utf-8""?>
<scpd xmlns=""urn:schemas-upnp-org:service-1-0"">
  <specVersion>
    <major>1</major>
    <minor>0</minor>
  </specVersion>
  <actionList>
    <action>
      <name>GetProtocolInfo</name>
      <argumentList>
        <argument><name>Source</name><direction>out</direction><relatedStateVariable>SourceProtocolInfo</relatedStateVariable></argument>
        <argument><name>Sink</name><direction>out</direction><relatedStateVariable>SinkProtocolInfo</relatedStateVariable></argument>
      </argumentList>
    </action>
    <action>
      <name>GetCurrentConnectionIDs</name>
      <argumentList>
        <argument><name>ConnectionIDs</name><direction>out</direction><relatedStateVariable>CurrentConnectionIDs</relatedStateVariable></argument>
      </argumentList>
    </action>
    <action>
      <name>GetCurrentConnectionInfo</name>
      <argumentList>
        <argument><name>ConnectionID</name><direction>in</direction><relatedStateVariable>A_ARG_TYPE_ConnectionID</relatedStateVariable></argument>
        <argument><name>RcsID</name><direction>out</direction><relatedStateVariable>A_ARG_TYPE_RcsID</relatedStateVariable></argument>
        <argument><name>AVTransportID</name><direction>out</direction><relatedStateVariable>A_ARG_TYPE_AVTransportID</relatedStateVariable></argument>
        <argument><name>ProtocolInfo</name><direction>out</direction><relatedStateVariable>A_ARG_TYPE_ProtocolInfo</relatedStateVariable></argument>
        <argument><name>PeerConnectionManager</name><direction>out</direction><relatedStateVariable>A_ARG_TYPE_ConnectionManager</relatedStateVariable></argument>
        <argument><name>PeerConnectionID</name><direction>out</direction><relatedStateVariable>A_ARG_TYPE_ConnectionID</relatedStateVariable></argument>
        <argument><name>Direction</name><direction>out</direction><relatedStateVariable>A_ARG_TYPE_Direction</relatedStateVariable></argument>
        <argument><name>Status</name><direction>out</direction><relatedStateVariable>A_ARG_TYPE_ConnectionStatus</relatedStateVariable></argument>
      </argumentList>
    </action>
    <action>
      <name>PrepareForConnection</name>
      <argumentList>
        <argument><name>RemoteProtocolInfo</name><direction>in</direction><relatedStateVariable>A_ARG_TYPE_ProtocolInfo</relatedStateVariable></argument>
        <argument><name>PeerConnectionManager</name><direction>in</direction><relatedStateVariable>A_ARG_TYPE_ConnectionManager</relatedStateVariable></argument>
        <argument><name>PeerConnectionID</name><direction>in</direction><relatedStateVariable>A_ARG_TYPE_ConnectionID</relatedStateVariable></argument>
        <argument><name>Direction</name><direction>in</direction><relatedStateVariable>A_ARG_TYPE_Direction</relatedStateVariable></argument>
        <argument><name>ConnectionID</name><direction>out</direction><relatedStateVariable>A_ARG_TYPE_ConnectionID</relatedStateVariable></argument>
        <argument><name>AVTransportID</name><direction>out</direction><relatedStateVariable>A_ARG_TYPE_AVTransportID</relatedStateVariable></argument>
        <argument><name>RcsID</name><direction>out</direction><relatedStateVariable>A_ARG_TYPE_RcsID</relatedStateVariable></argument>
      </argumentList>
    </action>
    <action>
      <name>ConnectionComplete</name>
      <argumentList>
        <argument><name>ConnectionID</name><direction>in</direction><relatedStateVariable>A_ARG_TYPE_ConnectionID</relatedStateVariable></argument>
      </argumentList>
    </action>
  </actionList>
  <serviceStateTable>
    <stateVariable sendEvents=""yes""><name>SourceProtocolInfo</name><dataType>string</dataType></stateVariable>
    <stateVariable sendEvents=""yes""><name>SinkProtocolInfo</name><dataType>string</dataType></stateVariable>
    <stateVariable sendEvents=""yes""><name>CurrentConnectionIDs</name><dataType>string</dataType></stateVariable>
    <stateVariable sendEvents=""no""><name>A_ARG_TYPE_ConnectionStatus</name><dataType>string</dataType><allowedValueList><allowedValue>OK</allowedValue><allowedValue>ContentFormallyDestroyed</allowedValue><allowedValue>Unknown</allowedValue></allowedValueList></stateVariable>
    <stateVariable sendEvents=""no""><name>A_ARG_TYPE_ConnectionManager</name><dataType>string</dataType></stateVariable>
    <stateVariable sendEvents=""no""><name>A_ARG_TYPE_Direction</name><dataType>string</dataType><allowedValueList><allowedValue>Input</allowedValue><allowedValue>Output</allowedValue></allowedValueList></stateVariable>
    <stateVariable sendEvents=""no""><name>A_ARG_TYPE_ProtocolInfo</name><dataType>string</dataType></stateVariable>
    <stateVariable sendEvents=""no""><name>A_ARG_TYPE_ConnectionID</name><dataType>i4</dataType></stateVariable>
    <stateVariable sendEvents=""no""><name>A_ARG_TYPE_AVTransportID</name><dataType>i4</dataType></stateVariable>
    <stateVariable sendEvents=""no""><name>A_ARG_TYPE_RcsID</name><dataType>i4</dataType></stateVariable>
  </serviceStateTable>
</scpd>";
}
