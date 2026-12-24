namespace PlayerDlna;

public sealed class DiagnosticsOptions
{
    public bool EnableFileLog { get; init; }
    public bool EnableHttpTrace { get; init; }

    public static DiagnosticsOptions FromStartupArgs(string[] args)
    {
        var fileLog = IsEnabled(Environment.GetEnvironmentVariable("PLAYERDLNA_FILE_LOG")) ||
                      args.Any(arg => string.Equals(arg, "--file-log", StringComparison.OrdinalIgnoreCase) ||
                                      string.Equals(arg, "--diagnostic-log", StringComparison.OrdinalIgnoreCase));
        var httpTrace = IsEnabled(Environment.GetEnvironmentVariable("PLAYERDLNA_HTTP_TRACE")) ||
                        args.Any(arg => string.Equals(arg, "--http-trace", StringComparison.OrdinalIgnoreCase) ||
                                        string.Equals(arg, "--diagnostic-log", StringComparison.OrdinalIgnoreCase));

        return new DiagnosticsOptions
        {
            EnableFileLog = fileLog,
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
