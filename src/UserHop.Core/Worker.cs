using System.ComponentModel;
using System.Diagnostics;
using static UserHop.Native.NativeMethods;

namespace UserHop;

// Runs elevated, started by the caller's scheduled task. It acts as the caller, on the caller's own
// stored passwords; the request only names the target.
internal static class Worker
{
    private const int MaxPasswordAttempts = 3;

    private enum PasswordReason
    {
        Missing,
        Rejected,
        SetUp,
    }

    public static void Run(WorkerRequest request)
    {
        var timer = new StageTimer();
        using (var process = Process.GetCurrentProcess())
        {
            timer.Add("worker start", DateTime.Now - process.StartTime);
        }

        if (!Account.IsCurrentProcessElevated)
        {
            throw new UserHopException("This part of UserHop is started by its scheduled task and needs that task's admin rights.");
        }

        _ = HopConfig.LoadInstalled();
        var caller = Account.Current;
        var target = Account.FromSid(request.Target);
        var denial = Authorization.Check(caller.Sid, target.Sid, Sessions.CurrentSessionId, Sessions.ConsoleSessionId);
        if (denial != HopDenial.None)
        {
            var message = Authorization.Describe(denial, target);
            AuditLog.Warning(AuditEvent.RequestDenied, $"Denied a request from {caller.QualifiedName} for {target.QualifiedName}: {message}");
            throw new UserHopException(message);
        }

        timer.Mark("checks");
        switch (request.Operation)
        {
            case WorkerOperation.Hop:
                Hop(caller, target, timer);
                break;

            case WorkerOperation.SetPassword:
                using (var password = PromptAndStore(caller, target, PasswordReason.SetUp))
                {
                    if (password is not null)
                    {
                        Dialogs.Information("Password saved", $"You can now switch to {target} without entering a password.");
                    }
                }

                break;

            case WorkerOperation.Forget:
                if (SecretStore.Delete(caller.Sid, target.Sid))
                {
                    AuditLog.Information(AuditEvent.PasswordDeleted, $"{caller.QualifiedName} deleted the stored password of {target.QualifiedName}.");
                }

                break;
        }
    }

    private static void Hop(Account caller, Account target, StageTimer timer)
    {
        var targetSession = Sessions.FindSessionOf(target);
        timer.Mark("find session");
        if (targetSession is not { } sessionId)
        {
            AuditLog.Information(
                AuditEvent.HoppedToSignInScreen,
                $"{caller.QualifiedName} went to the sign-in screen because {target.QualifiedName} isn't signed in.");
            Sessions.DisconnectCurrent();
            return;
        }

        var password = SecretStore.Read(caller.Sid, target.Sid) ?? PromptAndStore(caller, target, PasswordReason.Missing);
        timer.Mark("password");
        try
        {
            if (password is null)
            {
                return;
            }

            var error = Sessions.ConnectToConsole(sessionId, password);
            if (error == ErrorLogonFailure)
            {
                AuditLog.Warning(AuditEvent.PasswordRejected, $"Windows rejected the stored password of {target.QualifiedName}.");
                password.Dispose();
                password = PromptAndStore(caller, target, PasswordReason.Rejected);
                if (password is null)
                {
                    return;
                }

                error = Sessions.ConnectToConsole(sessionId, password);
            }

            timer.Mark("switch");
            if (error != 0)
            {
                var reason = new Win32Exception(error).Message;
                AuditLog.Error(AuditEvent.HopFailed, $"{caller.QualifiedName} couldn't switch to {target.QualifiedName}: {reason}");
                throw new UserHopException($"Couldn't switch to {target}: {reason}");
            }

            AuditLog.Information(AuditEvent.Hopped, $"{caller.QualifiedName} switched to {target.QualifiedName}. Timings: {timer}.");
        }
        finally
        {
            password?.Dispose();
        }
    }

    // Asks for the target's password until Windows accepts it, then stores it for the caller.
    // Attempts are capped so a stuck prompt can't push the account into lockout.
    private static SecretBuffer? PromptAndStore(Account caller, Account target, PasswordReason reason)
    {
        var message = reason switch
        {
            PasswordReason.Rejected => $"Windows rejected the stored password of {target}; it may have changed. Enter the current password.",
            _ => $"Enter the password of {target}. UserHop stores it encrypted for {caller} and switches without asking next time.",
        };

        var previousError = 0;
        for (var attempt = 0; attempt < MaxPasswordAttempts; attempt++)
        {
            var password = PasswordPrompt.Show(message, target, previousError);
            if (password is null)
            {
                return null;
            }

            previousError = Credentials.Validate(target, password);
            if (previousError == 0)
            {
                SecretStore.Write(caller.Sid, target.Sid, password);
                AuditLog.Information(AuditEvent.PasswordStored, $"{caller.QualifiedName} stored the password of {target.QualifiedName}.");
                return password;
            }

            password.Dispose();
            var rejection = new Win32Exception(previousError).Message;
            AuditLog.Warning(AuditEvent.PasswordRejected, $"A password entered for {target.QualifiedName} was rejected: {rejection}");
            if (previousError != ErrorLogonFailure)
            {
                throw new UserHopException($"Windows didn't accept the password of {target}: {rejection}");
            }
        }

        throw new UserHopException($"The password of {target} was rejected {MaxPasswordAttempts} times. Try again later.");
    }
}
