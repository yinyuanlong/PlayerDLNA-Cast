# Contributing

This repository is maintained as a pragmatic baseline for a Windows DLNA receiver prototype.

## Scope

Please keep contributions aligned with the current product shape:

- Discoverable on the local network as a DLNA receiver
- Accept a stream URL from a controller app
- Play the stream directly inside the desktop app

Large redesigns or feature expansions are better discussed in an issue first.

## Development Notes

- Target framework: `.NET 8`
- UI stack: `WPF`
- Embedded playback: `LibVLCSharp`
- Keep changes focused and easy to verify
- Do not commit build output or temporary debug folders

## Before Opening a PR

1. Build the solution successfully.
2. Keep the existing behavior working.
3. Document visible behavior changes in `README.md` or `IMPLEMENTATION.md` when needed.

## Reporting Issues

When reporting playback or discovery problems, include:

- Windows version
- Android casting app used
- Whether the device is discovered
- Whether `SetAVTransportURI` is received
- Whether VLC playback starts
- Relevant log excerpts
