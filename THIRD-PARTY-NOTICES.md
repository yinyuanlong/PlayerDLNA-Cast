# Third-Party Notices

PlayerDlna release zips may include third-party runtime components so the app can run as a portable Windows package.

## LibVLC / VLC Runtime

- Component: LibVLC runtime from `VideoLAN.LibVLC.Windows`
- Project: https://www.videolan.org/vlc/libvlc.html
- Package: https://www.nuget.org/packages/VideoLAN.LibVLC.Windows
- License: VideoLAN/VLC component licenses apply. Keep the license files shipped with the runtime package when redistributing.

## LibVLCSharp

- Component: `LibVLCSharp.WPF`
- Project: https://github.com/videolan/libvlcsharp
- Package: https://www.nuget.org/packages/LibVLCSharp.WPF
- License: See the package and upstream repository license.

## FFmpeg

- Component: `ffmpeg.exe` plus sibling FFmpeg runtime DLLs when a shared FFmpeg bundle is used
- Project: https://ffmpeg.org/
- License: FFmpeg may be distributed under LGPL or GPL depending on build configuration. The release package must include the license text for the exact local bundle being redistributed.

## .NET Runtime

- Component: .NET 10 Windows Desktop runtime files in self-contained releases
- Project: https://dotnet.microsoft.com/
- License: Microsoft .NET license terms apply.
