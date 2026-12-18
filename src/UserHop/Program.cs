using UserHop;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        ProcessHardening.Apply();
        var terminal = Terminal.Attach();
        try
        {
            if (RunInternal(args) is { } exitCode)
            {
                return exitCode;
            }

            if (!terminal)
            {
                if (args is [])
                {
                    SetupWindow.Run();
                    return 0;
                }

                // From Settings > Apps, which runs it without admin rights: the window confirms and elevates.
                if (args is ["uninstall"] && !Account.IsCurrentProcessElevated)
                {
                    SetupWindow.RunUninstall();
                    return 0;
                }
            }

            var command = CliCommand.Parse(args);
            if (terminal)
            {
                return Commands.Run(command, Console.Out);
            }

            // From a shortcut or script: status and help show their text in a dialog, the rest only errors.
            if (command.Verb is CliVerb.Status or CliVerb.Help)
            {
                using var text = new StringWriter();
                var result = Commands.Run(command, text);
                Dialogs.Information(command.Verb == CliVerb.Status ? "UserHop status" : $"UserHop {AppVersion.Text}", text.ToString());
                return result;
            }

            return Commands.Run(command, TextWriter.Null);
        }
        catch (UserHopException e)
        {
            Report(terminal && !IsInternal(args), ErrorTitle(args), e.Message);
            return 1;
        }
#pragma warning disable CA1031 // Last-resort handler: a message instead of the runtime's crash dump.
        catch (Exception e)
#pragma warning restore CA1031
        {
            var toTerminal = terminal && !IsInternal(args);
            Report(toTerminal, "UserHop failed unexpectedly", toTerminal ? $"UserHop failed unexpectedly. {e.GetType().Name}: {e.Message}" : e.ToString());
            return 1;
        }
    }

    // What UserHop starts itself: its task's worker, the worker's helper, and the elevated steps behind
    // the administrator prompt. They report errors in dialogs, since no terminal shows them.
    private static int? RunInternal(string[] args)
    {
        if (WorkerRequest.TryParse(args, out var request))
        {
            return Worker.Run(request);
        }

        if (args is [WorkerRequest.Verb, ..])
        {
            AuditLog.Warning(AuditEvent.RequestDenied, $"Ignored a worker request with unexpected arguments: {string.Join(' ', args)}");

            // As SYSTEM there's no visible desktop; a dialog would only hang the task.
            if (!Account.IsCurrentProcessSystem)
            {
                Dialogs.Error("UserHop was started with unexpected arguments", "The request was ignored.");
            }

            return 2;
        }

        return args switch
        {
            [SessionHelper.Verb] => SessionHelper.Run(),
            [HopTask.RegisterVerb, var sid, var kind] => TaskRegistration.Run(sid, kind) ? 0 : Elevation.CancelledExitCode,
            [OneTimeHop.Verb, var target] => OneTimeHop.ToExitCode(OneTimeHop.Run(Account.Resolve(target), password: null, new StageTimer())),

            // Hop shortcuts and the jump list.
            ["hop", var target] => RequestHop(Account.Resolve(target)),
            _ => null,
        };
    }

    private static int RequestHop(Account target)
    {
        _ = Launcher.Request(WorkerOperation.Hop, target.Sid);
        return 0;
    }

    private static bool IsInternal(string[] args) =>
        args is [WorkerRequest.Verb or SessionHelper.Verb or HopTask.RegisterVerb or OneTimeHop.Verb or "hop", ..];

    private static void Report(bool toTerminal, string title, string message)
    {
        if (toTerminal)
        {
            Console.Error.WriteLine(message);
        }
        else
        {
            Dialogs.Error(title, message);
        }
    }

    private static string ErrorTitle(string[] args) => args switch
    {
        ["install", ..] => "UserHop couldn't be installed",
        ["uninstall"] => "UserHop couldn't be uninstalled",
        [HopTask.RegisterVerb, ..] => "UserHop couldn't set up your hops",
        ["add" or "password", ..] => "UserHop couldn't save the password",
        ["remove", ..] => "UserHop couldn't delete the saved password",
        ["to" or "hop" or OneTimeHop.Verb, ..] => "UserHop couldn't switch users",
        _ => "UserHop couldn't do that",
    };
}
