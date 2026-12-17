namespace UserHop.Tests;

public sealed class CliCommandTests
{
    [Theory]
    [InlineData(CliVerb.Help, null)]
    [InlineData(CliVerb.Help, null, "--help")]
    [InlineData(CliVerb.Install, null, "install")]
    [InlineData(CliVerb.Uninstall, null, "uninstall")]
    [InlineData(CliVerb.Add, "bob", "add", "bob")]
    [InlineData(CliVerb.Remove, "bob", "remove", "bob")]
    [InlineData(CliVerb.Status, null, "status")]
    [InlineData(CliVerb.Hop, "bob", "hop", "bob")]
    [InlineData(CliVerb.Password, "bob", "password", "bob")]
    internal void ParsesCommands(CliVerb verb, string? user, params string[] args)
    {
        var command = CliCommand.Parse(args);

        Assert.Equal(verb, command.Verb);
        Assert.Equal(user, command.User);
    }

    [Theory]
    [InlineData(false, false, false, false, "add", "bob")]
    [InlineData(true, false, false, false, "add", "bob", "--desktop")]
    [InlineData(false, true, false, false, "add", "bob", "--system")]
    [InlineData(true, true, false, false, "add", "bob", "--system", "--desktop")]
    [InlineData(false, false, false, false, "hop", "bob")]
    [InlineData(false, false, true, false, "hop", "bob", "--timing")]
    [InlineData(false, false, false, false, "install")]
    [InlineData(false, false, false, true, "install", "--add-to-path")]
    public void ParsesOptions(bool onDesktop, bool runAsSystem, bool timing, bool addToPath, params string[] args)
    {
        var command = CliCommand.Parse(args);

        Assert.Equal(onDesktop, command.OnDesktop);
        Assert.Equal(runAsSystem, command.RunAsSystem);
        Assert.Equal(timing, command.Timing);
        Assert.Equal(addToPath, command.AddToPath);
    }

    [Theory]
    [InlineData("install", "alice", "bob")]
    [InlineData("install", "--add-to-PATH")]
    [InlineData("add")]
    [InlineData("add", "--desktop")]
    [InlineData("add", "bob", "--laptop")]
    [InlineData("add", "bob", "carol")]
    [InlineData("add", "bob", "--system", "--system")]
    [InlineData("remove")]
    [InlineData("hop")]
    [InlineData("hop", "alice", "bob")]
    [InlineData("hop", "bob", "--fast")]
    [InlineData("uninstall", "now")]
    [InlineData("setup")]
    [InlineData("register-task", "S-1-5-21-1-2-3-1001")]
    [InlineData("jump", "bob")]
    public void RejectsMalformedCommands(params string[] args) =>
        Assert.Throws<UserHopException>(() => CliCommand.Parse(args));
}
