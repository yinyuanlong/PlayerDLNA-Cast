using System.IO;

namespace PlayerDlna.Playback;

internal static class FfmpegExecutableResolver
{
    private const string PathEnvironmentVariable = "PLAYERDLNA_FFMPEG_PATH";

    public static string Resolve()
    {
        var candidates = new[]
        {
            Environment.GetEnvironmentVariable(PathEnvironmentVariable),
            Path.Combine(AppContext.BaseDirectory, "tools", "ffmpeg", "ffmpeg.exe"),
            Path.Combine(AppContext.BaseDirectory, "ffmpeg.exe")
        };

        var packagedPath = candidates
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(path => Path.GetFullPath(path!))
            .FirstOrDefault(File.Exists);

        return packagedPath ?? "ffmpeg";
    }
}
