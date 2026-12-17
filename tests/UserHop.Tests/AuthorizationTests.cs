using System.Security.Principal;

namespace UserHop.Tests;

public sealed class AuthorizationTests
{
    private static readonly SecurityIdentifier s_alice = new("S-1-5-21-1-2-3-1001");
    private static readonly SecurityIdentifier s_bob = new("S-1-5-21-1-2-3-1002");
    private static readonly SecurityIdentifier s_mallory = new("S-1-5-21-1-2-3-1003");
    private static readonly SecurityIdentifier[] s_users = [s_alice, s_bob];

    [Theory]
    [InlineData("alice", "bob", 1u, 1u, HopDenial.None)]
    [InlineData("mallory", "bob", 1u, 1u, HopDenial.CallerNotSetUp)]
    [InlineData("alice", "mallory", 1u, 1u, HopDenial.TargetNotSetUp)]
    [InlineData("alice", "alice", 1u, 1u, HopDenial.TargetIsCaller)]
    [InlineData("alice", "bob", 3u, 1u, HopDenial.NotAtConsole)]
    internal void AllowsOnlyConfiguredUsersAtTheConsole(string caller, string target, uint callerSession, uint consoleSession, HopDenial expected) =>
        Assert.Equal(expected, Authorization.Check(s_users, Sid(caller), Sid(target), callerSession, consoleSession));

    private static SecurityIdentifier Sid(string name) => name switch
    {
        "alice" => s_alice,
        "bob" => s_bob,
        _ => s_mallory,
    };
}
