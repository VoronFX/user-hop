namespace UserHop;

// "UserHop.exe register-task <caller SID> user|system", run elevated by HopTask.EnsureRegistered. A
// task that runs as the caller may only be created by the caller themselves. A SYSTEM task may be
// created for another account, but only after the approving admin confirms which account gets it.
internal static class TaskRegistration
{
    // Returns false if the approving admin declines.
    public static bool Run(string callerSid, string kindToken)
    {
        if (!Account.IsCurrentProcessElevated)
        {
            throw new UserHopException("This command must run elevated.");
        }

        TaskKind? kind = kindToken switch
        {
            HopTask.UserToken => TaskKind.User,
            HopTask.SystemToken => TaskKind.System,
            _ => null,
        };
        if (kind is null || !SidText.TryParse(callerSid, out var sid))
        {
            throw new UserHopException("Unexpected arguments.");
        }

        var caller = Account.FromSid(sid);
        var approver = Account.Current;
        var config = HopConfig.LoadInstalled();
        var previous = HopTask.GetKind(caller);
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
                return false;
            }

            scheduler.RegisterAsSystem(
                TaskDefinition.FolderName, TaskDefinition.TaskName(caller.Sid), TaskDefinition.SystemXml(caller, config.WorkerPath), TaskDefinition.Sddl(caller.Sid));
        }

        // Passwords stored by the previous identity can't be decrypted by the new one.
        if (previous is not null && previous != kind)
        {
            SecretStore.DeleteOwnedBy(caller.Sid);
        }

        return true;
    }
}
