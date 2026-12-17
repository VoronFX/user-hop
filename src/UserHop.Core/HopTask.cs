using System.ComponentModel;
using System.Diagnostics;
using static UserHop.Native.NativeMethods;

namespace UserHop;

internal enum TaskKind
{
    // Runs as the caller, elevated. The default for admin accounts.
    User,

    // Runs as SYSTEM. Required for standard accounts; optional for admins.
    System,
}

// The caller's own scheduled task, created the first time they add a hop.
internal static class HopTask
{
    public const string RegisterVerb = "register-task";

    private const string UserToken = "user";
    private const string SystemToken = "system";

    public static TaskKind? GetKind(Account caller)
    {
        var xml = TaskScheduler.Connect().GetTaskXml(TaskDefinition.FolderPath, TaskDefinition.TaskName(caller.Sid));
        return xml is null ? null : KindFromXml(xml);
    }

    public static TaskKind KindFromXml(string xml)
    {
        // A plain search instead of an XML parser, which would add megabytes to the native build. Task
        // Scheduler returns the XML it generated, with one principal.
        var start = xml.IndexOf("<UserId>", StringComparison.Ordinal);
        var end = start < 0 ? -1 : xml.IndexOf("</UserId>", start, StringComparison.Ordinal);
        var userId = end < 0 ? null : xml[(start + "<UserId>".Length)..end].Trim();
        return userId == WellKnownSids.LocalSystem.Value || string.Equals(userId, "SYSTEM", StringComparison.OrdinalIgnoreCase)
            ? TaskKind.System
            : TaskKind.User;
    }

    // requested is null to keep the existing kind, or to use the default for a new task.
    public static void EnsureRegistered(Account caller, HopConfig config, TaskKind? requested, TextWriter output)
    {
        // A standard account's task must run as SYSTEM: its own "highest privileges" token has no admin
        // rights, and switching sessions needs them.
        var isAdministrator = Account.GetLocalAdministrators().Contains(caller.Sid);
        if (!isAdministrator && requested == TaskKind.User)
        {
            throw new UserHopException("Standard accounts can't use --as-me: their hop task runs as SYSTEM, because the account itself has no admin rights.");
        }

        var existing = GetKind(caller);
        var wanted = isAdministrator ? requested ?? existing ?? TaskKind.User : TaskKind.System;
        if (existing == wanted)
        {
            return;
        }

        output.WriteLine(
            !isAdministrator ? "Setting up UserHop for your account needs an administrator: ask one to enter their password in the prompt."
            : existing is null ? "Setting up UserHop for your account; approve the administrator prompt once."
            : $"Switching your UserHop task to run as {(wanted == TaskKind.System ? "SYSTEM" : "you")}; approve the administrator prompt. Your saved passwords are cleared; each is asked for again on the next switch.");

        Process process;
        try
        {
            // ShellExecute has no "run as administrator" verb for .com files, so elevate UserHop.exe.
            process = Process.Start(new ProcessStartInfo(config.WorkerPath)
            {
                Arguments = $"{RegisterVerb} {caller.Sid.Value} {(wanted == TaskKind.System ? SystemToken : UserToken)}",
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
            })!;
        }
        catch (Win32Exception e)
        {
            throw new UserHopException(
                e.NativeErrorCode == ErrorCancelled
                    ? "Setup was cancelled at the administrator prompt."
                    : $"Couldn't open the administrator prompt: {e.Message}",
                e);
        }

        using (process)
        {
            process.WaitForExit();
            if (process.ExitCode != 0 || GetKind(caller) != wanted)
            {
                throw new UserHopException("Couldn't set up your UserHop task. Try again, or run 'userhop status' to check the installation.");
            }
        }
    }

    // Runs elevated, as "UserHop.exe register-task <caller SID> user|system". A task that runs as the
    // caller may only be created by the caller themselves. A SYSTEM task may be created for another
    // account, but only after the approving admin confirms which account gets it.
    public static void RegisterFromPrompt(string callerSid, string kindToken)
    {
        if (!Account.IsCurrentProcessElevated)
        {
            throw new UserHopException("This command must run elevated.");
        }

        TaskKind? kind = kindToken switch
        {
            UserToken => TaskKind.User,
            SystemToken => TaskKind.System,
            _ => null,
        };
        if (kind is null || !SidText.TryParse(callerSid, out var sid))
        {
            throw new UserHopException("Unexpected arguments.");
        }

        var caller = Account.FromSid(sid);
        var approver = Account.Current;
        var config = HopConfig.LoadInstalled();
        var previous = GetKind(caller);
        var scheduler = TaskScheduler.Connect();

        if (kind == TaskKind.User)
        {
            if (approver.Sid != caller.Sid)
            {
                throw new UserHopException("The administrator prompt was approved by a different account.");
            }

            scheduler.RegisterForUser(
                TaskDefinition.FolderName, TaskDefinition.TaskName(caller.Sid), TaskDefinition.Xml(caller, config.WorkerPath), caller, TaskDefinition.Sddl(caller.Sid));
        }
        else
        {
            if (approver.Sid != caller.Sid && !Dialogs.Confirm(
                $"Let {caller} switch users with UserHop?",
                $"{caller} will be able to switch to any account whose password they know, without a password prompt. They still need to know each password."))
            {
                throw new UserHopException("Not allowed by the administrator.");
            }

            scheduler.RegisterAsSystem(
                TaskDefinition.FolderName, TaskDefinition.TaskName(caller.Sid), TaskDefinition.SystemXml(caller, config.WorkerPath), TaskDefinition.Sddl(caller.Sid));
        }

        // Passwords stored by the previous identity can't be decrypted by the new one.
        if (previous is not null && previous != kind)
        {
            SecretStore.DeleteOwnedBy(caller.Sid);
        }
    }
}
