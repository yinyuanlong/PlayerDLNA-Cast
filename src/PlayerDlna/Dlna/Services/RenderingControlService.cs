namespace PlayerDlna.Dlna.Services;

public class RenderingControlService : IUpnpService
{
    public string ServiceType => "urn:schemas-upnp-org:service:RenderingControl:1";
    public string ServiceId => "urn:upnp-org:serviceId:RenderingControl";
    public string ControlUrl => "/RenderingControl/control";
    public string EventSubUrl => "/RenderingControl/event";
    public string ScpdUrl => "/RenderingControl/scpd.xml";

    private int _volume = 80;
    private bool _mute;

    public event Action? StateChanged;
    public event Func<int, bool>? VolumeRequested;
    public event Func<bool, bool>? MuteRequested;

    public Dictionary<string, string> HandleAction(string action, Dictionary<string, string> args)
    {
        return action switch
        {
            "GetVolume" => GetVolume(),
            "SetVolume" => SetVolume(args),
            "GetMute" => GetMute(),
            "SetMute" => SetMute(args),
            "ListPresets" => ListPresets(),
            "SelectPreset" => SelectPreset(),
            _ => throw new UpnpException(401, "No action by that name")
        };
    }

    private Dictionary<string, string> GetVolume()
    {
        return new Dictionary<string, string>
        {
            ["CurrentVolume"] = _volume.ToString()
        };
    }

    private Dictionary<string, string> SetVolume(Dictionary<string, string> args)
    {
        if (args.TryGetValue("DesiredVolume", out var vol) && int.TryParse(vol, out var v))
        {
            var requested = Math.Clamp(v, 0, 100);
            if (VolumeRequested?.Invoke(requested) != true)
                UpdateVolume(requested);
        }
        return new Dictionary<string, string>();
    }

    private Dictionary<string, string> GetMute()
    {
        return new Dictionary<string, string>
        {
            ["CurrentMute"] = _mute ? "1" : "0"
        };
    }

    private Dictionary<string, string> SetMute(Dictionary<string, string> args)
    {
        if (args.TryGetValue("DesiredMute", out var m))
        {
            var requested = m == "1" || m.Equals("true", StringComparison.OrdinalIgnoreCase);
            if (MuteRequested?.Invoke(requested) != true)
                UpdateMute(requested);
        }
        return new Dictionary<string, string>();
    }

    public void UpdateVolume(int volume)
    {
        var bounded = Math.Clamp(volume, 0, 100);
        if (_volume == bounded)
            return;

        _volume = bounded;
        StateChanged?.Invoke();
    }

    public void UpdateMute(bool mute)
    {
        if (_mute == mute)
            return;

        _mute = mute;
        StateChanged?.Invoke();
    }

    private Dictionary<string, string> ListPresets()
    {
        return new Dictionary<string, string>
        {
            ["PresetNameList"] = "FactoryDefaults"
        };
    }

    private Dictionary<string, string> SelectPreset()
    {
        return new Dictionary<string, string>();
    }

    public Dictionary<string, string> GetStateVariables()
    {
        return new Dictionary<string, string>
        {
            ["Mute"] = _mute ? "1" : "0",
            ["Volume"] = _volume.ToString(),
            ["PresetNameList"] = "FactoryDefaults",
            ["A_ARG_TYPE_Channel"] = "Master",
            ["A_ARG_TYPE_InstanceID"] = "0",
            ["A_ARG_TYPE_PresetName"] = "FactoryDefaults"
        };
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
      <name>ListPresets</name>
      <argumentList>
        <argument><name>InstanceID</name><direction>in</direction><relatedStateVariable>A_ARG_TYPE_InstanceID</relatedStateVariable></argument>
        <argument><name>CurrentPresetNameList</name><direction>out</direction><relatedStateVariable>PresetNameList</relatedStateVariable></argument>
      </argumentList>
    </action>
    <action>
      <name>SelectPreset</name>
      <argumentList>
        <argument><name>InstanceID</name><direction>in</direction><relatedStateVariable>A_ARG_TYPE_InstanceID</relatedStateVariable></argument>
        <argument><name>PresetName</name><direction>in</direction><relatedStateVariable>A_ARG_TYPE_PresetName</relatedStateVariable></argument>
      </argumentList>
    </action>
    <action>
      <name>GetVolume</name>
      <argumentList>
        <argument><name>InstanceID</name><direction>in</direction><relatedStateVariable>A_ARG_TYPE_InstanceID</relatedStateVariable></argument>
        <argument><name>Channel</name><direction>in</direction><relatedStateVariable>A_ARG_TYPE_Channel</relatedStateVariable></argument>
        <argument><name>CurrentVolume</name><direction>out</direction><relatedStateVariable>Volume</relatedStateVariable></argument>
      </argumentList>
    </action>
    <action>
      <name>SetVolume</name>
      <argumentList>
        <argument><name>InstanceID</name><direction>in</direction><relatedStateVariable>A_ARG_TYPE_InstanceID</relatedStateVariable></argument>
        <argument><name>Channel</name><direction>in</direction><relatedStateVariable>A_ARG_TYPE_Channel</relatedStateVariable></argument>
        <argument><name>DesiredVolume</name><direction>in</direction><relatedStateVariable>Volume</relatedStateVariable></argument>
      </argumentList>
    </action>
    <action>
      <name>GetMute</name>
      <argumentList>
        <argument><name>InstanceID</name><direction>in</direction><relatedStateVariable>A_ARG_TYPE_InstanceID</relatedStateVariable></argument>
        <argument><name>Channel</name><direction>in</direction><relatedStateVariable>A_ARG_TYPE_Channel</relatedStateVariable></argument>
        <argument><name>CurrentMute</name><direction>out</direction><relatedStateVariable>Mute</relatedStateVariable></argument>
      </argumentList>
    </action>
    <action>
      <name>SetMute</name>
      <argumentList>
        <argument><name>InstanceID</name><direction>in</direction><relatedStateVariable>A_ARG_TYPE_InstanceID</relatedStateVariable></argument>
        <argument><name>Channel</name><direction>in</direction><relatedStateVariable>A_ARG_TYPE_Channel</relatedStateVariable></argument>
        <argument><name>DesiredMute</name><direction>in</direction><relatedStateVariable>Mute</relatedStateVariable></argument>
      </argumentList>
    </action>
  </actionList>
  <serviceStateTable>
    <stateVariable sendEvents=""yes""><name>PresetNameList</name><dataType>string</dataType></stateVariable>
    <stateVariable sendEvents=""yes""><name>Mute</name><dataType>boolean</dataType></stateVariable>
    <stateVariable sendEvents=""yes""><name>Volume</name><dataType>ui2</dataType><allowedValueRange><minimum>0</minimum><maximum>100</maximum></allowedValueRange></stateVariable>
    <stateVariable sendEvents=""no""><name>A_ARG_TYPE_Channel</name><dataType>string</dataType><allowedValueList><allowedValue>Master</allowedValue></allowedValueList></stateVariable>
    <stateVariable sendEvents=""no""><name>A_ARG_TYPE_InstanceID</name><dataType>ui4</dataType></stateVariable>
    <stateVariable sendEvents=""no""><name>A_ARG_TYPE_PresetName</name><dataType>string</dataType></stateVariable>
  </serviceStateTable>
</scpd>";
}
