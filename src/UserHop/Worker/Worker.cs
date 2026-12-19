using System.ComponentModel;
using System.Diagnostics;
using static UserHop.Native.NativeMethods;

namespace UserHop;

// Runs elevated, started by the caller's scheduled task: as the caller (the default for admins) or as
// SYSTEM (standard accounts, or admins who chose it). It acts on the caller's own saved passwords;
// the request only names the target.
internal static class Worker
{
    private enum PasswordReason
    {
        Missing,
        Rejected,
        SetUp,
    }

    public static int Run(WorkerRequest request)
    {
        var timer = new StageTimer();
        using (var process = Process.GetCurrentProcess())
        {
            timer.Add("worker start", DateTime.Now - process.StartTime);
        }

        var runningAsSystem = Account.IsCurrentProcessSystem;

        var config = HopConfig.Load();

        // As SYSTEM, messages may only go to the caller's own session once it's known to be on a
        // screen; any other session belongs to someone else.
        IWorkerUi ui = runningAsSystem ? LogOnlyUi.Instance : InSessionUi.Instance;
        try
        {
            if (config is null)
            {
                throw new UserHopException("UserHop isn't installed on this computer.");
            }

            if (!Account.IsCurrentProcessElevated)
            {
                throw new UserHopException("This part of UserHop is started by its scheduled task and needs that task's admin rights.");
            }

            // A SYSTEM task names its caller; a task running as the caller must not.
            if (runningAsSystem != request.Caller is not null)
            {
                throw new UserHopException("This request doesn't match how the UserHop task runs.");
            }

            var caller = runningAsSystem ? Account.FromSid(request.Caller!) : Account.Current;

            // Forgetting works for a deleted account too, so its hop can be removed.
            var target = Account.TryFromSid(request.Target);
            if (target is null && request.Operation != WorkerOperation.Forget)
            {
                throw new UserHopException($"No account has the SID {request.Target}.");
            }

            var targetName = target?.QualifiedName ?? request.Target.Value;
            var callerSession = runningAsSystem
                ? Sessions.FindSessionOf(caller) ?? uint.MaxValue
                : Sessions.CurrentSessionId;
            var callerSessionIsActive = Sessions.IsActive(callerSession);
            if (callerSessionIsActive && runningAsSystem)
            {
                ui = new SessionHelperUi(config.WorkerPath, callerSession);
            }

            var denial = Authorization.Check(caller.Sid, request.Target, callerSessionIsActive);
            if (denial != HopDenial.None)
            {
                var message = Authorization.Describe(denial, caller);
                AuditLog.Warning(AuditEvent.RequestDenied, $"Denied a request from {caller.QualifiedName} for {targetName}: {message}");
                throw new UserHopException(message);
            }

            timer.Mark("checks");
            switch (request.Operation)
            {
                case WorkerOperation.Hop:
                    Hop(ui, caller, target!, callerSession, runningAsSystem, timer);
                    break;

                case WorkerOperation.SetPassword:
                    using (var password = PromptAndStore(ui, caller, target!, PasswordReason.SetUp))
                    {
                        if (password is not null)
                        {
                            ui.Information("Password saved", $"You can now switch to {target} without entering a password.");
                        }
                    }

                    break;

                case WorkerOperation.Forget:
                    if (SecretStore.Delete(caller.Sid, request.Target))
                    {
                        AuditLog.Information(AuditEvent.PasswordDeleted, $"{caller.QualifiedName} deleted the saved password of {targetName}.");
                    }

                    break;
            }

            return 0;
        }
        catch (UserHopException e)
        {
            ShowError(ui, request.Operation, e.Message);
            return 1;
        }
#pragma warning disable CA1031 // Last-resort handler: the worker has no console, and as SYSTEM no visible desktop.
        catch (Exception e)
#pragma warning restore CA1031
        {
            AuditLog.Error(AuditEvent.HopFailed, $"UserHop failed unexpectedly: {e}");
            ShowError(ui, request.Operation, e.ToString());
            return 1;
        }
    }

    // Into the caller's session: onto the screen, or into their Remote Desktop connection.
    private static void Hop(IWorkerUi ui, Account caller, Account target, uint callerSession, bool runningAsSystem, StageTimer timer)
    {
        var targetSession = Sessions.FindSessionOf(target);
        timer.Mark("find session");
        var checksPassword = !runningAsSystem || callerSession != Sessions.ConsoleSessionId;
        if (Sessions.SignInScreenReason(targetSession, target, checksPassword) is { } reason)
        {
            if (targetSession is null && callerSession == Sessions.ConsoleSessionId && AutoSignIn.IsOnForThisProgram)
            {
                if (AutoSignIn.PolicyBlocking(target) is not { } policy)
                {
                    SignIn(ui, caller, target, callerSession, reason, timer);
                    return;
                }

                reason += $", and {policy}";
            }

            Sessions.ShowSignInScreen(callerSession, target, reason);
            AuditLog.Information(
                AuditEvent.HoppedToSignInScreen, $"{caller.QualifiedName} went to the sign-in screen because {target.QualifiedName} {reason}.");
            return;
        }

        var sessionId = targetSession!.Value;

        // As SYSTEM, WTSConnectSession doesn't check the password at all, so a saved password that has since
        // changed must be caught here, or changing it wouldn't stop the hop.
        var password = runningAsSystem
            ? AcceptedPassword(ui, caller, target)
            : ReadStored(caller, target) ?? PromptAndStore(ui, caller, target, PasswordReason.Missing);
        try
        {
            timer.Mark("password");
            if (password is null)
            {
                return;
            }

            var result = Connect(caller, target, sessionId, callerSession, password, runningAsSystem);
            if (result == ErrorLogonFailure)
            {
                password.Dispose();
                password = RetryRejected(ui, caller, target);
                if (password is null)
                {
                    return;
                }

                result = Connect(caller, target, sessionId, callerSession, password, runningAsSystem);
            }

            timer.Mark("switch");
            if (result != 0)
            {
                throw Failure(caller, target, result);
            }

            AuditLog.Information(AuditEvent.Hopped, $"{caller.QualifiedName} switched to {target.QualifiedName}. Timings: {timer}.");
        }
        finally
        {
            password?.Dispose();
        }
    }

