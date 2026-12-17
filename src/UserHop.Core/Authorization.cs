using System.Security.Principal;

namespace UserHop;

internal enum HopDenial
{
    None,
    TargetIsCaller,
    NotOnADesktop,
}

// Knowing the target's password is the permission to hop: anyone who knows it can already sign in
// as the target. What's left to check is the request's context. Whether the target may be used over
// Remote Desktop is Windows' decision, made when the session moves.
internal static class Authorization
{
    public static HopDenial Check(SecurityIdentifier caller, SecurityIdentifier target, bool callerSessionIsActive) =>
        caller == target ? HopDenial.TargetIsCaller
        : callerSessionIsActive ? HopDenial.None
        : HopDenial.NotOnADesktop;

    // current: the account signed in where the request came from.
    public static string Describe(HopDenial denial, Account current) => denial switch
    {
        HopDenial.TargetIsCaller => $"You're already signed in as {current}.",
        HopDenial.NotOnADesktop => "UserHop switches from a desktop: on this PC's screen, or over Remote Desktop.",
        _ => throw new ArgumentOutOfRangeException(nameof(denial)),
    };

    public static string DescribeSignedOutOverRemoteDesktop(Account target) =>
        $"{target} isn't signed in. Connect as {target} with Remote Desktop instead.";
}
