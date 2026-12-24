namespace PlayerDlna.Dlna.Services;

public class AVTransportService : IUpnpService
{
    public string ServiceType => "urn:schemas-upnp-org:service:AVTransport:1";
    public string ServiceId => "urn:upnp-org:serviceId:AVTransport";
    public string ControlUrl => "/AVTransport/control";
    public string EventSubUrl => "/AVTransport/event";
    public string ScpdUrl => "/AVTransport/scpd.xml";

    private string _transportState = "NO_MEDIA_PRESENT";
    private string _transportStatus = "OK";
    private string _currentUri = "";
    private string _currentUriMetaData = "";
    private string _currentTrackUri = "";
    private string _nextUri = "";
    private string _nextUriMetaData = "";
    private string _currentTrackDuration = "0:00:00";
    private string _currentMediaDuration = "0:00:00";
    private string _currentRelTime = "0:00:00";
    private bool _isSeekable;
    private string _currentTransportActions = "SetAVTransportURI";

    public event Action<string, string>? UriReceived;
    public event Action? StateChanged;
    public event Func<bool>? PlayRequested;
    public event Func<bool>? PauseRequested;
    public event Func<bool>? StopRequested;
    public event Func<string, string, bool>? SeekRequested;

    public Dictionary<string, string> HandleAction(string action, Dictionary<string, string> args)
    {
        return action switch
        {
            "SetAVTransportURI" => SetAVTransportURI(args),
            "SetNextAVTransportURI" => SetNextAVTransportURI(args),
            "GetDeviceCapabilities" => GetDeviceCapabilities(),
            "GetTransportInfo" => GetTransportInfo(),
            "GetPositionInfo" => GetPositionInfo(),
            "GetMediaInfo" => GetMediaInfo(),
            "GetTransportSettings" => GetTransportSettings(),
            "GetCurrentTransportActions" => GetCurrentTransportActions(),
            "Play" => Play(),
            "Stop" => Stop(),
            "Pause" => Pause(),
            "Seek" => Seek(args),
            "Next" => Empty(),
            "Previous" => Empty(),
            _ => throw new UpnpException(401, "No action by that name")
        };
    }

    private Dictionary<string, string> SetAVTransportURI(Dictionary<string, string> args)
    {
        var uri = args.GetValueOrDefault("CurrentURI", "");
        var metaData = args.GetValueOrDefault("CurrentURIMetaData", "");

        _currentUri = uri;
        _currentUriMetaData = metaData;
        _currentTrackUri = uri;
        _transportState = "STOPPED";
        _transportStatus = "OK";
        _currentTrackDuration = "0:00:00";
        _currentMediaDuration = "0:00:00";
        _currentRelTime = "0:00:00";
        _isSeekable = false;
        _currentTransportActions = "Play,Stop,Pause,Next,Previous";

        UriReceived?.Invoke(uri, metaData);
        StateChanged?.Invoke();

        return new Dictionary<string, string>();
    }

    private Dictionary<string, string> SetNextAVTransportURI(Dictionary<string, string> args)
    {
        _nextUri = args.GetValueOrDefault("NextURI", "");
        _nextUriMetaData = args.GetValueOrDefault("NextURIMetaData", "");
        StateChanged?.Invoke();
        return new Dictionary<string, string>();
    }

    private Dictionary<string, string> GetDeviceCapabilities()
    {
        return new Dictionary<string, string>
        {
            ["PlayMedia"] = "NETWORK",
            ["RecMedia"] = "NOT_IMPLEMENTED",
            ["RecQualityModes"] = "NOT_IMPLEMENTED"
        };
    }

    private Dictionary<string, string> GetTransportInfo()
    {
        return new Dictionary<string, string>
        {
            ["CurrentTransportState"] = _transportState,
            ["CurrentTransportStatus"] = _transportStatus,
            ["CurrentSpeed"] = "1"
        };
    }

    private Dictionary<string, string> GetPositionInfo()
    {
        return new Dictionary<string, string>
        {
            ["Track"] = "1",
            ["TrackDuration"] = _currentTrackDuration,
            ["TrackMetaData"] = _currentUriMetaData,
            ["TrackURI"] = _currentTrackUri,
            ["RelTime"] = _currentRelTime,
            ["AbsTime"] = _currentRelTime,
            ["RelCount"] = "0",
            ["AbsCount"] = "0"
        };
    }

