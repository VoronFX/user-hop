using System.Security.Principal;
using static UserHop.Native.NativeMethods;

namespace UserHop;

// Runs unelevated in the caller's session and hands the request to the caller's elevated task.
internal static class Launcher
{
    public static StageTimer Request(WorkerOperation operation, SecurityIdentifier target)
    {
        var timer = new StageTimer();
        _ = HopConfig.LoadInstalled();
        var caller = Account.Current;
        timer.Mark("settings");

        // The worker checks again; checking here too gives a clear message without starting it.
        var denial = Authorization.Check(caller.Sid, target, Sessions.IsActive(Sessions.CurrentSessionId));
        if (denial != HopDenial.None)
        {
            throw new UserHopException(Authorization.Describe(denial, caller));
        }

        timer.Mark("checks");

        if (operation == WorkerOperation.Hop)
        {
            Hooks.RunPreHop(target);
            timer.Mark("PreHop hook");
        }

        // Lets the worker's password prompt come to the front; processes started by Task
        // Scheduler can't take the foreground on their own.
        _ = AllowSetForegroundWindow(AsfwAny);

        try
        {
            TaskScheduler.Connect().Run(
                TaskDefinition.FolderPath, TaskDefinition.TaskName(caller.Sid), new WorkerRequest(operation, target).ToTaskArgument());
        }
        catch (Exception e) when (TaskScheduler.IsNotFound(e))
        {
            var name = Account.TryFromSid(target)?.Name ?? "<user>";
            throw new UserHopException($"You haven't set up UserHop yet. Run 'userhop add {name}' in a terminal.", e);
        }

        timer.Mark("task start request");

        if (operation == WorkerOperation.Hop)
        {
            Hooks.StartPostHop(target);
        }

        return timer;
    }
}
