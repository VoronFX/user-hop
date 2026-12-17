using System.ComponentModel;
using System.Diagnostics;
using static UserHop.Native.NativeMethods;

namespace UserHop;

internal enum OneTimeResult
{
    Switched,
    SignInScreen,
    Cancelled,

    // The elevated run failed and showed why.
    Failed,
}

// Switches once with a password given now, like tscon: no task, nothing saved, so it works whether or
// not UserHop is installed. The Windows call needs admin rights.
internal static class OneTimeHop
{
    public const string Verb = "once";

    private const int MaxPasswordAttempts = 3;
    private const int CancelledExitCode = 3;

    // Without admin rights: UserHop.exe next to this program runs elevated and asks for
    // the password itself, so the password never crosses the elevation boundary.
    public static OneTimeResult RunElevated(Account target)
    {
        // Checked again elevated; here it spares the administrator prompt for a request that would fail.
        var denial = Authorization.Check(Account.Current.Sid, target.Sid, Sessions.IsActive(Sessions.CurrentSessionId));
        if (denial != HopDenial.None)
        {
            throw new UserHopException(Authorization.Describe(denial, target));
        }

        var worker = Path.Combine(AppContext.BaseDirectory, "UserHop.exe");
        if (!File.Exists(worker))
        {
            throw new UserHopException($"UserHop.exe is missing from {AppContext.BaseDirectory}; it does the switch.");
        }

        Process process;
        try
        {
            process = Process.Start(new ProcessStartInfo(worker)
            {
                Arguments = $"{Verb} {target.Sid.Value}",
                UseShellExecute = true,
                Verb = "runas",
            })!;
        }
        catch (Win32Exception e) when (e.NativeErrorCode == ErrorCancelled)
        {
            return OneTimeResult.Cancelled;
        }
        catch (Win32Exception e)
        {
            throw new UserHopException($"Couldn't open the administrator prompt: {e.Message}", e);
        }

        using (process)
        {
            process.WaitForExit();
            return process.ExitCode switch
            {
                0 => OneTimeResult.Switched,
                CancelledExitCode => OneTimeResult.Cancelled,
                _ => OneTimeResult.Failed,
            };
        }
    }

    public static int ToExitCode(OneTimeResult result) => result switch
    {
        OneTimeResult.Cancelled => CancelledExitCode,
        OneTimeResult.Failed => 1,
        _ => 0,
    };

    // With a null password, asks for it in the standard Windows dialog.
    public static OneTimeResult Run(Account target, SecretBuffer? password, StageTimer timer)
    {
        if (!Account.IsCurrentProcessElevated)
        {
            throw new UserHopException("Switching without a saved password needs administrator rights.");
        }

        // By session rather than account: at a standard account's admin prompt, another account approves.
        var currentSession = Sessions.CurrentSessionId;
        if (!Sessions.IsActive(currentSession))
        {
            throw new UserHopException(Authorization.Describe(HopDenial.NotOnADesktop, target));
        }

        var targetSession = Sessions.FindSessionOf(target);
        if (targetSession == currentSession)
        {
            throw new UserHopException(Authorization.Describe(HopDenial.TargetIsCaller, target));
        }

        timer.Mark("checks");
        var approver = Account.Current.QualifiedName;
        if (targetSession is not { } sessionId)
        {
            Sessions.ShowSignInScreen(currentSession, target);
            AuditLog.Information(
                AuditEvent.HoppedToSignInScreen, $"{approver} went to the sign-in screen because {target.QualifiedName} isn't signed in.");
            return OneTimeResult.SignInScreen;
        }

        var error = password is null ? PromptAndSwitch(target, sessionId, currentSession) : Sessions.Connect(sessionId, currentSession, password);
        timer.Mark("switch");
        switch (error)
        {
            case null:
                return OneTimeResult.Cancelled;
            case 0:
                AuditLog.Information(AuditEvent.Hopped, $"{approver} switched to {target.QualifiedName} once, with a password given for it. Timings: {timer}.");
                return OneTimeResult.Switched;
            default:
                var reason = new Win32Exception(error.Value).Message;
                AuditLog.Warning(AuditEvent.HopFailed, $"{approver} couldn't switch to {target.QualifiedName} once: {reason}");
                throw new UserHopException($"Couldn't switch to {target}: {reason}");
        }
    }

    // Returns the last Win32 error, or null if cancelled. Attempts are capped against account lockout.
    private static int? PromptAndSwitch(Account target, int sessionId, uint destinationSessionId)
    {
        var error = 0;
        for (var attempt = 0; attempt < MaxPasswordAttempts; attempt++)
        {
            using var password = PasswordPrompt.Show(
                $"Enter the password of {target}. UserHop switches this once and doesn't save it.", target.QualifiedName, error);
            if (password is null)
            {
                return null;
            }

            // UserHop never switches with an empty password.
            error = password.Length == 0 ? ErrorLogonFailure : Sessions.Connect(sessionId, destinationSessionId, password);
            if (error != ErrorLogonFailure)
            {
                return error;
            }
        }

        return error;
    }
}
