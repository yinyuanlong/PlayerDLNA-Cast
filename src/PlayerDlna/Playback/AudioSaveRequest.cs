namespace PlayerDlna.Playback;

public sealed record AudioSaveRequest(
    string SourceUrl,
    string OutputDirectory,
    string BaseFileName,
    AudioSaveFormat Format,
    long DurationMs);
