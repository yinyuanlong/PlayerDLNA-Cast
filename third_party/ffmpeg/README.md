# FFmpeg Runtime Bundle

Put the complete FFmpeg runtime used for GitHub release packaging here.

Expected local files:

```text
third_party/ffmpeg/ffmpeg.exe
third_party/ffmpeg/*.dll
third_party/ffmpeg/LICENSE.txt
```

`scripts/Publish-Green.ps1` prefers this directory over
`third_party/ffmpeg-static/` so release packages restore the previous shared
FFmpeg runtime shape. These binaries are git-ignored because redistribution
depends on the exact FFmpeg build and license obligations.
