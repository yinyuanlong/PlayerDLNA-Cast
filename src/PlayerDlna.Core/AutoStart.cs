using Microsoft.Win32;

namespace PlayerDlna;

// Run-at-startup entry in the current user's registry (HKCU\...\Run): no admin rights, per-user
// only, and no extra persistence - the registry itself is the single source of truth. An entry
// pointing at a moved exe counts as off, so re-checking the box refreshes the path.
public static class AutoStart
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "PlayerDlna";

    public static bool IsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath);
            return key?.GetValue(ValueName) is string path &&
                   !string.IsNullOrWhiteSpace(path) &&
                   string.Equals(path, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    public static void SetEnabled(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath);
            if (enabled)
                key.SetValue(ValueName, Environment.ProcessPath ?? string.Empty);
            else
                key.DeleteValue(ValueName, throwOnMissingValue: false);
        }
        catch
        {
            // A blocked registry write must not take the settings window down; the toggle just
            // will not stick and the next Refresh shows the real state.
        }
    }
}
