namespace PlayerDlna.Playback;

public readonly record struct PlaybackProgressSnapshot(
    long PositionMs,
    long DurationMs,
    bool IsSeekable,
    bool CanPause)
{
    public static PlaybackProgressSnapshot Empty => new(0, 0, false, false);

    public string PositionText => FormatMilliseconds(PositionMs);
    public string DurationText => FormatMilliseconds(DurationMs);

    public static string FormatMilliseconds(long milliseconds)
    {
        if (milliseconds <= 0)
            return "0:00:00";

        var time = TimeSpan.FromMilliseconds(milliseconds);
        return $"{(int)time.TotalHours}:{time.Minutes:00}:{time.Seconds:00}";
    }
}
