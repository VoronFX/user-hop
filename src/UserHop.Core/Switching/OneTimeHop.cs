using System.ComponentModel;
using static UserHop.Native.NativeMethods;

namespace UserHop;

internal enum OneTimeResult
{
    Switched,
    SignInScreen,
    SignedIn,
    Cancelled,

    // The elevated run failed and showed why.
    Failed,
}

// Switches without the caller's task, like tscon, whether or not UserHop is installed: with a password
// given now, or one the administrator saved. The Windows call needs admin rights.
internal static class OneTimeHop
{
    public const string Verb = "once";
    public const string SaveOption = "save";

    // Without admin rights: the program runs again elevated and asks for the password itself, so the
    // password never crosses the elevation boundary.
    public static OneTimeResult RunElevated(Account target, bool save, string programPath)
    {
        // Checked again elevated; here it spares the administrator prompt for a request that would fail.
        var caller = Account.Current;
        var denial = Authorization.Check(caller.Sid, target.Sid, Sessions.IsActive(Sessions.CurrentSessionId));
        if (denial != HopDenial.None)
        {
            throw new UserHopException(Authorization.Describe(denial, caller));
        }

        return Elevation.Run(programPath, $"{Verb} {target.Sid.Value}{(save ? $" {SaveOption}" : "")}") switch
        {
            null => OneTimeResult.Cancelled,
            0 => OneTimeResult.Switched,
            _ => OneTimeResult.Failed,
        };
    }

    public static int ToExitCode(OneTimeResult result) => result switch
    {
        OneTimeResult.Cancelled => Elevation.CancelledExitCode,
        OneTimeResult.Failed => 1,
        _ => 0,
    };

    // With a null password, uses the saved one, or asks in the standard Windows dialog. With save, a
    // password that switched is saved; a saved one Windows rejects is replaced by the one asked for.
    public static OneTimeResult Run(Account target, SecretBuffer? password, bool save, StageTimer timer)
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

        var approver = Account.Current;
        var owner = SavedPasswords.IsOwner(approver) ? approver : null;
        if (save && owner is null)
        {
            _ = SavedPasswords.RequireOwner();
        }

        if (save && !SavedPasswords.CanSave(approver))
        {
            throw new UserHopException($"Your hops run as SYSTEM, which keeps its own copy of each password. Use 'userhop password {target.Name}' instead.");
        }

        timer.Mark("checks");
        if (Sessions.SignInScreenReason(targetSession, target, checksPassword: true) is { } notReachable)
        {
            if (targetSession is null && currentSession == Sessions.ConsoleSessionId && AutoSignIn.IsOnForThisProgram)
            {
                return SignIn(approver, target, notReachable, password, owner, save, timer);
            }

            Sessions.ShowSignInScreen(currentSession, target, notReachable);
            AuditLog.Information(
                AuditEvent.HoppedToSignInScreen, $"{approver.QualifiedName} went to the sign-in screen because {target.QualifiedName} {notReachable}.");
            return OneTimeResult.SignInScreen;
        }

        var sessionId = targetSession!.Value;

        int? error;
        var how = "with a password given for it";
        using (var saved = password is null && owner is not null ? SavedPasswords.Read(owner, target) : null)
        {
            if (saved is not null)
            {
                how = "with their saved password";
                error = Sessions.Connect(sessionId, currentSession, saved);
                if (error == ErrorLogonFailure)
                {
                    AuditLog.Warning(AuditEvent.PasswordRejected, $"Windows rejected the saved password of {target.QualifiedName}.");
                    error = PromptAndSwitch(target, sessionId, currentSession, SavedPasswords.CanSave(owner!) ? owner : null, rejected: true);
                }
            }
            else if (password is null)
            {
                error = PromptAndSwitch(target, sessionId, currentSession, save ? owner : null, rejected: false);
            }
            else
            {
                error = Sessions.Connect(sessionId, currentSession, password);
                if (error == 0 && save)
                {
                    SavedPasswords.Save(owner!, target, password);
                }
            }
        }