    private Dictionary<string, string> GetMediaInfo()
    {
        return new Dictionary<string, string>
        {
            ["NrTracks"] = "1",
            ["MediaDuration"] = _currentMediaDuration,
            ["CurrentURI"] = _currentUri,
            ["CurrentURIMetaData"] = _currentUriMetaData,
            ["NextURI"] = _nextUri,
            ["NextURIMetaData"] = _nextUriMetaData,
            ["PlayMedium"] = "NETWORK",
            ["RecordMedium"] = "NOT_IMPLEMENTED",
            ["WriteStatus"] = "NOT_IMPLEMENTED"
        };
    }

    private Dictionary<string, string> GetTransportSettings()
    {
        return new Dictionary<string, string>
        {
            ["PlayMode"] = "NORMAL"
        };
    }

    private Dictionary<string, string> GetCurrentTransportActions()
    {
        return new Dictionary<string, string>
        {
            ["Actions"] = string.IsNullOrEmpty(_currentUri)
                ? "SetAVTransportURI"
                : _currentTransportActions
        };
    }

    private Dictionary<string, string> Play()
    {
        if (string.IsNullOrEmpty(_currentUri))
            throw new UpnpException(714, "Illegal MIME-Type");

        PlayRequested?.Invoke();
        _transportState = "PLAYING";
        StateChanged?.Invoke();
        return new Dictionary<string, string>();
    }

    private Dictionary<string, string> Stop()
    {
        StopRequested?.Invoke();
        _transportState = "STOPPED";
        StateChanged?.Invoke();
        return new Dictionary<string, string>();
    }

    private Dictionary<string, string> Pause()
    {
        PauseRequested?.Invoke();
        _transportState = "PAUSED_PLAYBACK";
        StateChanged?.Invoke();
        return new Dictionary<string, string>();
    }

