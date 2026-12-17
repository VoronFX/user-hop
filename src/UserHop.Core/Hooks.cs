using System.ComponentModel;
using System.Diagnostics;
using System.Security.Principal;

namespace UserHop;

// Commands run around a hop, unelevated, as the user who hops: the ones for every hop first, then
// the target's own. Set with "userhop hook"; stored in the caller's hop record.
internal static class Hooks
{
    private static readonly TimeSpan s_preHopTimeout = TimeSpan.FromSeconds(15);

    public static void RunPreHop(SecurityIdentifier target)
    {
        foreach (var command in Commands(target, HookKind.PreHop))
        {
            using var process = Start(command, HookKind.PreHop);
            if (process is not null && !process.WaitForExit(s_preHopTimeout))
            {
                AuditLog.Warning(AuditEvent.HookFailed, $"The PreHop command didn't finish within {s_preHopTimeout.TotalSeconds:0} seconds; switching anyway.");
            }
        }
    }

    public static void StartPostHop(SecurityIdentifier target)
    {
        foreach (var command in Commands(target, HookKind.PostHop))
        {
            Start(command, HookKind.PostHop)?.Dispose();
        }
    }

    private static IEnumerable<string> Commands(SecurityIdentifier target, HookKind kind) =>
        new[] { HopRecords.GetHook(null, kind), HopRecords.GetHook(target, kind) }.OfType<string>();

    private static Process? Start(string command, HookKind kind)
    {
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
            AuditLog.Warning(AuditEvent.HookFailed, $"The {kind} command couldn't start: {e.Message}");
            return null;
        }
    }
}
