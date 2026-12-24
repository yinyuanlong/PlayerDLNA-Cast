# Portable Release

PlayerDlna is released as a Windows x64 portable zip. Users should be able to extract the archive and run `PlayerDlna.exe` without installing VLC, FFmpeg, UxPlay, or the .NET Desktop Runtime separately.

## Release Shape

```text
PlayerDlna/
  PlayerDlna.exe
  libvlc/win-x64/...
  tools/
    ffmpeg/ffmpeg.exe
    ffmpeg/*.dll
    uxplay/uxplay-windows.exe
    uxplay/*.dll
    uxplay/plugin folders
  licenses/
  THIRD-PARTY-NOTICES.md
  README.txt
```

The release is `win-x64` only. Do not include `libvlc/win-x86` or `libvlc/win-arm64` in the x64 package.

## Build

Use the release script from the repository root:

```powershell
.\scripts\Publish-Green.ps1 `
  -Version 0.1.0
```

For a smaller VM-test package that matches the 0.1.2/0.1.4 sidecar shape,
use the slim sidecar mode:

```powershell
.\scripts\Publish-Green.ps1 `
  -Version 0.1.0 `
  -SlimSidecars
```

Prefer the complete FFmpeg runtime bundle for release packages. Place local sidecar assets under `third_party\ffmpeg\` and `third_party\uxplay\`. These binaries are git-ignored, but the release script copies them into the portable package.

For local Debug builds, `third_party\ffmpeg-static\ffmpeg.exe` is still copied into the app output when present. Release packaging intentionally prefers `third_party\ffmpeg\` so the portable zip restores the previous shared FFmpeg runtime shape.

If `-FfmpegPath` is not supplied, the script auto-detects FFmpeg in this order:

- `PLAYERDLNA_FFMPEG_PATH`
- `third_party\ffmpeg\ffmpeg.exe`
- `third_party\ffmpeg-static\ffmpeg.exe`
- `tools\ffmpeg\ffmpeg.exe`
- `tools\ffmpeg-static\ffmpeg.exe`
- `ffmpeg` on `PATH`

If `-UxPlayPath` is not supplied, the script checks:

- `PLAYERDLNA_UXPLAY_PATH`
- `third_party\uxplay\uxplay-windows.exe`
- `tools\uxplay\uxplay-windows.exe`

The script copies `ffmpeg.exe` plus any DLLs from the same FFmpeg directory. The restored release shape intentionally includes the shared FFmpeg runtime DLLs when `third_party\ffmpeg\` is present.
The script copies the complete UxPlay runtime directory, because `uxplay-windows.exe` depends on sibling DLLs and plugin folders.
When `-SlimSidecars` is passed, the script prefers `third_party\ffmpeg-static\ffmpeg.exe`, copies no FFmpeg runtime DLLs, and copies only `uxplay-windows.exe`.
The script fails if required sidecar binaries are missing unless `-AllowMissingSidecars` is passed for a local dry run.
It also fails if FFmpeg or UxPlay license files are missing unless `-AllowMissingThirdPartyLicenses` is passed for a local-only package.
For local assets, place FFmpeg licenses beside `third_party\ffmpeg-static\ffmpeg.exe` or `third_party\ffmpeg\ffmpeg.exe`, and UxPlay licenses beside `third_party\uxplay\uxplay-windows.exe`.

## Runtime Path Resolution

At runtime, FFmpeg is resolved in this order:

1. `PLAYERDLNA_FFMPEG_PATH`
2. `tools\ffmpeg\ffmpeg.exe`
3. `ffmpeg.exe` beside `PlayerDlna.exe`
4. `ffmpeg` from `PATH`

UxPlay is resolved in this order:

1. Explicit constructor path
2. `PLAYERDLNA_UXPLAY_PATH`
3. `tools\uxplay\uxplay-windows.exe`
4. `uxplay-windows.exe` beside `PlayerDlna.exe`
5. `tools\uxplay-windows\uxplay-windows.exe`

## Licensing

Do not publish a GitHub Release zip until `licenses/` and `THIRD-PARTY-NOTICES.md` identify the exact third-party binaries being redistributed. FFmpeg license obligations depend on the build used, and UxPlay is GPL-licensed.
