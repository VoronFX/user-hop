using System.ComponentModel;
using System.Diagnostics;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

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
            using var hook = Start(command, HookKind.PreHop);
            if (hook is not null && !hook.WaitForExit(s_preHopTimeout))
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

    // cmd.exe doesn't understand the \" escaping ArgumentList would add to quotes in the command. With
    // /s, it drops only the outer quotes added here and runs the command as typed.
    public static ProcessStartInfo StartInfo(string command) =>
        new(Path.Combine(Environment.SystemDirectory, "cmd.exe"), $"/d /s /c \"{command}\"")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
        };

    // Hooks come from the user's own registry, which any of their programs can change, so from an
    // administrator terminal they start without administrator rights, or not at all. Accounts with UAC
    // off are administrators everywhere anyway.
    private static StartedHook? Start(string command, HookKind kind)
    {
        var info = StartInfo(command);
        try
        {
            if (!Account.IsCurrentProcessUacElevated)
            {
                return Process.Start(info) is { } process ? new StartedHook(process, null) : null;
            }

            if (UnelevatedProcess.TryStart(info.FileName, info.Arguments, out var handle))
            {
                return new StartedHook(null, handle);
            }

            AuditLog.Warning(AuditEvent.HookFailed, $"Skipped the {kind} command: hooks don't run as administrator, and no unelevated Explorer runs as you to start it with.");
            return null;
        }
        catch (Win32Exception e)
        {
            AuditLog.Warning(AuditEvent.HookFailed, $"The {kind} command couldn't start: {e.Message}");
            return null;
        }
    }

    // Started by Process.Start, or as a process handle by UnelevatedProcess.
    private sealed class StartedHook(Process? process, SafeProcessHandle? handle) : IDisposable
    {
        public bool WaitForExit(TimeSpan timeout) => process?.WaitForExit(timeout) ?? UnelevatedProcess.WaitForExit(handle!, timeout);

        public void Dispose()
        {
            process?.Dispose();
            handle?.Dispose();
        }
    }
}
