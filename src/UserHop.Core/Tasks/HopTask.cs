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

    public const string UserToken = "user";
    public const string SystemToken = "system";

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
            throw new UserHopException("Standard accounts can't use --run-as me: their hop task runs as SYSTEM, because the account itself has no admin rights.");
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

        var exitCode = Elevation.Run(config.WorkerPath, $"{RegisterVerb} {caller.Sid.Value} {(wanted == TaskKind.System ? SystemToken : UserToken)}")
            ?? throw new UserHopException("Setup was cancelled.");
        if (exitCode != 0 || GetKind(caller) != wanted)
        {
            throw new UserHopException("Couldn't set up your UserHop task. Try again, or run 'userhop status' to check the installation.");
        }
    }
}
