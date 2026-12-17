namespace UserHop.Tests;

public sealed class CliCommandTests
{
    [Theory]
    [InlineData(CliVerb.Help, "")]
    [InlineData(CliVerb.Help, "", "--help")]
    [InlineData(CliVerb.Install, "alice,bob", "install", "alice", "bob")]
    [InlineData(CliVerb.Install, "alice,bob,carol", "install", "alice", "bob", "carol")]
    [InlineData(CliVerb.Install, "alice,bob", "install", "alice", "bob", "--add-to-path")]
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
    [InlineData(false, false, false, "setup")]
    [InlineData(true, false, false, "setup", "--desktop")]
    [InlineData(false, false, false, "hop", "bob")]
    [InlineData(false, true, false, "hop", "bob", "--timing")]
    [InlineData(false, false, false, "install", "alice", "bob")]
    [InlineData(false, false, true, "install", "alice", "bob", "--add-to-path")]
    public void ParsesOptions(bool onDesktop, bool timing, bool addToPath, params string[] args)
    {
        var command = CliCommand.Parse(args);

        Assert.Equal(onDesktop, command.OnDesktop);
        Assert.Equal(timing, command.Timing);
        Assert.Equal(addToPath, command.AddToPath);
    }

    [Theory]
    [InlineData("install", "alice")]
    [InlineData("hop")]
    [InlineData("hop", "alice", "bob")]
    [InlineData("uninstall", "now")]
    [InlineData("jump", "bob")]
    [InlineData("setup", "--laptop")]
    [InlineData("hop", "bob", "--fast")]
    [InlineData("install", "alice", "--add-to-path")]
    [InlineData("install", "alice", "--add-to-path", "bob")]
    [InlineData("install", "alice", "bob", "--add-to-PATH")]
    public void RejectsMalformedCommands(params string[] args) =>
        Assert.Throws<UserHopException>(() => CliCommand.Parse(args));
}
