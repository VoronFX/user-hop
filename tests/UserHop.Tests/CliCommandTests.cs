namespace UserHop.Tests;

public sealed class CliCommandTests
{
    [Theory]
    [InlineData(CliVerb.Help, "")]
    [InlineData(CliVerb.Help, "", "--help")]
    [InlineData(CliVerb.Install, "alice,bob", "install", "alice", "bob")]
    [InlineData(CliVerb.Install, "alice,bob,carol", "install", "alice", "bob", "carol")]
    [InlineData(CliVerb.Uninstall, "", "uninstall")]
    [InlineData(CliVerb.Setup, "", "setup")]
    [InlineData(CliVerb.Status, "", "status")]
    [InlineData(CliVerb.Hop, "bob", "hop", "bob")]
    [InlineData(CliVerb.Password, "bob", "password", "bob")]
    internal void ParsesCommands(CliVerb verb, string users, params string[] args)
    {
        var command = CliCommand.Parse(args);

        Assert.Equal(verb, command.Verb);
        Assert.Equal(users.Split(',', StringSplitOptions.RemoveEmptyEntries), command.Users);
    }

    [Theory]
    [InlineData(false, false, "setup")]
    [InlineData(true, false, "setup", "--desktop")]
    [InlineData(false, false, "hop", "bob")]
    [InlineData(false, true, "hop", "bob", "--timing")]
    public void ParsesOptions(bool onDesktop, bool timing, params string[] args)
    {
        var command = CliCommand.Parse(args);

        Assert.Equal(onDesktop, command.OnDesktop);
        Assert.Equal(timing, command.Timing);
    }

    [Theory]
    [InlineData("install", "alice")]
    [InlineData("hop")]
    [InlineData("hop", "alice", "bob")]
    [InlineData("uninstall", "now")]
    [InlineData("jump", "bob")]
    [InlineData("setup", "--laptop")]
    [InlineData("hop", "bob", "--fast")]
    public void RejectsMalformedCommands(params string[] args) =>
        Assert.Throws<UserHopException>(() => CliCommand.Parse(args));
}
