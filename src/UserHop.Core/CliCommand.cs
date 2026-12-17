namespace UserHop;

internal enum CliVerb
{
    Help,
    Install,
    Uninstall,
    Add,
    Remove,
    Status,
    Hop,
    Password,
}

internal sealed record CliCommand(
    CliVerb Verb, string? User = null, bool OnDesktop = false, TaskKind? TaskKind = null, bool Timing = false, bool AddToPath = false)
{
    public const string Usage = """
        Usage:
          userhop install [--add-to-path]     Install UserHop on this PC (run as administrator).
                                              --add-to-path lets you type 'userhop' in any new terminal.
          userhop uninstall                   Remove UserHop, its tasks and stored passwords (run as administrator)
          userhop add <user> [--desktop] [--system | --as-me]
                                              Set up a hop to <user>: creates the shortcut and asks for their password.
                                              --system makes your hop task run as SYSTEM, --as-me as you (admins only;
                                              the default). Standard accounts always use SYSTEM. Changing it clears
                                              your stored passwords.
          userhop remove <user>               Delete the shortcut and stored password for <user>
          userhop status                      Check the installation (as administrator, also your stored passwords)
          userhop hop <user> [--timing]       Switch to <user>, optionally printing how long each step took
          userhop password <user>             Update the stored password of <user>
          userhop help                        Show this help
        """;

    public static CliCommand Parse(string[] args)
    {
        if (args is ["add", var addTarget, .. var options] && IsUserName(addTarget))
        {
            return ParseAdd(addTarget, options, args);
        }

        return args switch
        {
            [] or ["help" or "-h" or "--help" or "/?"] => new CliCommand(CliVerb.Help),
            ["install"] => new CliCommand(CliVerb.Install),
            ["install", "--add-to-path"] => new CliCommand(CliVerb.Install, AddToPath: true),
            ["uninstall"] => new CliCommand(CliVerb.Uninstall),
            ["remove", var user] when IsUserName(user) => new CliCommand(CliVerb.Remove, user),
            ["status"] => new CliCommand(CliVerb.Status),
            ["hop", var user] when IsUserName(user) => new CliCommand(CliVerb.Hop, user),
            ["hop", var user, "--timing"] when IsUserName(user) => new CliCommand(CliVerb.Hop, user, Timing: true),
            ["password", var user] when IsUserName(user) => new CliCommand(CliVerb.Password, user),
            _ => throw Unexpected(args),
        };
    }

    private static CliCommand ParseAdd(string user, string[] options, string[] args)
    {
        var onDesktop = false;
        TaskKind? taskKind = null;
        foreach (var option in options)
        {
            switch (option)
            {
                case "--desktop" when !onDesktop:
                    onDesktop = true;
                    break;
                case "--system" when taskKind is null:
                    taskKind = UserHop.TaskKind.System;
                    break;
                case "--as-me" when taskKind is null:
                    taskKind = UserHop.TaskKind.User;
                    break;
                default:
                    throw Unexpected(args);
            }
        }

        return new CliCommand(CliVerb.Add, user, onDesktop, taskKind);
    }

    private static UserHopException Unexpected(string[] args) =>
        new($"Unexpected arguments: {string.Join(' ', args)}{Environment.NewLine}{Environment.NewLine}{Usage}");

    private static bool IsUserName(string value) => !value.StartsWith('-');
}
