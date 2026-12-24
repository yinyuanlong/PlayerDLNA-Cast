# TODO

- Continue validating controller-side seek/progress behavior across more Android and iOS casting apps.
- Compare PlayerDlna DMR SOAP and ConnectionManager behavior against standalone VLC's UPnP/DLNA renderer behavior for any remaining controller-specific incompatibilities.
- Validate whether specific controllers require additional `LastChange` fields, different polling responses, or stricter protocol info/current connection reporting.
- Validate AirPlay sidecar compatibility across more iPhone apps using the default `-d -hls 3` UxPlay arguments.
- Validate the portable release package on a clean Windows machine without .NET, VLC, FFmpeg, or UxPlay installed globally.
