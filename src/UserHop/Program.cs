using UserHop;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        ProcessHardening.Apply();
        try
        {
            if (WorkerRequest.TryParse(args, out var request))
            {
                Worker.Run(request);
                return 0;
            }

            if (args is [HopTask.RegisterVerb, var sid])
            {
                HopTask.RegisterForCurrentUser(sid);
                return 0;
            }

            if (args is ["hop", var target])
            {
                _ = Launcher.Request(WorkerOperation.Hop, target);
                return 0;
            }

            Dialogs.Error(
                "UserHop was started with unexpected arguments",
                "Shortcuts should run: UserHop.exe hop <user>. For setup commands, run 'userhop help' in a terminal.");
            return 2;
        }
        catch (UserHopException e)
        {
            Dialogs.Error("UserHop couldn't switch users", e.Message);
            return 1;
        }
#pragma warning disable CA1031 // Last-resort handler: a windowless app must show the error somewhere.
        catch (Exception e)
#pragma warning restore CA1031
        {
            Dialogs.Error("UserHop failed unexpectedly", e.ToString());
            return 1;
        }
    }
}
