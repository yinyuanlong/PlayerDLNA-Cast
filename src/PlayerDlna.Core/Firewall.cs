using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace PlayerDlna;

// Reads the Windows Firewall configuration (no elevation needed) and can add an inbound allow
// rule for the executable (one UAC confirmation). Without a rule, phones cannot reach the
// renderer and the app has no way to notice - this is the most common "phone cannot find me"
// cause on a fresh machine.
public static class Firewall
{
    private const int NetFwActionAllow = 1;
    private const int NetFwDirectionIn = 1;
    private const int NetFwProfileAny = 2147483647; // all four profiles
    public const string RuleName = "PlayerDlna renderer";

    public static bool HasInboundAllowRule(string executablePath)
    {
        try
        {
            var type = Type.GetTypeFromProgID("HNetCfg.FwPolicy2");
            if (type is null)
                return true; // cannot check (firewall service missing): assume it will work

            var policy = (dynamic)Activator.CreateInstance(type)!;
            foreach (var rule in (dynamic)policy.Rules)
            {
                if (rule.Direction != NetFwDirectionIn || rule.Action != NetFwActionAllow || !rule.Enabled)
                    continue;

                var application = (string?)rule.ApplicationName;
                if (!string.IsNullOrWhiteSpace(application) &&
                    application.Equals(executablePath, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }
        catch
        {
            return true; // cannot check: do not nag the user
        }
    }

    // Launches netsh elevated (UAC prompt). Returns false when the user declined or the launch
    // failed; the caller re-checks HasInboundAllowRule afterwards.
    public static bool AddAllowRule(string executablePath, Action<string> log)
    {
        var arguments = $"advfirewall firewall add rule name=\"{RuleName}\" dir=in action=allow " +
                        $"program=\"{executablePath}\" enable=yes profile=any";
        log($"firewall: launching elevated rule add: netsh {arguments}");

        try
        {
            using var process = Process.Start(new ProcessStartInfo("netsh", arguments)
            {
                Verb = "runas",
                UseShellExecute = true,
                CreateNoWindow = true
            });
            return process is not null;
        }
        catch (Exception ex)
        {
            log($"firewall: rule add failed: {ex.Message}");
            return false;
        }
    }
}
