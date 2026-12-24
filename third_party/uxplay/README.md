# UxPlay Runtime

Put the complete local `uxplay-windows` runtime here, not just
`uxplay-windows.exe`.

Required local files:

```text
third_party/uxplay/uxplay-windows.exe
third_party/uxplay/LICENSE or LICENSE.rtf
third_party/uxplay/*.dll
third_party/uxplay/platforms/
```

The whole runtime directory is copied to `tools/uxplay/` for development builds
and portable releases when it exists locally.

These files are git-ignored because UxPlay and its bundled runtime components
must be redistributed with their exact license notices in release artifacts, not
as source-repository binaries.
