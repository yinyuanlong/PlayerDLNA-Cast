using System.Diagnostics;
using System.Globalization;
using System.IO;

namespace PlayerDlna;

// Keeps the receiver alive and accountable. Everything that goes wrong is written to the file
// log, an exception in a UI operation does not take the app down, and a fatal crash restarts the
// app unless it is crashing in a loop.
internal static class CrashGuard
{
    private static readonly TimeSpan RestartWindow = TimeSpan.FromMinutes(10);
    private const int MaxRestartsPerWindow = 3;
    private static readonly string CrashMarkerPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "PlayerDlna",
        "crashes.txt");

    public static void Install(Action<string> log, Action beforeRestart)
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            log($"FATAL EXCEPTION: {e.ExceptionObject}");
            if (e.IsTerminating && AllowRestart())
                Restart(log, beforeRestart);
        };

        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            log($"UNOBSERVED TASK EXCEPTION: {e.Exception}");
            e.SetObserved();
        };
    }

    // Records the crash and tells whether a restart is still reasonable: at most three restarts
    // within ten minutes, so a crash loop ends instead of flickering forever.
    private static bool AllowRestart()
    {
        try
        {
            var now = DateTime.UtcNow;
            var recent = File.Exists(CrashMarkerPath)
                ? File.ReadAllLines(CrashMarkerPath)
                    .Select(line => DateTime.TryParse(line, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var stamp) ? stamp : DateTime.MinValue)
                    .Where(stamp => now - stamp < RestartWindow)
                : [];

            var stamps = recent.Append(now).ToList();
            Directory.CreateDirectory(Path.GetDirectoryName(CrashMarkerPath)!);
            File.WriteAllLines(CrashMarkerPath, stamps.Select(stamp => stamp.ToString("O")));

            if (stamps.Count > MaxRestartsPerWindow)
                return false;

            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void Restart(Action<string> log, Action beforeRestart)
    {
        try
        {
            var executable = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(executable))
                return;

            // The new instance must not see this one as "already running".
            beforeRestart();
            log($"Restarting after crash: {executable}");
            Process.Start(new ProcessStartInfo(executable)
            {
                UseShellExecute = true,
                WorkingDirectory = AppContext.BaseDirectory
            });
        }
        catch (Exception ex)
        {
            log($"Restart after crash failed: {ex.Message}");
        }
    }
}
