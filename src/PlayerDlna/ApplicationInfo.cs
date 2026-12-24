using System.Reflection;

namespace PlayerDlna;

internal static class ApplicationInfo
{
    public static string Version { get; } = GetVersion();

    private static string GetVersion()
    {
        var informationalVersion = typeof(ApplicationInfo).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion;

        if (string.IsNullOrWhiteSpace(informationalVersion))
            return "v0.1.0";

        var metadataIndex = informationalVersion.IndexOf('+');
        return metadataIndex >= 0 ? informationalVersion[..metadataIndex] : informationalVersion;
    }
}
