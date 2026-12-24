namespace PlayerDlna;

public sealed class DiagnosticsOptions
{
    public bool EnableFileLog { get; init; }
    public bool EnableHttpTrace { get; init; }

    // The file log is on by default (opt out with --no-file-log or PLAYERDLNA_NO_FILE_LOG=1).
    // --file-log is still accepted so older instructions keep working. HTTP tracing stays opt-in
    // because it records every request.
    public static DiagnosticsOptions FromStartupArgs(string[] args)
    {
        var fileLogDisabled = IsEnabled(Environment.GetEnvironmentVariable("PLAYERDLNA_NO_FILE_LOG")) ||
                              args.Any(arg => string.Equals(arg, "--no-file-log", StringComparison.OrdinalIgnoreCase));
        var httpTrace = IsEnabled(Environment.GetEnvironmentVariable("PLAYERDLNA_HTTP_TRACE")) ||
                        args.Any(arg => string.Equals(arg, "--http-trace", StringComparison.OrdinalIgnoreCase) ||
                                        string.Equals(arg, "--diagnostic-log", StringComparison.OrdinalIgnoreCase));

        return new DiagnosticsOptions
        {
            EnableFileLog = !fileLogDisabled,
            EnableHttpTrace = httpTrace
        };
    }

    private static bool IsEnabled(string? value)
    {
        return value is not null &&
               (value == "1" ||
                value.Equals("true", StringComparison.OrdinalIgnoreCase) ||
                value.Equals("yes", StringComparison.OrdinalIgnoreCase) ||
                value.Equals("on", StringComparison.OrdinalIgnoreCase));
    }
}
