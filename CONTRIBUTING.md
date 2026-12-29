# Contributing

This repository is a Windows DLNA receiver built on `.NET 10`, `WPF`, and `LibVLCSharp`.

## Scope

Please keep contributions aligned with the current product shape:

- Discoverable on the local network as a DLNA receiver
- Accept media URLs from DLNA/UPnP controller apps and play them reliably
- Keep the borderless floating UI lightweight and responsive

Large redesigns or feature expansions are better discussed in an issue first.

## Development Notes

- Target framework: `.NET 10` (`net10.0-windows`)
- UI stack: `WPF`
- Embedded playback: `LibVLCSharp`
- Keep changes focused and easy to verify
- Do not commit build output (`bin/`, `obj/`) or temporary debug folders

## Before Opening a PR

1. Build the solution successfully with `dotnet build .\PlayerDlna.sln`.
2. Keep existing DLNA casting and keyboard/floating UI behavior working.
3. Update `README.md` when adding user-facing options or behavior changes.

## Reporting Issues

When reporting playback or discovery problems, include:

- Windows version
- Casting app used
- Whether the device is discovered
- Whether `SetAVTransportURI` is received
- Whether VLC playback starts
- Relevant log excerpts from `%LOCALAPPDATA%\PlayerDlna\logs` (or exported diagnostics)
