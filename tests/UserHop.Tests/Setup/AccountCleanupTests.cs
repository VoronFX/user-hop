using System.Security.Principal;

namespace UserHop.Tests;

public sealed class AccountCleanupTests
{
    [Fact]
    public void SaysWhatIsLeftInWhichAccount()
    {
        var lines = AccountCleanup.Describe(
        [
            Cleaned("Cat", CleanupResult.PinsLeft),
            Cleaned("Home", CleanupResult.Clean),
            Cleaned("Kids", CleanupResult.Failed),
            Cleaned("Mia", CleanupResult.Waiting),
            Cleaned("Old", CleanupResult.Disabled),
            Cleaned("Work", CleanupResult.Clean),
        ]).ToList();

        Assert.Equal(6, lines.Count);
        Assert.StartsWith("Removed the hops and shortcuts from these accounts: Cat, Home and Work.", lines[0]);
        Assert.StartsWith("These accounts are cleaned when they next sign in: Mia.", lines[1]);
        Assert.EndsWith("UserHop.exe\" uninstall --allow-leftovers", lines[2]);
        Assert.Equal("These accounts are disabled and keep their hops and shortcuts: Old.", lines[3]);
        Assert.StartsWith("Still pinned to the taskbar of Cat,", lines[4]);
        Assert.StartsWith("Couldn't remove the hops from these accounts: Kids.", lines[5]);
    }

    [Fact]
    public void SaysNothingWhenNobodySetUpHops() => Assert.Empty(AccountCleanup.Describe([]));

    private static CleanedAccount Cleaned(string name, CleanupResult result) =>
        new(new Account(new SecurityIdentifier("S-1-5-21-1-2-3-1001"), "PC", name), result);
}
