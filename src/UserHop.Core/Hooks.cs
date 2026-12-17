using System.ComponentModel;
using System.Diagnostics;
using Microsoft.Win32;

namespace UserHop;

// Per-user commands run around a hop, unelevated, as the user who hops. Set as string values
// PreHop and PostHop under HKCU\Software\UserHop.
internal static class Hooks
{
    private const string KeyPath = @"Software\UserHop";
    private static readonly TimeSpan s_preHopTimeout = TimeSpan.FromSeconds(15);

    public static void RunPreHop()
    {
        using var process = Start("PreHop");
        if (process is not null && !process.WaitForExit(s_preHopTimeout))
        {
            AuditLog.Warning(AuditEvent.HookFailed, $"The PreHop command didn't finish within {s_preHopTimeout.TotalSeconds:0} seconds; hopping anyway.");
        }
    }

    public static void StartPostHop() => Start("PostHop")?.Dispose();

    private static Process? Start(string name)
    {
        using var key = Registry.CurrentUser.OpenSubKey(KeyPath);
        if (key?.GetValue(name) is not string command || string.IsNullOrWhiteSpace(command))
        {
            return null;
        }

        try
        {
            return Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"))
            {
                ArgumentList = { "/d", "/c", command },
                CreateNoWindow = true,
                UseShellExecute = false,
            });
        }
        catch (Win32Exception e)
        {
            AuditLog.Warning(AuditEvent.HookFailed, $"The {name} command couldn't start: {e.Message}");
            return null;
        }
    }
}
