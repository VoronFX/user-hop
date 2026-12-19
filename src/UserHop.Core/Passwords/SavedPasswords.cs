using System.ComponentModel;
using System.Security.Principal;
using static UserHop.Native.NativeMethods;

namespace UserHop;

// Passwords an administrator saves for switching as administrator, with or without UserHop installed.
// They go in the installed hops' store, encrypted for the administrator, so installing later reuses them;
// only the administrator's own elevated programs can read them.
internal static class SavedPasswords
{
    // The elevated account, which must be the one signed in to this session: at a standard account's
    // administrator prompt another account approves, and its passwords aren't this session's to use.
    public static Account RequireOwner()
    {
        if (!Account.IsCurrentProcessElevated)
        {
            throw new UserHopException("Saving a password needs administrator rights.");
        }

        var owner = Account.Current;
        return IsOwner(owner)
            ? owner
            : throw new UserHopException($"{owner} approved the administrator prompt, but isn't signed in here, so UserHop can't save passwords for this account. An administrator can install UserHop to set up its hops.");
    }

    public static bool IsOwner(Account account) => Sessions.IsSignedInTo(Sessions.CurrentSessionId, account);

    // Hops that run as SYSTEM keep their passwords encrypted for SYSTEM; one saved here would replace a
    // password their task can read with one it can't.
    public static bool CanSave(Account owner) => HopConfig.Load() is null || HopTask.GetKind(owner) != TaskKind.System;

    // UserHop never switches with an empty password, so an empty stored value counts as missing.
    public static SecretBuffer? Read(Account owner, Account target)
    {
        var password = SecretStore.Read(owner.Sid, target.Sid);
        if (password is { Length: 0 })
        {
            password.Dispose();
            return null;
        }

        return password;
    }

    public static void Save(Account owner, Account target, SecretBuffer password)
    {
        if (!CanSave(owner))
        {
            throw new UserHopException($"Your hops run as SYSTEM, which keeps its own copy of each password. Use 'userhop password {target.Name}' instead.");
        }

        SecretStore.EnsureCreated();
        SecretStore.Write(owner.Sid, target.Sid, password);
        AuditLog.Information(AuditEvent.PasswordStored, $"{owner.QualifiedName} saved the password of {target.QualifiedName}.");
    }

    // Returns true if a password was saved. Without an installation, deleting the last one leaves nothing
    // of UserHop in the registry.
    public static bool Forget(Account owner, SecurityIdentifier target, string targetName)
    {
        if (!SecretStore.Delete(owner.Sid, target))
        {
            return false;
        }

        AuditLog.Information(AuditEvent.PasswordDeleted, $"{owner.QualifiedName} deleted the saved password of {targetName}.");
        if (HopConfig.Load() is null && SecretStore.IsEmpty())
        {
            HopConfig.Delete();
        }

        return true;
    }

    // Asks until Windows accepts the password, then saves it. Returns false if cancelled.
    public static bool PromptAndSave(Account owner, Account target)
    {
        if (!CanSave(owner))
        {
            throw new UserHopException($"Your hops run as SYSTEM, which keeps its own copy of each password. Use 'userhop password {target.Name}' instead.");
        }

        using var password = PromptAccepted(
            target, $"Enter the password of {target}. UserHop saves it encrypted for {owner}, so switching as administrator won't ask for it.", owner);
        return password is not null;
    }

    // Asks until Windows accepts the password, which is saved for saveFor; null if cancelled. Attempts are capped
    // so a stuck prompt can't push the account into lockout.
    public static SecretBuffer? PromptAccepted(Account target, string message, Account? saveFor)
    {
        var previousError = 0;
        for (var attempt = 0; attempt < Credentials.MaxAttempts; attempt++)
        {
            var password = PasswordPrompt.Show(message, target.QualifiedName, previousError);
            if (password is null)
            {
                return null;
            }

            previousError = password.Length == 0 ? ErrorLogonFailure : Credentials.Validate(target, password);
            if (previousError == 0)
            {
                if (saveFor is not null)
                {
                    Save(saveFor, target, password);
                }

                return password;
            }

            password.Dispose();
            AuditLog.Warning(AuditEvent.PasswordRejected, $"A password entered for {target.QualifiedName} was rejected: {new Win32Exception(previousError).Message}");
            if (previousError != ErrorLogonFailure)
            {
                throw NotAccepted(target, previousError);
            }
        }

        throw new UserHopException($"The password of {target} was rejected {Credentials.MaxAttempts} times. Try again later.");
    }

    public static UserHopException NotAccepted(Account target, int error) =>
        new($"Windows didn't accept the password of {target}: {new Win32Exception(error).Message}");
}
