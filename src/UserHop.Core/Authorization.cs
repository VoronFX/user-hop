using System.Security.Principal;

namespace UserHop;

internal enum HopDenial
{
    None,
    CallerNotSetUp,
    TargetNotSetUp,
    TargetIsCaller,
    NotAtConsole,
}

internal static class Authorization
{
    public static HopDenial Check(
        IReadOnlyCollection<SecurityIdentifier> users,
        SecurityIdentifier caller,
        SecurityIdentifier target,
        uint callerSessionId,
        uint consoleSessionId)
    {
        if (!users.Contains(caller))
        {
            return HopDenial.CallerNotSetUp;
        }

        if (!users.Contains(target))
        {
            return HopDenial.TargetNotSetUp;
        }

        if (caller == target)
        {
            return HopDenial.TargetIsCaller;
        }

        return callerSessionId == consoleSessionId ? HopDenial.None : HopDenial.NotAtConsole;
    }

    public static string Describe(HopDenial denial, Account caller, Account target) => denial switch
    {
        HopDenial.CallerNotSetUp => $"UserHop isn't set up for {caller}. An admin can add this account with 'userhop install'.",
        HopDenial.TargetNotSetUp => $"UserHop isn't set up for {target}. An admin can add this account with 'userhop install'.",
        HopDenial.TargetIsCaller => $"You're already signed in as {target}.",
        HopDenial.NotAtConsole => "UserHop only switches users from the session shown on this computer's screen, not from a remote session.",
        _ => throw new ArgumentOutOfRangeException(nameof(denial)),
    };
}
