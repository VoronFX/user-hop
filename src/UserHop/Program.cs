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

            // From a shortcut or script: status, update and help show their text in a dialog, the rest only errors.
            if (command.Verb is CliVerb.Status or CliVerb.Update or CliVerb.Help)
            {
                using var text = new StringWriter();
                var result = Commands.Run(command, text);
                Dialogs.Information(command.Verb switch { CliVerb.Status => "UserHop status", CliVerb.Update => "UserHop update", _ => $"UserHop {AppVersion.Text}" }, text.ToString());
                return result;
            }

            return Commands.Run(command, TextWriter.Null);
        }
        catch (UserHopException e)
        {
            Report(args, terminal, ErrorTitle(args), e.Message);
            return 1;
        }
#pragma warning disable CA1031 // Last-resort handler: a message instead of the runtime's crash dump.
        catch (Exception e)
#pragma warning restore CA1031
        {
            Report(args, terminal, "UserHop failed unexpectedly", terminal && !IsInternal(args) ? $"UserHop failed unexpectedly. {e.GetType().Name}: {e.Message}" : e.ToString());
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
            [OneTimeHop.Verb, var target] => OneTimeHop.ToExitCode(OneTimeHop.Run(Account.Resolve(target), password: null, save: false, new StageTimer())),
            [OneTimeHop.Verb, var target, OneTimeHop.SaveOption] => OneTimeHop.ToExitCode(OneTimeHop.Run(Account.Resolve(target), password: null, save: true, new StageTimer())),
            [SetupWindow.UninstallVerb] => SetupWindow.UninstallElevated(),
            [Commands.UninstallQuietlyVerb] => Commands.UninstallQuietly(wait: true),
            [Commands.UninstallQuietlyVerb, AccountCleanup.AllowLeftoversOption] => Commands.UninstallQuietly(wait: false),
            [AccountCleanup.SystemVerb] => AccountCleaner.CleanAccounts(wait: true),
            [AccountCleanup.SystemVerb, AccountCleanup.AllowLeftoversOption] => AccountCleaner.CleanAccounts(wait: false),
            [AccountCleanup.FinishVerb, var date] when AccountCleanup.TryParseDate(date, out var lastDay) => AccountCleaner.FinishUninstall(lastDay),
            [AccountCleanup.AccountVerb] => AccountCleaner.RemoveOwnHops(),
            [Commands.SavePasswordVerb, var target] => Commands.SavePasswordElevated(Account.Resolve(target)),
            [Commands.ForgetPasswordVerb, var target] when SidText.TryParse(target, out var sid) => Commands.ForgetPasswordElevated(sid),
            _ => null,
        };
    }

    private static bool IsInternal(string[] args) =>
        args is [WorkerRequest.Verb or SessionHelper.Verb or HopTask.RegisterVerb or OneTimeHop.Verb or Commands.SavePasswordVerb or Commands.ForgetPasswordVerb
            or SetupWindow.UninstallVerb or Commands.UninstallQuietlyVerb or AccountCleanup.SystemVerb or AccountCleanup.FinishVerb or AccountCleanup.AccountVerb, ..];

    private static void Report(string[] args, bool terminal, string title, string message)
    {
        if (terminal && !IsInternal(args))
        {
            Console.Error.WriteLine(message);
        }
        else if ((args is ["uninstall", ..] && args.Contains("--quiet")) || args is [Commands.UninstallQuietlyVerb, ..] || Account.IsCurrentProcessSystem)
        {
            // A dialog would hang the script or task that waits for this, as maybe nobody sees it to close it.
            AuditLog.Error(AuditEvent.UninstallFailed, $"{title}: {message}");
        }
        else
        {
            Dialogs.Error(title, message);
        }
    }

    private static string ErrorTitle(string[] args) => args switch
    {
        ["install", ..] => "UserHop couldn't be installed",
        ["sign-in", ..] => "UserHop couldn't change automatic sign-in",
        ["uninstall" or SetupWindow.UninstallVerb or Commands.UninstallQuietlyVerb or AccountCleanup.FinishVerb, ..] => "UserHop couldn't be uninstalled",
        [AccountCleanup.SystemVerb, ..] => "UserHop couldn't remove every account's hops",
        [HopTask.RegisterVerb, ..] => "UserHop couldn't set up your hops",
        ["add" or "password" or Commands.SavePasswordVerb, ..] => "UserHop couldn't save the password",
        ["remove" or "forget" or Commands.ForgetPasswordVerb, ..] => "UserHop couldn't delete the saved password",
        ["to" or "hop" or OneTimeHop.Verb, ..] => "UserHop couldn't switch users",
        _ => "UserHop couldn't do that",
    };
}
