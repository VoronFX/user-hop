using System.Security.Principal;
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
                return Worker.Run(request);
            }

            if (args is [WorkerRequest.Verb, ..])
            {
                AuditLog.Warning(AuditEvent.RequestDenied, $"Ignored a worker request with unexpected arguments: {string.Join(' ', args)}");

                // As SYSTEM there's no visible desktop; a dialog would only hang the task.
                if (!IsSystem())
                {
                    Dialogs.Error("UserHop was started with unexpected arguments", "The request was ignored.");
                }

                return 2;
            }

            if (args is [])
            {
                SetupWindow.Run();
                return 0;
            }

            // The setup window runs these elevated; Settings > Apps runs uninstall without admin rights.
            if (args is ["install", .. var installOptions] && installOptions is [] or ["--add-to-path"])
            {
                Installer.Install(addToPath: installOptions is [_], TextWriter.Null);
                return 0;
            }

            if (args is ["uninstall"])
            {
                if (Account.IsCurrentProcessElevated)
                {
                    Installer.Uninstall(TextWriter.Null);
                }
                else
                {
                    SetupWindow.RunUninstall();
                }

                return 0;
            }

            if (args is [SessionHelper.Verb])
            {
                return SessionHelper.Run();
            }

            if (args is [HopTask.RegisterVerb, var sid, var kind])
            {
                return HopTask.RegisterFromPrompt(sid, kind) ? 0 : Elevation.CancelledExitCode;
            }

            if (args is [OneTimeHop.Verb, var onceTarget])
            {
                return OneTimeHop.ToExitCode(OneTimeHop.Run(Account.Resolve(onceTarget), password: null, new StageTimer()));
            }

            // For your own shortcuts and scripts: like 'userhop to', without a console window.
            if (args is ["to", var toTarget])
            {
                var target = Account.Resolve(toTarget);
                if (Hops.IsSetUp(target))
                {
                    _ = Launcher.Request(WorkerOperation.Hop, target.Sid);
                    return 0;
                }

                return OneTimeHop.ToExitCode(Account.IsCurrentProcessElevated
                    ? OneTimeHop.Run(target, password: null, new StageTimer())
                    : OneTimeHop.RunElevated(target));
            }

            if (args is ["hop", var hopTarget])
            {
                _ = Launcher.Request(WorkerOperation.Hop, Account.Resolve(hopTarget).Sid);
                return 0;
            }

            Dialogs.Error(
                "UserHop was started with unexpected arguments",
                "Run UserHop.exe without arguments to open it, or with 'to <user>' to switch. For other commands, run 'userhop help' in a terminal.");
            return 2;
        }
        catch (UserHopException e)
        {
            Dialogs.Error(ErrorTitle(args), e.Message);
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

    private static string ErrorTitle(string[] args) => args switch
    {
        ["install", ..] => "UserHop couldn't be installed",
        ["uninstall"] => "UserHop couldn't be uninstalled",
        [HopTask.RegisterVerb, ..] => "UserHop couldn't set up your hops",
        _ => "UserHop couldn't switch users",
    };

    private static bool IsSystem()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return identity.User == WellKnownSids.LocalSystem;
    }
}
