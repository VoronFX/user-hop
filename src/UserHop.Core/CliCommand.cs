namespace UserHop;

internal enum CliVerb
{
    Help,
    Install,
    Uninstall,
    Setup,
    Status,
    Password,
    Hop,
}

internal sealed record CliCommand(CliVerb Verb, IReadOnlyList<string> Users, bool OnDesktop = false, bool Timing = false, bool AddToPath = false)
{
    public const string Usage = """
        Usage:
          userhop install <user> <user> [<user>...] [--add-to-path]   Set up switching between these accounts (run as administrator);
                                                                      --add-to-path also lets you type 'userhop' in any new terminal
          userhop uninstall                                           Remove UserHop, its tasks and stored passwords (run as administrator)
          userhop setup [--desktop]                                   Create your "Switch to" shortcuts in Start, and optionally on the desktop
          userhop status                                              Check the installation (as administrator, also the stored passwords)
          userhop hop <user> [--timing]                               Switch to <user>, optionally printing how long each step took
          userhop password <user>                                     Update the stored password of <user>
          userhop help                                                Show this help
        """;

    public static CliCommand Parse(string[] args) => args switch
    {
        [] or ["help" or "-h" or "--help" or "/?"] => new CliCommand(CliVerb.Help, []),
        ["install", .. var users, "--add-to-path"] when AreUserNames(users) => new CliCommand(CliVerb.Install, users, AddToPath: true),
        ["install", .. var users] when AreUserNames(users) => new CliCommand(CliVerb.Install, users),
        ["uninstall"] => new CliCommand(CliVerb.Uninstall, []),
        ["setup"] => new CliCommand(CliVerb.Setup, []),
        ["setup", "--desktop"] => new CliCommand(CliVerb.Setup, [], OnDesktop: true),
        ["status"] => new CliCommand(CliVerb.Status, []),
        ["hop", var user] => new CliCommand(CliVerb.Hop, [user]),
        ["hop", var user, "--timing"] => new CliCommand(CliVerb.Hop, [user], Timing: true),
        ["password", var user] => new CliCommand(CliVerb.Password, [user]),
        _ => throw new UserHopException($"Unexpected arguments: {string.Join(' ', args)}{Environment.NewLine}{Environment.NewLine}{Usage}"),
    };

    private static bool AreUserNames(string[] users) =>
        users.Length >= 2 && !users.Any(user => user.StartsWith('-'));
}
