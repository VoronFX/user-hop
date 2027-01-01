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
    [InlineData(CliVerb.Update, null, "update")]
    [InlineData(CliVerb.Remove, "bob", "forget", "bob")]
    [InlineData(CliVerb.Hop, "bob", "to", "bob")]
    [InlineData(CliVerb.Hop, "bob", "hop", "bob")]
    [InlineData(CliVerb.Password, "bob", "password", "bob")]
    [InlineData(CliVerb.Hotkey, "bob", "hotkey", "bob", "none")]
    internal void ParsesCommands(CliVerb verb, string? user, params string[] args)
    {
        var command = CliCommand.Parse(args);

        Assert.Equal(verb, command.Verb);
        Assert.Equal(user, command.User);
    }

    [Theory]
    [InlineData(false, null, "add", "bob")]
    [InlineData(true, null, "add", "bob", "--desktop")]
    [InlineData(false, TaskKind.System, "add", "bob", "--run-as", "system")]
    [InlineData(true, TaskKind.System, "add", "bob", "--run-as", "system", "--desktop")]
    [InlineData(false, TaskKind.User, "add", "bob", "--run-as", "me")]
    [InlineData(false, TaskKind.System, "add", "bob", "--run-as", "SYSTEM")]
    internal void ParsesAddOptions(bool onDesktop, TaskKind? taskKind, params string[] args)
    {
        var command = CliCommand.Parse(args);

        Assert.Equal(onDesktop, command.OnDesktop);
        Assert.Equal(taskKind, command.TaskKind);
    }

    [Theory]
    [InlineData(false, "to", "bob")]
    [InlineData(true, "to", "bob", "--timing")]
    public void ParsesTiming(bool timing, params string[] args) =>
        Assert.Equal(timing, CliCommand.Parse(args).Timing);

    [Theory]
    [InlineData(false, "to", "bob")]
    [InlineData(true, "to", "bob", "--save")]
    [InlineData(true, "hop", "bob", "--password", "-", "--save")]
    public void ParsesSave(bool save, params string[] args) =>
        Assert.Equal(save, CliCommand.Parse(args).Save);

    [Theory]
    [InlineData(false, "install")]
    [InlineData(true, "install", "--add-to-path")]
    public void ParsesInstallOptions(bool addToPath, params string[] args) =>
        Assert.Equal(addToPath, CliCommand.Parse(args).AddToPath);

    [Theory]
    [InlineData(false, false, "uninstall")]
    [InlineData(true, false, "uninstall", "--quiet")]
    [InlineData(false, true, "uninstall", "--allow-leftovers")]
    [InlineData(true, true, "uninstall", "--quiet", "--allow-leftovers")]
    [InlineData(true, true, "uninstall", "--allow-leftovers", "--quiet")]
    public void ParsesUninstallOptions(bool quiet, bool allowLeftovers, params string[] args)
    {
        var command = CliCommand.Parse(args);

        Assert.Equal(quiet, command.Quiet);
        Assert.Equal(allowLeftovers, command.AllowLeftovers);
    }

    [Theory]
    [InlineData(true, "sign-in", "on")]
    [InlineData(false, "sign-in", "off")]
    public void ParsesSignIn(bool turnOn, params string[] args)
    {
        var parsed = CliCommand.Parse(args);

        Assert.Equal(CliVerb.SignIn, parsed.Verb);
        Assert.Equal(turnOn, parsed.TurnOn);
    }

    [Theory]
    [InlineData(HookKind.PreHop, "taskkill /im app.exe", null, "hook", "prehop", "taskkill /im app.exe")]
    [InlineData(HookKind.PostHop, null, null, "hook", "posthop", "none")]
    [InlineData(HookKind.PreHop, "pause-music.cmd", "bob", "hook", "prehop", "pause-music.cmd", "--to", "bob")]
    internal void ParsesHooks(HookKind kind, string? command, string? user, params string[] args)
    {
        var parsed = CliCommand.Parse(args);

        Assert.Equal(CliVerb.Hook, parsed.Verb);
        Assert.Equal(kind, parsed.HookKind);
        Assert.Equal(command, parsed.Command);
        Assert.Equal(user, parsed.User);
    }

    [Theory]
    [InlineData(null, "to", "bob")]
    [InlineData("s3cret", "to", "bob", "--password", "s3cret")]
    [InlineData("-x", "to", "bob", "--timing", "--password", "-x")]
    [InlineData("-", "to", "bob", "--password", "-")]
    public void ParsesPasswords(string? expected, params string[] args) =>
        Assert.Equal(expected, CliCommand.Parse(args).Password);

    [Fact]
    public void HidesThePasswordWhenRejectingArguments()
    {
        var error = Assert.Throws<UserHopException>(() => CliCommand.Parse(["to", "bob", "--password", "s3cret", "--fast"]));

        Assert.DoesNotContain("s3cret", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0x0631, "add", "bob", "--hotkey", "Ctrl+Alt+1")]
    [InlineData(0x0631, "add", "bob", "--desktop", "--hotkey", "ctrl+alt+1", "--run-as", "system")]
    [InlineData(0x0648, "hotkey", "bob", "Ctrl+Alt+H")]
    [InlineData(-1, "hotkey", "bob", "none")]
    [InlineData(-1, "add", "bob")]
    public void ParsesHotkeys(int expected, params string[] args) =>
        Assert.Equal(expected, CliCommand.Parse(args).Hotkey is { } hotkey ? hotkey.Value : -1);

    [Theory]
    [InlineData("install", "alice", "bob")]
    [InlineData("install", "--add-to-PATH")]
    [InlineData("add")]
    [InlineData("add", "--desktop")]
    [InlineData("add", "bob", "--laptop")]
    [InlineData("add", "bob", "carol")]
    [InlineData("add", "bob", "--run-as")]
    [InlineData("add", "bob", "--run-as", "admin")]
    [InlineData("add", "bob", "--run-as", "me", "--run-as", "system")]
    [InlineData("add", "bob", "--hotkey")]
    [InlineData("add", "bob", "--hotkey", "H")]
    [InlineData("add", "bob", "--hotkey", "Ctrl+Alt+1", "--hotkey", "Ctrl+Alt+2")]
    [InlineData("sign-in")]
    [InlineData("sign-in", "yes")]
    [InlineData("hotkey", "bob")]
    [InlineData("hotkey", "bob", "Shift+H")]
    [InlineData("hook", "prehop")]
    [InlineData("hook", "PreHop", "x")]
    [InlineData("hook", "before", "x")]
    [InlineData("hook", "prehop", " ")]
    [InlineData("hook", "prehop", "x", "--to")]
    [InlineData("hook", "prehop", "x", "--for", "bob")]
    [InlineData("remove")]
    [InlineData("to")]
    [InlineData("to", "alice", "bob")]
    [InlineData("to", "bob", "--fast")]
    [InlineData("to", "bob", "--password")]
    [InlineData("to", "bob", "--password", "")]
    [InlineData("to", "bob", "--password", "a", "--password", "b")]
    [InlineData("to", "bob", "--timing", "--timing")]
    [InlineData("to", "bob", "--save", "--save")]
    [InlineData("add", "bob", "--save")]
    [InlineData("uninstall", "now")]
    [InlineData("uninstall", "--allow-leftovers", "--allow-leftovers")]
    [InlineData("register-task", "S-1-5-21-1-2-3-1001")]
    public void RejectsMalformedCommands(params string[] args) =>
        Assert.Throws<UserHopException>(() => CliCommand.Parse(args));
}
