namespace UserHop.Tests;

public sealed class AccountTests
{
    [Fact]
    public void ListsLocalAccountsIncludingTheCurrentOne() =>
        Assert.Contains(Account.Current, Account.ListLocal());

    [Fact]
    public void RejectsAMalformedSid() =>
        Assert.Throws<UserHopException>(() => Account.Resolve("S-1-bogus"));
}
