# Local Third-Party Sidecars

Place local redistribution assets here for development and release packaging.

The actual third-party binaries are intentionally git-ignored. Do not commit
downloaded executables, DLLs, plugin folders, or archives to the repository.

Expected local layout:

```text
third_party/
  ffmpeg/
    ffmpeg.exe
    *.dll
    LICENSE.txt
  ffmpeg-static/
    ffmpeg.exe
    LICENSE.txt
  uxplay/
    uxplay-windows.exe
    LICENSE or LICENSE.rtf
    *.dll
    plugin folders such as platforms/, imageformats/, tls/
```

`dotnet build` copies these files into the app output under `tools/` when they
exist locally. `scripts/Publish-Green.ps1` also reads from these locations when
explicit paths are not supplied.

Current default split:

- `third_party/ffmpeg-static/` is used by normal local builds.
- `third_party/ffmpeg/` is preferred by release packaging to restore the shared
  FFmpeg runtime shape.
- `third_party/uxplay/` is copied as a complete runtime directory for both local
  builds and release packaging.
