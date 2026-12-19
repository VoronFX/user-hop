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

    // Hooks come from the user's own registry, which any of their programs can change, so a hop from an
    // administrator terminal skips them rather than run them as administrator. Accounts with UAC off are
    // administrators everywhere anyway.
    private static List<string> Commands(SecurityIdentifier target, HookKind kind)
    {
        var commands = new[] { HopRecords.GetHook(null, kind), HopRecords.GetHook(target, kind) }.OfType<string>().ToList();
        if (commands.Count > 0 && Account.IsCurrentProcessUacElevated)
        {
            AuditLog.Warning(AuditEvent.HookFailed, $"Skipped the {kind} command: hooks don't run as administrator. Switch from a terminal without administrator rights to run them.");
            return [];
        }

        return commands;
    }

    // cmd.exe doesn't understand the \" escaping ArgumentList would add to quotes in the command. With
    // /s, it drops only the outer quotes added here and runs the command as typed.
    public static ProcessStartInfo StartInfo(string command) =>
        new(Path.Combine(Environment.SystemDirectory, "cmd.exe"), $"/d /s /c \"{command}\"")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
        };

    private static Process? Start(string command, HookKind kind)
    {
        try
        {
            return Process.Start(StartInfo(command));
        }
        catch (Win32Exception e)
        {
            AuditLog.Warning(AuditEvent.HookFailed, $"The {kind} command couldn't start: {e.Message}");
            return null;
        }
    }
}