    private static void SignIn(IWorkerUi ui, Account caller, Account target, uint callerSession, string reason, StageTimer timer)
    {
        using var password = AcceptedPassword(ui, caller, target);
        timer.Mark("password");
        if (password is null)
        {
            return;
        }

        _ = AutoSignIn.SignIn(caller, target, callerSession, reason, password, timer);
    }

    // WTSConnectSession called as SYSTEM skips the password, which leaves a session moved into a Remote
    // Desktop connection on its lock screen; called as the caller, with the password, it shows the
    // desktop. If Windows doesn't let the caller make the call, the lock screen still beats no switch.
    private static int Connect(Account caller, Account target, uint sessionId, uint callerSession, SecretBuffer password, bool runningAsSystem)
    {
        if (!runningAsSystem || callerSession == Sessions.ConsoleSessionId)
        {
            return Sessions.Connect(sessionId, callerSession, password);
        }

        var result = CallerImpersonation.Run(callerSession, caller.Sid, () => Sessions.Connect(sessionId, callerSession, password));
        if (result is { } done && done != ErrorAccessDenied)
        {
            return done;
        }

        var asSystem = Sessions.Connect(sessionId, callerSession, password);
        if (asSystem == 0)
        {
            AuditLog.Warning(
                AuditEvent.SwitchedAsSystem,
                $"{caller.QualifiedName} couldn't switch to {target.QualifiedName} over Remote Desktop with their own rights, so SYSTEM switched, and {target.QualifiedName}'s session shows its lock screen.");
        }

        return asSystem;
    }

    // The saved password, checked with Windows, or one asked for; null if cancelled.
    private static SecretBuffer? AcceptedPassword(IWorkerUi ui, Account caller, Account target)
    {
        var password = ReadStored(caller, target);
        if (password is null)
        {
            return PromptAndStore(ui, caller, target, PasswordReason.Missing);
        }

        var error = Credentials.Validate(target, password);
        if (error == 0)
        {
            return password;
        }

        password.Dispose();
        return error == ErrorLogonFailure ? RetryRejected(ui, caller, target) : throw Failure(caller, target, error);
    }

    private static SecretBuffer? RetryRejected(IWorkerUi ui, Account caller, Account target)
    {
        AuditLog.Warning(AuditEvent.PasswordRejected, $"Windows rejected the saved password of {target.QualifiedName}.");
        return PromptAndStore(ui, caller, target, PasswordReason.Rejected);
    }

    private static UserHopException Failure(Account caller, Account target, int error)
    {
        var reason = new Win32Exception(error).Message;
        AuditLog.Error(AuditEvent.HopFailed, $"{caller.QualifiedName} couldn't switch to {target.QualifiedName}: {reason}");
        return new UserHopException($"Couldn't switch to {target}: {reason}");
    }

    // UserHop never switches with an empty password, so an empty stored value counts as missing.
    private static SecretBuffer? ReadStored(Account caller, Account target)
    {
        var password = SecretStore.Read(caller.Sid, target.Sid);
        if (password is { Length: 0 })
        {
            password.Dispose();
            return null;
        }

        return password;
    }

    // Asks for the target's password until Windows accepts it, then stores it for the caller.
    // Attempts are capped so a stuck prompt can't push the account into lockout.
    private static SecretBuffer? PromptAndStore(IWorkerUi ui, Account caller, Account target, PasswordReason reason)
    {
        var message = reason switch
        {
            PasswordReason.Rejected => $"Windows rejected the saved password of {target}; it may have changed. Enter the current password.",
            _ => $"Enter the password of {target}. UserHop saves it encrypted for {caller} and switches without asking next time.",
        };

        var previousError = 0;
        for (var attempt = 0; attempt < Credentials.MaxAttempts; attempt++)
        {
            var password = ui.PromptPassword(message, target, previousError);
            if (password is null)
            {
                return null;
            }

            previousError = password.Length == 0 ? ErrorLogonFailure : Credentials.Validate(target, password);
            if (previousError == 0)
            {
                SecretStore.Write(caller.Sid, target.Sid, password);
                AuditLog.Information(AuditEvent.PasswordStored, $"{caller.QualifiedName} saved the password of {target.QualifiedName}.");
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

        throw new UserHopException($"The password of {target} was rejected {Credentials.MaxAttempts} times. Try again later.");
    }

    private static void ShowError(IWorkerUi ui, WorkerOperation operation, string message)
    {
        var title = operation switch
        {
            WorkerOperation.Hop => "UserHop couldn't switch users",
            WorkerOperation.SetPassword => "UserHop couldn't save the password",
            _ => "UserHop couldn't delete the saved password",
        };
        try
        {
            ui.Error(title, message);
        }
#pragma warning disable CA1031 // Nobody is signed in on screen to show the error to; the event log has it.
        catch (Exception)
#pragma warning restore CA1031
        {
        }
    }
}
