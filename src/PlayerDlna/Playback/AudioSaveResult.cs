namespace PlayerDlna.Playback;

public sealed record AudioSaveResult(bool Success, string OutputPath, string Message);
