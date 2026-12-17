using static UserHop.Native.NativeMethods;

namespace UserHop;

// Runs unelevated in the caller's session and hands the request to the caller's elevated task.
internal static class Launcher
{
    public static void Request(WorkerOperation operation, string targetNameOrSid)
    {
        var config = HopConfig.Load() ?? throw new UserHopException("UserHop isn't installed on this computer.");
        var caller = Account.Current;
        var target = Account.Resolve(targetNameOrSid);

        // The worker checks again; checking here too gives a clear message without starting it.
        var denial = Authorization.Check(config.Users, caller.Sid, target.Sid, Sessions.CurrentSessionId, Sessions.ConsoleSessionId);
        if (denial != HopDenial.None)
        {
            throw new UserHopException(Authorization.Describe(denial, caller, target));
        }

        if (operation == WorkerOperation.Hop)
        {
            Hooks.RunPreHop();
        }

        // Lets the worker's password prompt come to the front; processes started by Task
        // Scheduler can't take the foreground on their own.
        _ = AllowSetForegroundWindow(AsfwAny);

        try
        {
            TaskScheduler.Connect().Run(
                TaskDefinition.FolderPath, TaskDefinition.TaskName(caller.Sid), new WorkerRequest(operation, target.Sid).ToTaskArgument());
        }
        catch (Exception e) when (TaskScheduler.IsNotFound(e))
        {
            throw new UserHopException($"The UserHop task for {caller} is missing. An admin can recreate it with 'userhop install'.", e);
        }

        if (operation == WorkerOperation.Hop)
        {
            Hooks.StartPostHop();
        }
    }
}
