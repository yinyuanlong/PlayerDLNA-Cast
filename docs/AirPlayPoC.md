# AirPlay Sidecar PoC

## Goal

Validate and troubleshoot iPhone video AirPlay on Windows without touching the current DLNA renderer path.

## Current Result

The PoC is proven locally and the app now starts UxPlay as a managed sidecar when `uxplay-windows.exe` is available.

The current default sidecar arguments are:

```text
-d -hls 3
```

This mode matched Android-like third-party app behavior in local iPhone testing, including working video and audio.

The PoC tooling remains useful for regression checks, app-specific compatibility testing, and URL-capture experiments.

The validation scope is intentionally narrow:

- Discover a receiver from iPhone on the same local network
- Start an AirPlay session from Safari or Photos
- Confirm media playback, pause, stop, disconnect, and reconnect
- Capture enough logs to decide whether to productize the integration

## Non-Goals

- Screen mirroring
- DRM-protected playback
- Supporting every third-party iPhone app
- Replacing the existing DLNA path

## Recommended PoC Shape

Use an external AirPlay receiver as a sidecar process first.

That keeps the repo focused on validating behavior instead of reimplementing the protocol stack before the requirements are proven.

Suggested implementation order:

1. Run a known AirPlay receiver locally.
2. Verify iPhone discovery and session setup.
3. Record the exact receiver arguments and logs that succeed.
4. Only then decide whether to embed, wrap, or replace the receiver layer.

## Environment Checks

- Windows 10 or Windows 11
- iPhone and PC on the same subnet
- Bonjour or mDNS support available on Windows
- Local firewall allows discovery and receiver traffic
- A receiver binary available for the PoC

## Runbook

1. Build the current app.
2. Start the receiver sidecar.
3. Confirm the iPhone sees the receiver in the AirPlay list.
4. Start playback from Safari or Photos.
5. Verify audio/video, pause, stop, and reconnect behavior.
6. Save the receiver logs and note the iPhone/iOS version.

Example:

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\Invoke-AirPlayPoC.ps1 `
  -ReceiverExePath ".\third_party\uxplay\uxplay-windows.exe" `
  -ReceiverArguments "-n PlayerDlna-AirPlay"
```

For URL-capture experiments, run UxPlay with debug and HLS enabled:

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\Invoke-AirPlayPoC.ps1 `
  -ReceiverExePath ".\third_party\uxplay\uxplay-windows.exe" `
  -ReceiverArguments "-n PlayerDlna-AirPlay -d -hls 3"
```

The integrated app uses `-d -hls 3` by default because this mode has the best current iPhone third-party app compatibility in local testing.

Override the sidecar arguments before startup only when testing alternatives:

```powershell
$env:PLAYERDLNA_UXPLAY_ARGS="-d -hls 2"
dotnet run --project .\src\PlayerDlna\PlayerDlna.csproj
```

## Acceptance Criteria

- The receiver is discoverable from iPhone
- A Safari or Photos video can be played end to end
- Disconnecting and reconnecting does not require a restart
- The existing DLNA receiver still builds and runs

## Integration Decision

The selected product path is:

- Keep UxPlay separate from the DLNA runtime
- Let `AirPlaySidecarService` start, stop, and log the sidecar
- Use environment variables for executable path and argument overrides
- Avoid reimplementing the AirPlay protocol unless a future requirement justifies the cost and licensing risk

## References

- Apple Bonjour: https://developer.apple.com/bonjour/
- Apple MFi: https://mfi.apple.com/
- Apple CarPlay: https://developer.apple.com/carplay/
- UxPlay: https://github.com/antimof/Uxplay
