using System.ComponentModel;
using System.Diagnostics;
using System.Security.Principal;
using static UserHop.Native.NativeMethods;

namespace UserHop;

// Runs elevated, started by the caller's scheduled task: as the caller (the default for admins) or as
// SYSTEM (standard accounts, or admins who chose it). It acts on the caller's own stored passwords;
// the request only names the target.
internal static class Worker
{
    private const int MaxPasswordAttempts = 3;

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

        bool runningAsSystem;
        using (var identity = WindowsIdentity.GetCurrent())
        {
            runningAsSystem = identity.User == WellKnownSids.LocalSystem;
        }

        var config = HopConfig.Load();
        IWorkerUi ui = runningAsSystem && config is not null ? new SessionHelperUi(config.WorkerPath) : InSessionUi.Instance;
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
            var target = Account.FromSid(request.Target);
            var callerSession = runningAsSystem
                ? Sessions.FindSessionOf(caller) is { } session ? (uint)session : uint.MaxValue
                : Sessions.CurrentSessionId;
            var callerSessionIsActive = Sessions.IsActive(callerSession);
            if (callerSessionIsActive && ui is SessionHelperUi helperUi)
            {
                helperUi.SessionId = callerSession;
            }

            var denial = Authorization.Check(caller.Sid, target.Sid, callerSessionIsActive);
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
                    Hop(ui, caller, target, callerSession, timer);
                    break;

                case WorkerOperation.SetPassword:
                    using (var password = PromptAndStore(ui, caller, target, PasswordReason.SetUp))
                    {
                        if (password is not null)
                        {
                            ui.Information("Password saved", $"You can now switch to {target} without entering a password.");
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

            return 0;
        }
        catch (UserHopException e)
        {
            ShowError(ui, e.Message);
            return 1;
        }
#pragma warning disable CA1031 // Last-resort handler: the worker has no console, and as SYSTEM no visible desktop.
        catch (Exception e)
#pragma warning restore CA1031
        {
            AuditLog.Error(AuditEvent.HopFailed, $"UserHop failed unexpectedly: {e}");
            ShowError(ui, e.ToString());
            return 1;
        }
    }

    // Into the caller's session: onto the screen, or into their Remote Desktop connection.
    private static void Hop(IWorkerUi ui, Account caller, Account target, uint callerSession, StageTimer timer)
    {
        var targetSession = Sessions.FindSessionOf(target);
        timer.Mark("find session");
        if (targetSession is not { } sessionId)
        {
            Sessions.ShowSignInScreen(callerSession, target);
            AuditLog.Information(
                AuditEvent.HoppedToSignInScreen,
                $"{caller.QualifiedName} went to the sign-in screen because {target.QualifiedName} isn't signed in.");
            return;
        }

        var password = ReadStored(caller, target) ?? PromptAndStore(ui, caller, target, PasswordReason.Missing);
        timer.Mark("password");
        try
        {
            if (password is null)
            {
                return;
            }

            var error = Sessions.Connect(sessionId, callerSession, password);
            if (error == ErrorLogonFailure)
            {
                AuditLog.Warning(AuditEvent.PasswordRejected, $"Windows rejected the stored password of {target.QualifiedName}.");
                password.Dispose();
                password = PromptAndStore(ui, caller, target, PasswordReason.Rejected);
                if (password is null)
                {
                    return;
                }

                error = Sessions.Connect(sessionId, callerSession, password);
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
            PasswordReason.Rejected => $"Windows rejected the stored password of {target}; it may have changed. Enter the current password.",
            _ => $"Enter the password of {target}. UserHop stores it encrypted for {caller} and switches without asking next time.",
        };

        var previousError = 0;
        for (var attempt = 0; attempt < MaxPasswordAttempts; attempt++)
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

    private static void ShowError(IWorkerUi ui, string message)
    {
        try
        {
            ui.Error("UserHop couldn't switch users", message);
        }
#pragma warning disable CA1031 // Nobody is signed in on screen to show the error to; the event log has it.
        catch (Exception)
#pragma warning restore CA1031
        {
        }
    }
}
