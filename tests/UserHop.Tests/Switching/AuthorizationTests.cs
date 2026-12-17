using System.Security.Principal;

namespace UserHop.Tests;

public sealed class AuthorizationTests
{
    private static readonly SecurityIdentifier s_alice = new("S-1-5-21-1-2-3-1001");
    private static readonly SecurityIdentifier s_bob = new("S-1-5-21-1-2-3-1002");

    [Theory]
    [InlineData("bob", true, HopDenial.None)]
    [InlineData("alice", true, HopDenial.TargetIsCaller)]
    [InlineData("bob", false, HopDenial.NotOnADesktop)]
    internal void AllowsAnyOtherAccountFromADesktopSession(string target, bool callerSessionIsActive, HopDenial expected) =>
        Assert.Equal(expected, Authorization.Check(s_alice, target == "alice" ? s_alice : s_bob, callerSessionIsActive));
}
