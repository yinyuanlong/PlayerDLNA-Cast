# PlayerDlna Implementation Notes

This document describes the current baseline implementation so future work can continue from a stable starting point.

## Goal

The current version focuses on the most important end-to-end path:

- Let Android casting apps discover the desktop app on the local network
- Accept a media URL from the controller app
- Play that URL directly inside the Windows app

The baseline does not attempt to be a fully compliant DLNA renderer across all controller apps. It prioritizes a working media handoff and playback path.

## High-Level Structure

### `DmrDevice`

File: `src/PlayerDlna/Dlna/DmrDevice.cs`

Responsibilities:

- Compose the DMR runtime
- Start the local HTTP server
- Start SSDP announcements and search responses
- Register SOAP services
- Forward received URIs and transport state changes upward

Implementation notes:

- Prefers port `9199`
- Falls back to alternate ports if the preferred port is unavailable
- Uses the default friendly name format `PlayerDlna (MachineName)`
- Reports its lifecycle through `ServiceStateChanged`: `Ready`, `WaitingForNetwork`, or `Stopped`
- Rebuilds the HTTP and SSDP runtime by itself after the network is lost, restored, or re-addressed, so the app does not need to be restarted (see [Network Recovery Flow](#network-recovery-flow))
- Never raises `Log` or `ServiceStateChanged` while holding its lifecycle lock. Notifications raised under the lock are queued and flushed afterwards, so a busy UI thread cannot delay or deadlock shutdown

### `HttpServer`

File: `src/PlayerDlna/Dlna/HttpServer.cs`

Responsibilities:

- Serve `description.xml`
- Serve each service SCPD
- Handle SOAP control requests
- Handle SUBSCRIBE and UNSUBSCRIBE

Implementation notes:

- Uses `TcpListener` directly
- Reads HTTP headers and bodies from raw bytes so `Content-Length` is interpreted as bytes, not UTF-8 characters
- Handles `Expect: 100-continue` before reading SOAP bodies
- Supports optional detailed HTTP/SOAP trace logging through diagnostics switches

### `SsdpPublisher`

File: `src/PlayerDlna/Dlna/SsdpPublisher.cs`

Responsibilities:

- Listen for `M-SEARCH`
- Respond as a `MediaRenderer`
- Periodically send `ssdp:alive`
- Send `ssdp:byebye` during shutdown without blocking process exit indefinitely
- Report socket faults through `FaultDetected` so `DmrDevice` can rebuild the runtime

The current implementation responds for:

- `upnp:rootdevice`
- `uuid:...`
- `urn:schemas-upnp-org:device:MediaRenderer:1`
- `AVTransport`
- `RenderingControl`
- `ConnectionManager`

### SOAP Service Layer

Folder: `src/PlayerDlna/Dlna/Services/`

#### `AVTransportService`

This is the core service for the current baseline.

Responsibilities:

- Accept `SetAVTransportURI`
- Store the current URI and metadata
- Return minimal transport state values
- Perform minimal `Play`, `Pause`, and `Stop` state transitions
- Report duration, relative time, and seek capability as playback progress is detected
- Accept both `REL_TIME` and `ABS_TIME` seek modes

Important note:

- These DLNA control semantics are intentionally minimal
- Actual playback behavior is handled by the embedded VLC host

#### `RenderingControlService`

This is currently a compatibility-oriented minimal implementation. It tracks volume and mute state and forwards controller volume requests into the local VLC player. The local app, LibVLC, and DLNA `RenderingControl` volume are synchronized independently from the Windows system volume.

#### `ConnectionManagerService`

This returns a minimal usable protocol declaration and connection info so controller apps treat the receiver as valid.

### `VlcPlayerHost`

File: `src/PlayerDlna/Playback/VlcPlayerHost.cs`

Responsibilities:

- Initialize `LibVLC`
- Create the `MediaPlayer`
- Choose between direct playback and a local FFmpeg relay path
- Emit playback logs and state changes
- Support local play, pause, stop, seek, replay-after-end, progress reporting, and playback diagnostics

Implementation notes:

- Live or HLS-like streams can be restreamed through a local FFmpeg relay to reduce demux discontinuity
- Seekable VOD sources such as `video/mp4` stay on direct playback so duration and seek metadata remain available
- Fixed-duration playback is prepared for replay after `EndReached` by stopping LibVLC internally while preserving the UI's ended/progress state
- Seek requests are issued off the UI thread to avoid freezing the WPF process during LibVLC seek operations
- Playback diagnostics currently surface bitrate, discontinuity, and lost-frame counters

### `MainViewModel`

File: `src/PlayerDlna/ViewModels/MainViewModel.cs`

Responsibilities:

- Bridge the UI with the DLNA layer and VLC layer
- Receive URIs, logs, and playback state changes
- Manage UI-visible status text, including `Waiting for network` while the DLNA service is offline
- Expose local control commands

The current UI focuses on:

- Device name
- Current status
- Video surface
- Player fullscreen mode
- AirPlay status with advanced AirPlay controls in the Debug Info window
- Playback profile, local progress text, and a seek slider
- Local volume slider synchronized with DLNA volume
- Current stream URL
- Metadata
- Playback diagnostics
- Runtime log
- Basic local playback controls

### `MainWindow`

File: `src/PlayerDlna/MainWindow.xaml` and `src/PlayerDlna/MainWindow.xaml.cs`

Responsibilities:

- Host the `VideoView`, the header panel, and the control panel
- Provide fullscreen mode with chrome that appears when the cursor touches the top or bottom edge
- Handle keyboard shortcuts and show the shortcut OSD

Implementation notes:

- LibVLCSharp.WPF renders video into a child HWND, so WPF elements in the main window can never draw on top of it. LibVLCSharp.WPF moves the `VideoView.Content` into a separate transparent window that is aligned over the video. This overlay is the only place where UI can float above the video.
- In windowed mode the header and control panel are rows of the main layout. Entering fullscreen moves both panels into the overlay and lets the video surface span the whole window. Revealing or hiding the panels only toggles their visibility, so the video is never resized while hovering.
- The overlay window is kept non-activating (`WM_MOUSEACTIVATE` answered with `MA_NOACTIVATE`). A click inside it activates the main window instead, which keeps the keyboard shortcuts working after a floating control was clicked.
- Styles that the panels need while they live in the overlay have to be application-level resources (`App.xaml`), because window-level resources of `MainWindow` are not reachable from the overlay window.
- While there is no active video, the empty screen plays a small idle animation: ripples expanding around the icon and a pulsing status dot. It stops as soon as video is active and is skipped entirely when Windows has animations turned off.

## Network Recovery Flow

`DmrDevice` recovers on its own; the app does not have to be restarted after a network change.

1. A `NetworkChange` notification (address or availability change) or an SSDP socket fault schedules a rebuild. Address changes always trigger a rebuild because after sleep/wake or a Wi-Fi reconnect the address is often unchanged while the old sockets are dead.
2. Notifications are debounced for 1.5 seconds. A service that is already running is rebuilt at most once every 10 seconds, so a burst of notifications or a flapping adapter results in a single rebuild.
3. The HTTP server and SSDP publisher are disposed and started again on the current best local address, then the renderer announces itself over SSDP.
4. If no usable network exists, the device reports `WaitingForNetwork` and keeps probing every 5 seconds with a back-off up to 60 seconds. The probe interval resets whenever the OS reports a network change.

The UI shows `Waiting for network...` (with an amber status dot on the empty screen) while the service is down and returns to the normal status once the service is back.

## Current Baseline Flow

Typical runtime flow:

1. The app starts
2. `DmrDevice` starts HTTP and SSDP services
3. An Android casting app discovers the device
4. The controller reads `description.xml` and the service SCPD files
5. The controller calls `SetAVTransportURI`
6. `MainViewModel` receives the URI event
7. `VlcPlayerHost` classifies the stream and either plays it directly or through a local FFmpeg relay

## Diagnostics

File: `src/PlayerDlna/DiagnosticsOptions.cs`

Diagnostics are disabled by default to keep normal sessions quiet and avoid unnecessary file creation.

Startup switches:

- `--file-log`: writes app, DLNA, VLC, and AirPlay logs to `%LOCALAPPDATA%\PlayerDlna\logs`
- `--http-trace`: enables detailed HTTP/SOAP timing, selected headers, and SOAP body/response snippets
- `--diagnostic-log`: enables both file logging and HTTP tracing

Environment variables:

- `PLAYERDLNA_FILE_LOG=1`
- `PLAYERDLNA_HTTP_TRACE=1`

The detailed HTTP trace exists mainly to diagnose controller-specific delays, malformed requests, and SOAP action timing.

## Shutdown Behavior

The app uses WPF `ShutdownMode=OnMainWindowClose` and explicitly assigns the main window so closing the window initiates application shutdown.

Shutdown order:

1. Stop and dispose the VLC host
2. Stop and dispose the AirPlay sidecar
3. Stop and dispose the DLNA DMR, including HTTP, SSDP, and eventing
4. Dispose optional file logging

`SsdpPublisher` bounds its shutdown `ssdp:byebye` wait so a network cleanup issue cannot hold the app open indefinitely. `DmrDevice.Dispose()` cancels any pending network recovery and does not wait on event subscribers. `App.OnExit` also starts a short watchdog that forces process exit only if cleanup has not completed after a few seconds. This prevents stale background processes in non-elevated Windows sessions.

## Why This Works But Is Not Yet A Full DMR

Two main reasons:

1. The DLNA control surface is only minimally implemented
2. The local playback loop is not yet fully synchronized with every controller app's expectations

So the current shape is best understood as:

- A discoverable DMR-compatible shell
- Combined with a local VLC-based player

Rather than a thoroughly compatibility-tested full renderer implementation.

## Known Issues

- Some Android apps may show two device entries
- Remote playback controls are not consistently reliable
- Some controller apps still do not expose a progress bar even after duration and seek state are reported
- Controller compatibility around eventing, progress sync, and seek UX still needs further tuning

## Why This Baseline Matters

This version already proves the most important path in practice:

- The device can be discovered
- A real stream URL can be delivered
- The app can play that stream directly

Future work on compatibility, fullscreen experience, buffering, and persisted settings should build on this baseline instead of replacing it.

## AirPlay Sidecar

AirPlay support is implemented as a sidecar integration instead of a DLNA extension.

File: `src/PlayerDlna/AirPlay/AirPlaySidecarService.cs`

Responsibilities:

- Locate `uxplay-windows.exe`
- Start UxPlay with the receiver name `PlayerDlna-AirPlay`
- Use `-d -hls 3` by default for better iPhone third-party app compatibility
- Forward stdout and stderr into the app log
- Stop the sidecar when the app exits

Configuration:

- `PLAYERDLNA_UXPLAY_PATH` overrides the UxPlay executable path
- `PLAYERDLNA_UXPLAY_ARGS` overrides the default extra arguments

Runtime path resolution:

1. Explicit constructor path
2. `PLAYERDLNA_UXPLAY_PATH`
3. `tools\uxplay\uxplay-windows.exe` beside the app
4. `uxplay-windows.exe` beside the app
5. `tools\uxplay-windows\uxplay-windows.exe` beside the app

The main window shows only user-facing AirPlay status. Start/stop controls and
their immediate action feedback are kept in the Debug Info window because they
are diagnostic controls and can be hard to perceive in packaged builds.

The integration intentionally keeps UxPlay separate from `DmrDevice` and `VlcPlayerHost`.
DLNA continues to use the embedded VLC path, while AirPlay playback is handled by the UxPlay sidecar window/pipeline.

The repo also includes `docs/AirPlayPoC.md` and `scripts/Invoke-AirPlayPoC.ps1` for repeatable sidecar experiments and troubleshooting.
