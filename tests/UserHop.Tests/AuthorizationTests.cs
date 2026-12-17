using System.Security.Principal;

namespace UserHop.Tests;

public sealed class AuthorizationTests
{
    private static readonly SecurityIdentifier s_alice = new("S-1-5-21-1-2-3-1001");
    private static readonly SecurityIdentifier s_bob = new("S-1-5-21-1-2-3-1002");

    [Theory]
    [InlineData("bob", 1u, 1u, HopDenial.None)]
    [InlineData("alice", 1u, 1u, HopDenial.TargetIsCaller)]
    [InlineData("bob", 3u, 1u, HopDenial.NotAtConsole)]
    internal void AllowsAnyOtherAccountFromTheConsoleSession(string target, uint callerSession, uint consoleSession, HopDenial expected) =>
        Assert.Equal(expected, Authorization.Check(s_alice, target == "alice" ? s_alice : s_bob, callerSession, consoleSession));
}
