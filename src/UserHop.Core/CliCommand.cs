namespace UserHop;

internal enum CliVerb
{
    Help,
    Install,
    Uninstall,
    Password,
    Hop,
}

internal sealed record CliCommand(CliVerb Verb, IReadOnlyList<string> Users)
{
    public const string Usage = """
        Usage:
          userhop install <user> <user> [<user>...]   Set up switching between these accounts (run as administrator)
          userhop uninstall                           Remove UserHop, its tasks and stored passwords (run as administrator)
          userhop hop <user>                          Switch to <user>
          userhop password <user>                     Update the stored password of <user>
          userhop help                                Show this help
        """;

    public static CliCommand Parse(string[] args) => args switch
    {
        [] or ["help" or "-h" or "--help" or "/?"] => new CliCommand(CliVerb.Help, []),
        ["install", .. var users] when users.Length >= 2 => new CliCommand(CliVerb.Install, users),
        ["uninstall"] => new CliCommand(CliVerb.Uninstall, []),
        ["hop", var user] => new CliCommand(CliVerb.Hop, [user]),
        ["password", var user] => new CliCommand(CliVerb.Password, [user]),
        _ => throw new UserHopException($"Unexpected arguments: {string.Join(' ', args)}{Environment.NewLine}{Environment.NewLine}{Usage}"),
    };
}