    private Dictionary<string, string> Seek(Dictionary<string, string>? args = null)
    {
        args ??= new Dictionary<string, string>();
        var unit = args.GetValueOrDefault("Unit", "");
        var target = args.GetValueOrDefault("Target", "");

        if (!_isSeekable)
            throw new UpnpException(701, "Transition not available");

        if (!string.Equals(unit, "REL_TIME", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(unit, "ABS_TIME", StringComparison.OrdinalIgnoreCase))
            throw new UpnpException(710, "Seek mode not supported");

        var handled = SeekRequested?.Invoke(unit, target) ?? false;
        if (!handled)
            throw new UpnpException(711, "Seek target not supported");

        return new Dictionary<string, string>();
    }

    private Dictionary<string, string> Empty()
    {
        return new Dictionary<string, string>();
    }

    public Dictionary<string, string> GetStateVariables()
    {
        return new Dictionary<string, string>
        {
            ["TransportState"] = _transportState,
            ["TransportStatus"] = _transportStatus,
            ["PlaybackStorageMedium"] = "NETWORK",
            ["RecordStorageMedium"] = "NOT_IMPLEMENTED",
            ["PossiblePlaybackStorageMedia"] = "NETWORK",
            ["PossibleRecordStorageMedia"] = "NOT_IMPLEMENTED",
            ["CurrentPlayMode"] = "NORMAL",
            ["TransportPlaySpeed"] = "1",
            ["RecordMediumWriteStatus"] = "NOT_IMPLEMENTED",
            ["CurrentRecordQualityMode"] = "NOT_IMPLEMENTED",
            ["PossibleRecordQualityModes"] = "NOT_IMPLEMENTED",
            ["NumberOfTracks"] = "1",
            ["CurrentTrack"] = "1",
            ["CurrentTrackDuration"] = _currentTrackDuration,
            ["CurrentMediaDuration"] = _currentMediaDuration,
            ["CurrentTrackMetaData"] = _currentUriMetaData,
            ["CurrentTrackURI"] = _currentTrackUri,
            ["AVTransportURI"] = _currentUri,
            ["AVTransportURIMetaData"] = _currentUriMetaData,
            ["NextAVTransportURI"] = _nextUri,
            ["NextAVTransportURIMetaData"] = _nextUriMetaData,
            ["CurrentTransportActions"] = string.IsNullOrEmpty(_currentUri)
                ? "SetAVTransportURI"
                : _currentTransportActions,
            ["LastChange"] = BuildLastChange(),
            ["A_ARG_TYPE_SeekMode"] = "REL_TIME",
            ["A_ARG_TYPE_SeekTarget"] = _currentRelTime,
            ["A_ARG_TYPE_InstanceID"] = "0"
        };
    }

    public void UpdatePlaybackProgress(long positionMs, long durationMs, bool isSeekable)
    {
        var previousRelTime = _currentRelTime;
        var previousDuration = _currentMediaDuration;
        var previousSeekable = _isSeekable;

        _currentRelTime = FormatTime(positionMs);
        _currentTrackDuration = FormatTime(durationMs);
        _currentMediaDuration = FormatTime(durationMs);
        _isSeekable = isSeekable && durationMs > 0;
        _currentTransportActions = BuildCurrentTransportActions();

        if (_currentRelTime != previousRelTime ||
            _currentMediaDuration != previousDuration ||
            _isSeekable != previousSeekable)
            StateChanged?.Invoke();
    }

    public void UpdateTransportState(string transportState)
    {
        var normalized = NormalizeTransportState(transportState);
        if (_transportState == normalized)
            return;

        _transportState = normalized;
        _transportStatus = "OK";
        StateChanged?.Invoke();
    }

    private string BuildCurrentTransportActions()
    {
        return _isSeekable ? "Play,Stop,Pause,Seek,Next,Previous" : "Play,Stop,Pause,Next,Previous";
    }

    private static string NormalizeTransportState(string transportState)
    {
        return transportState switch
        {
            "PLAYING" => "PLAYING",
            "PAUSED_PLAYBACK" => "PAUSED_PLAYBACK",
            "TRANSITIONING" => "TRANSITIONING",
            "NO_MEDIA_PRESENT" => "NO_MEDIA_PRESENT",
            _ => "STOPPED"
        };
    }

    private static string FormatTime(long milliseconds)
    {
        if (milliseconds <= 0)
            return "0:00:00";

        var time = TimeSpan.FromMilliseconds(milliseconds);
        return $"{(int)time.TotalHours}:{time.Minutes:00}:{time.Seconds:00}";
    }

    private string BuildLastChange()
    {
        return
            "<Event xmlns=\"urn:schemas-upnp-org:metadata-1-0/AVT/\">" +
            "<InstanceID val=\"0\">" +
            $"<TransportState val=\"{EscapeXml(_transportState)}\"/>" +
            $"<TransportStatus val=\"{EscapeXml(_transportStatus)}\"/>" +
            "<CurrentPlayMode val=\"NORMAL\"/>" +
            "<TransportPlaySpeed val=\"1\"/>" +
            "<NumberOfTracks val=\"1\"/>" +
            "<CurrentTrack val=\"1\"/>" +
            $"<CurrentTrackDuration val=\"{EscapeXml(_currentTrackDuration)}\"/>" +
            $"<CurrentMediaDuration val=\"{EscapeXml(_currentMediaDuration)}\"/>" +
            $"<CurrentTrackMetaData val=\"{EscapeXml(_currentUriMetaData)}\"/>" +
            $"<RelativeTimePosition val=\"{EscapeXml(_currentRelTime)}\"/>" +
            $"<AbsoluteTimePosition val=\"{EscapeXml(_currentRelTime)}\"/>" +
            $"<CurrentTransportActions val=\"{EscapeXml(_currentTransportActions)}\"/>" +
            $"<AVTransportURI val=\"{EscapeXml(_currentUri)}\"/>" +
            $"<AVTransportURIMetaData val=\"{EscapeXml(_currentUriMetaData)}\"/>" +
            $"<CurrentTrackURI val=\"{EscapeXml(_currentTrackUri)}\"/>" +
            $"<NextAVTransportURI val=\"{EscapeXml(_nextUri)}\"/>" +
            $"<NextAVTransportURIMetaData val=\"{EscapeXml(_nextUriMetaData)}\"/>" +
            "</InstanceID>" +
            "</Event>";
    }

    private static string EscapeXml(string value)
    {
        return value
            .Replace("&", "&amp;")
            .Replace("<", "&lt;")
            .Replace(">", "&gt;")
            .Replace("\"", "&quot;");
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
      <name>SetAVTransportURI</name>
      <argumentList>
        <argument><name>InstanceID</name><direction>in</direction><relatedStateVariable>A_ARG_TYPE_InstanceID</relatedStateVariable></argument>
        <argument><name>CurrentURI</name><direction>in</direction><relatedStateVariable>AVTransportURI</relatedStateVariable></argument>
        <argument><name>CurrentURIMetaData</name><direction>in</direction><relatedStateVariable>AVTransportURIMetaData</relatedStateVariable></argument>
      </argumentList>
    </action>
    <action>
      <name>SetNextAVTransportURI</name>
      <argumentList>
        <argument><name>InstanceID</name><direction>in</direction><relatedStateVariable>A_ARG_TYPE_InstanceID</relatedStateVariable></argument>
        <argument><name>NextURI</name><direction>in</direction><relatedStateVariable>NextAVTransportURI</relatedStateVariable></argument>
        <argument><name>NextURIMetaData</name><direction>in</direction><relatedStateVariable>NextAVTransportURIMetaData</relatedStateVariable></argument>
      </argumentList>
    </action>
    <action>
      <name>GetDeviceCapabilities</name>
      <argumentList>
        <argument><name>InstanceID</name><direction>in</direction><relatedStateVariable>A_ARG_TYPE_InstanceID</relatedStateVariable></argument>
        <argument><name>PlayMedia</name><direction>out</direction><relatedStateVariable>PlaybackStorageMedium</relatedStateVariable></argument>
        <argument><name>RecMedia</name><direction>out</direction><relatedStateVariable>RecordStorageMedium</relatedStateVariable></argument>
        <argument><name>RecQualityModes</name><direction>out</direction><relatedStateVariable>CurrentRecordQualityMode</relatedStateVariable></argument>
      </argumentList>
    </action>
    <action>
      <name>GetTransportInfo</name>
      <argumentList>
        <argument><name>InstanceID</name><direction>in</direction><relatedStateVariable>A_ARG_TYPE_InstanceID</relatedStateVariable></argument>
        <argument><name>CurrentTransportState</name><direction>out</direction><relatedStateVariable>TransportState</relatedStateVariable></argument>
        <argument><name>CurrentTransportStatus</name><direction>out</direction><relatedStateVariable>TransportStatus</relatedStateVariable></argument>
        <argument><name>CurrentSpeed</name><direction>out</direction><relatedStateVariable>TransportPlaySpeed</relatedStateVariable></argument>
      </argumentList>
    </action>
    <action>
      <name>GetPositionInfo</name>
      <argumentList>
        <argument><name>InstanceID</name><direction>in</direction><relatedStateVariable>A_ARG_TYPE_InstanceID</relatedStateVariable></argument>
        <argument><name>Track</name><direction>out</direction><relatedStateVariable>CurrentTrack</relatedStateVariable></argument>
        <argument><name>TrackDuration</name><direction>out</direction><relatedStateVariable>CurrentTrackDuration</relatedStateVariable></argument>
        <argument><name>TrackMetaData</name><direction>out</direction><relatedStateVariable>CurrentTrackMetaData</relatedStateVariable></argument>
        <argument><name>TrackURI</name><direction>out</direction><relatedStateVariable>CurrentTrackURI</relatedStateVariable></argument>
        <argument><name>RelTime</name><direction>out</direction><relatedStateVariable>A_ARG_TYPE_SeekTarget</relatedStateVariable></argument>
        <argument><name>AbsTime</name><direction>out</direction><relatedStateVariable>A_ARG_TYPE_SeekTarget</relatedStateVariable></argument>
        <argument><name>RelCount</name><direction>out</direction><relatedStateVariable>A_ARG_TYPE_SeekTarget</relatedStateVariable></argument>
        <argument><name>AbsCount</name><direction>out</direction><relatedStateVariable>A_ARG_TYPE_SeekTarget</relatedStateVariable></argument>
      </argumentList>
    </action>
    <action>
      <name>GetMediaInfo</name>
      <argumentList>
        <argument><name>InstanceID</name><direction>in</direction><relatedStateVariable>A_ARG_TYPE_InstanceID</relatedStateVariable></argument>
        <argument><name>NrTracks</name><direction>out</direction><relatedStateVariable>NumberOfTracks</relatedStateVariable></argument>
        <argument><name>MediaDuration</name><direction>out</direction><relatedStateVariable>CurrentMediaDuration</relatedStateVariable></argument>
        <argument><name>CurrentURI</name><direction>out</direction><relatedStateVariable>AVTransportURI</relatedStateVariable></argument>
        <argument><name>CurrentURIMetaData</name><direction>out</direction><relatedStateVariable>AVTransportURIMetaData</relatedStateVariable></argument>
        <argument><name>NextURI</name><direction>out</direction><relatedStateVariable>NextAVTransportURI</relatedStateVariable></argument>
        <argument><name>NextURIMetaData</name><direction>out</direction><relatedStateVariable>NextAVTransportURIMetaData</relatedStateVariable></argument>
        <argument><name>PlayMedium</name><direction>out</direction><relatedStateVariable>PlaybackStorageMedium</relatedStateVariable></argument>
        <argument><name>RecordMedium</name><direction>out</direction><relatedStateVariable>RecordStorageMedium</relatedStateVariable></argument>
        <argument><name>WriteStatus</name><direction>out</direction><relatedStateVariable>RecordMediumWriteStatus</relatedStateVariable></argument>
      </argumentList>
    </action>
    <action>
      <name>GetTransportSettings</name>
      <argumentList>
        <argument><name>InstanceID</name><direction>in</direction><relatedStateVariable>A_ARG_TYPE_InstanceID</relatedStateVariable></argument>
        <argument><name>PlayMode</name><direction>out</direction><relatedStateVariable>CurrentPlayMode</relatedStateVariable></argument>
      </argumentList>
    </action>
    <action>
      <name>GetCurrentTransportActions</name>
      <argumentList>
        <argument><name>InstanceID</name><direction>in</direction><relatedStateVariable>A_ARG_TYPE_InstanceID</relatedStateVariable></argument>
        <argument><name>Actions</name><direction>out</direction><relatedStateVariable>CurrentTransportActions</relatedStateVariable></argument>
      </argumentList>
    </action>
    <action>
      <name>Play</name>
      <argumentList>
        <argument><name>InstanceID</name><direction>in</direction><relatedStateVariable>A_ARG_TYPE_InstanceID</relatedStateVariable></argument>
        <argument><name>Speed</name><direction>in</direction><relatedStateVariable>TransportPlaySpeed</relatedStateVariable></argument>
      </argumentList>
    </action>
    <action>
      <name>Stop</name>
      <argumentList>
        <argument><name>InstanceID</name><direction>in</direction><relatedStateVariable>A_ARG_TYPE_InstanceID</relatedStateVariable></argument>
      </argumentList>
    </action>
    <action>
      <name>Pause</name>
      <argumentList>
        <argument><name>InstanceID</name><direction>in</direction><relatedStateVariable>A_ARG_TYPE_InstanceID</relatedStateVariable></argument>
      </argumentList>
    </action>
    <action>
      <name>Seek</name>
      <argumentList>
        <argument><name>InstanceID</name><direction>in</direction><relatedStateVariable>A_ARG_TYPE_InstanceID</relatedStateVariable></argument>
        <argument><name>Unit</name><direction>in</direction><relatedStateVariable>A_ARG_TYPE_SeekMode</relatedStateVariable></argument>
        <argument><name>Target</name><direction>in</direction><relatedStateVariable>A_ARG_TYPE_SeekTarget</relatedStateVariable></argument>
      </argumentList>
    </action>
    <action>
      <name>Next</name>
      <argumentList>
        <argument><name>InstanceID</name><direction>in</direction><relatedStateVariable>A_ARG_TYPE_InstanceID</relatedStateVariable></argument>
      </argumentList>
    </action>
    <action>
      <name>Previous</name>
      <argumentList>
        <argument><name>InstanceID</name><direction>in</direction><relatedStateVariable>A_ARG_TYPE_InstanceID</relatedStateVariable></argument>
      </argumentList>
    </action>
  </actionList>
  <serviceStateTable>
    <stateVariable sendEvents=""yes""><name>LastChange</name><dataType>string</dataType></stateVariable>
    <stateVariable sendEvents=""yes""><name>TransportState</name><dataType>string</dataType><allowedValueList><allowedValue>STOPPED</allowedValue><allowedValue>PLAYING</allowedValue><allowedValue>PAUSED_PLAYBACK</allowedValue><allowedValue>TRANSITIONING</allowedValue><allowedValue>NO_MEDIA_PRESENT</allowedValue></allowedValueList></stateVariable>
    <stateVariable sendEvents=""yes""><name>TransportStatus</name><dataType>string</dataType><allowedValueList><allowedValue>OK</allowedValue><allowedValue>ERROR_OCCURRED</allowedValue></allowedValueList></stateVariable>
    <stateVariable sendEvents=""yes""><name>PlaybackStorageMedium</name><dataType>string</dataType></stateVariable>
    <stateVariable sendEvents=""yes""><name>RecordStorageMedium</name><dataType>string</dataType></stateVariable>
    <stateVariable sendEvents=""yes""><name>PossiblePlaybackStorageMedia</name><dataType>string</dataType></stateVariable>
    <stateVariable sendEvents=""yes""><name>PossibleRecordStorageMedia</name><dataType>string</dataType></stateVariable>
    <stateVariable sendEvents=""yes""><name>CurrentPlayMode</name><dataType>string</dataType><allowedValueList><allowedValue>NORMAL</allowedValue></allowedValueList></stateVariable>
    <stateVariable sendEvents=""yes""><name>TransportPlaySpeed</name><dataType>string</dataType><allowedValueList><allowedValue>1</allowedValue></allowedValueList></stateVariable>
    <stateVariable sendEvents=""yes""><name>RecordMediumWriteStatus</name><dataType>string</dataType></stateVariable>
    <stateVariable sendEvents=""yes""><name>CurrentRecordQualityMode</name><dataType>string</dataType></stateVariable>
    <stateVariable sendEvents=""yes""><name>PossibleRecordQualityModes</name><dataType>string</dataType></stateVariable>
    <stateVariable sendEvents=""yes""><name>NumberOfTracks</name><dataType>ui4</dataType></stateVariable>
    <stateVariable sendEvents=""yes""><name>CurrentTrack</name><dataType>ui4</dataType></stateVariable>
    <stateVariable sendEvents=""yes""><name>CurrentTrackDuration</name><dataType>string</dataType></stateVariable>
    <stateVariable sendEvents=""yes""><name>CurrentMediaDuration</name><dataType>string</dataType></stateVariable>
    <stateVariable sendEvents=""yes""><name>CurrentTrackMetaData</name><dataType>string</dataType></stateVariable>
    <stateVariable sendEvents=""yes""><name>CurrentTrackURI</name><dataType>string</dataType></stateVariable>
    <stateVariable sendEvents=""yes""><name>AVTransportURI</name><dataType>string</dataType></stateVariable>
    <stateVariable sendEvents=""yes""><name>AVTransportURIMetaData</name><dataType>string</dataType></stateVariable>
    <stateVariable sendEvents=""yes""><name>NextAVTransportURI</name><dataType>string</dataType></stateVariable>
    <stateVariable sendEvents=""yes""><name>NextAVTransportURIMetaData</name><dataType>string</dataType></stateVariable>
    <stateVariable sendEvents=""yes""><name>CurrentTransportActions</name><dataType>string</dataType></stateVariable>
    <stateVariable sendEvents=""no""><name>A_ARG_TYPE_InstanceID</name><dataType>ui4</dataType></stateVariable>
    <stateVariable sendEvents=""no""><name>A_ARG_TYPE_SeekMode</name><dataType>string</dataType><allowedValueList><allowedValue>REL_TIME</allowedValue><allowedValue>ABS_TIME</allowedValue></allowedValueList></stateVariable>
    <stateVariable sendEvents=""no""><name>A_ARG_TYPE_SeekTarget</name><dataType>string</dataType></stateVariable>
  </serviceStateTable>
</scpd>";
}
