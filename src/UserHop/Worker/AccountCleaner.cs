using System.ComponentModel;
using System.Security.Principal;

namespace UserHop;

// The SYSTEM side of AccountCleanup, and what it runs as each account. Neither shows errors: SYSTEM has no desktop,
// and the accounts didn't ask for anything.
internal static class AccountCleaner
{
    private const int PinsLeftExitCode = 4;
    private const int ErrorUserProfileLoad = 500;

    public static int CleanAccounts(bool wait)
    {
        RequireSystem();

        // Also accounts without a hop task: they pinned the "UserHop" shortcut, or have hops from before an earlier
        // uninstall, which UserHop 0.2 left in other accounts.
        var profiles = Profiles.List();
        foreach (var sid in AccountCleanup.ListPending().Union(ListWithLeftovers(profiles)).ToList())
        {
            AccountCleanup.Report(sid, Clean(sid, profiles, wait));
        }

        AccountCleanup.ReportEnd();
        return 0;
    }

    // While uninstall waits for accounts, at every sign-in. What's left to do is read from the profiles each time.
    public static int FinishUninstall(DateOnly lastDay)
    {
        RequireSystem();

        // Installed again: the accounts' hops belong to that installation now.
        if (HopConfig.Load() is not null)
        {
            return 0;
        }

        var profiles = Profiles.List();
        var waiting = ListWithLeftovers(profiles).Where(sid => Clean(sid, profiles, wait: true) == CleanupResult.Waiting).ToList();
        if (waiting.Count == 0 || DateOnly.FromDateTime(DateTime.Today) >= lastDay)
        {
            Installer.FinishUninstall();
        }

        return 0;
    }

    // Returns 0, PinsLeftExitCode, or the error for CleanAccounts to log: as an account that isn't signed in, this
    // may not write to the event log.
    public static int RemoveOwnHops()
    {
        // Nothing would be found in a temporary one.
        if (!Profiles.IsOwnLoaded)
        {
            return ErrorUserProfileLoad;
        }

        try
        {
            Hops.RemoveAll();
            return TaskbarPins.Any() ? PinsLeftExitCode : 0;
        }
#pragma warning disable CA1031 // Uninstall goes on, and names this account as not cleaned.
        catch (Exception e)
#pragma warning restore CA1031
        {
            return e.HResult;
        }
    }

    private static void RequireSystem()
    {
        if (!Account.IsCurrentProcessSystem)
        {
            throw new UserHopException("This part of UserHop is started by its uninstall task.");
        }
    }

    private static IEnumerable<SecurityIdentifier> ListWithLeftovers(IReadOnlyList<Profile> profiles) =>
        profiles.Where(profile => Shortcuts.AnyIn(profile.Folder)).Select(profile => profile.Owner);

    private static CleanupResult Clean(SecurityIdentifier sid, IReadOnlyList<Profile> profiles, bool wait)
    {
        // Nobody sees a deleted account's shortcuts, and for an account without a profile Windows would create one.
        if (Account.TryFromSid(sid) is not { } account || profiles.FirstOrDefault(profile => profile.Owner == sid) is not { } profile)
        {
            return CleanupResult.Clean;
        }

        try
        {
            var session = Sessions.FindSessionOf(account);
            var disabled = session is null && !Account.MayBeEnabled(account);
            if (disabled || (session is null && wait))
            {
                return !Shortcuts.AnyIn(profile.Folder) ? CleanupResult.Clean : disabled ? CleanupResult.Disabled : CleanupResult.Waiting;
            }

            var exitCode = session is { } sessionId
                ? AccountProcess.RunInSession(account, sessionId, Environment.ProcessPath!, AccountCleanup.AccountVerb, AccountCleanup.AccountTimeout)
                : AccountProcess.RunSignedOut(account, profile.Folder, Environment.ProcessPath!, AccountCleanup.AccountVerb, AccountCleanup.AccountTimeout);
            switch (exitCode)
            {
                case 0:
                    return CleanupResult.Clean;
                case PinsLeftExitCode:
                    AuditLog.Warning(AuditEvent.CleanupIncomplete, $"Uninstall couldn't unpin UserHop from the taskbar of {account.QualifiedName}.");
                    return wait ? CleanupResult.Waiting : CleanupResult.PinsLeft;
                case var error:
                    throw new Win32Exception(error);
            }
        }
#pragma warning disable CA1031 // The other accounts come next.
        catch (Exception e)
#pragma warning restore CA1031
        {
            AuditLog.Warning(AuditEvent.CleanupIncomplete, $"Uninstall couldn't remove the hops of {account.QualifiedName}: {e.Message}");

            // What fails while the account is signed in may work the next time.
            return wait ? CleanupResult.Waiting : CleanupResult.Failed;
        }
    }
}
