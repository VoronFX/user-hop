using System.Security.Principal;

namespace UserHop;

internal enum HopDenial
{
    None,
    TargetIsCaller,
    NotAtConsole,
}

// Knowing the target's password is the permission to hop: anyone who knows it can already sign in
// as the target. What's left to check is the request's context.
internal static class Authorization
{
    public static HopDenial Check(SecurityIdentifier caller, SecurityIdentifier target, uint callerSessionId, uint consoleSessionId)
    {
        if (caller == target)
        {
            return HopDenial.TargetIsCaller;
        }

        return callerSessionId == consoleSessionId ? HopDenial.None : HopDenial.NotAtConsole;
    }

    public static string Describe(HopDenial denial, Account target) => denial switch
    {
        HopDenial.TargetIsCaller => $"You're already signed in as {target}.",
        HopDenial.NotAtConsole => "UserHop only switches users from the session shown on this computer's screen, not from a remote session.",
        _ => throw new ArgumentOutOfRangeException(nameof(denial)),
    };
}
