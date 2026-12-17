namespace UserHop.Tests;

public sealed class AccountTests
{
    [Fact]
    public void ListsLocalAccountsIncludingTheCurrentOne() =>
        Assert.Contains(Account.Current, Account.ListLocal());
}
