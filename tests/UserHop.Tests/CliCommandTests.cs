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
    [InlineData(false, null, false, false, "add", "bob")]
    [InlineData(true, null, false, false, "add", "bob", "--desktop")]
    [InlineData(false, TaskKind.System, false, false, "add", "bob", "--system")]
    [InlineData(true, TaskKind.System, false, false, "add", "bob", "--system", "--desktop")]
    [InlineData(false, TaskKind.User, false, false, "add", "bob", "--as-me")]
    [InlineData(false, null, false, false, "hop", "bob")]
    [InlineData(false, null, true, false, "hop", "bob", "--timing")]
    [InlineData(false, null, false, false, "install")]
    [InlineData(false, null, false, true, "install", "--add-to-path")]
    internal void ParsesOptions(bool onDesktop, TaskKind? taskKind, bool timing, bool addToPath, params string[] args)
    {
        var command = CliCommand.Parse(args);

        Assert.Equal(onDesktop, command.OnDesktop);
        Assert.Equal(taskKind, command.TaskKind);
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
    [InlineData("add", "bob", "--system", "--as-me")]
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