        timer.Mark("switch");
        switch (error)
        {
            case null:
                return OneTimeResult.Cancelled;
            case 0:
                AuditLog.Information(AuditEvent.Hopped, $"{approver.QualifiedName} switched to {target.QualifiedName} as administrator, {how}. Timings: {timer}.");
                return OneTimeResult.Switched;
            default:
                var reason = new Win32Exception(error.Value).Message;
                AuditLog.Warning(AuditEvent.HopFailed, $"{approver.QualifiedName} couldn't switch to {target.QualifiedName}: {reason}");
                throw new UserHopException($"Couldn't switch to {target}: {reason}");
        }
    }

    // With a password Windows accepts: the one given, the saved one, or one asked for, saved by the same rules
    // as switching.
    private static OneTimeResult SignIn(Account approver, Account target, string reason, SecretBuffer? given, Account? owner, bool save, StageTimer timer)
    {
        if (given is not null)
        {
            ThrowIfRejected(target, Credentials.Validate(target, given));
            if (save)
            {
                SavedPasswords.Save(owner!, target, given);
            }

            return SignInWith(given);
        }

        var rejected = false;
        using (var saved = owner is not null ? SavedPasswords.Read(owner, target) : null)
        {
            if (saved is not null)
            {
                var error = Credentials.Validate(target, saved);
                if (error == 0)
                {
                    return SignInWith(saved);
                }

                if (error != ErrorLogonFailure)
                {
                    ThrowIfRejected(target, error);
                }

                AuditLog.Warning(AuditEvent.PasswordRejected, $"Windows rejected the saved password of {target.QualifiedName}.");
                rejected = true;
            }
        }

        using var asked = PromptAccepted(target, rejected, saveFor: (rejected && SavedPasswords.CanSave(owner!)) || save ? owner : null);
        return asked is null ? OneTimeResult.Cancelled : SignInWith(asked);

        OneTimeResult SignInWith(SecretBuffer password)
        {
            timer.Mark("password");
            return AutoSignIn.SignIn(approver, target, Sessions.CurrentSessionId, reason, password, timer) ? OneTimeResult.SignedIn : OneTimeResult.SignInScreen;
        }
    }

    private static void ThrowIfRejected(Account target, int error)
    {
        if (error != 0)
        {
            throw new UserHopException($"Windows didn't accept the password of {target}: {new Win32Exception(error).Message}");
        }
    }

    // A password Windows accepts, saved for saveFor; null if cancelled. Attempts are capped against lockout.
    private static SecretBuffer? PromptAccepted(Account target, bool rejected, Account? saveFor)
    {
        var message = rejected ? $"Windows rejected the saved password of {target}; it may have changed. Enter the current password to sign them in."
            : $"Enter the password of {target} to sign them in.";
        var error = 0;
        for (var attempt = 0; attempt < Credentials.MaxAttempts; attempt++)
        {
            var password = PasswordPrompt.Show(message, target.QualifiedName, error);
            if (password is null)
            {
                return null;
            }

            error = password.Length == 0 ? ErrorLogonFailure : Credentials.Validate(target, password);
            if (error == 0)
            {
                if (saveFor is not null)
                {
                    SavedPasswords.Save(saveFor, target, password);
                }

                return password;
            }

            password.Dispose();
            if (error != ErrorLogonFailure)
            {
                ThrowIfRejected(target, error);
            }
        }

        throw new UserHopException($"The password of {target} was rejected {Credentials.MaxAttempts} times. Try again later.");
    }

    // Returns the last Win32 error, or null if cancelled. Saves the password that switched for saveFor.
    // Attempts are capped against account lockout.
    private static int? PromptAndSwitch(Account target, uint sessionId, uint destinationSessionId, Account? saveFor, bool rejected)
    {
        var message = rejected ? $"Windows rejected the saved password of {target}; it may have changed. Enter the current password."
            : saveFor is not null ? $"Enter the password of {target}. UserHop switches and saves it encrypted for {saveFor}, so switching as administrator won't ask for it."
            : $"Enter the password of {target}. UserHop switches this once and doesn't save it.";
        var error = 0;
        for (var attempt = 0; attempt < Credentials.MaxAttempts; attempt++)
        {
            using var password = PasswordPrompt.Show(message, target.QualifiedName, error);
            if (password is null)
            {
                return null;
            }

            // UserHop never switches with an empty password.
            error = password.Length == 0 ? ErrorLogonFailure : Sessions.Connect(sessionId, destinationSessionId, password);
            if (error == 0 && saveFor is not null)
            {
                SavedPasswords.Save(saveFor, target, password);
            }

            if (error != ErrorLogonFailure)
            {
                return error;
            }
        }

        return error;
    }
}
