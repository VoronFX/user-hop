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
    Hotkey,
    Hook,
    Update,
    SignIn,
}

internal sealed record CliCommand(
    CliVerb Verb,
    string? User = null,
    bool OnDesktop = false,
    TaskKind? TaskKind = null,
    Hotkey? Hotkey = null,
    HookKind? HookKind = null,
    string? Command = null,
    bool Timing = false,
    bool AddToPath = false,
    bool Quiet = false,
    bool AllowLeftovers = false,
    string? Password = null,
    bool Save = false,
    bool TurnOn = false)
{
    public const string Usage = """
        Usage:
          userhop install [--add-to-path]     Install UserHop on this PC (run as administrator).
                                              --add-to-path lets you type 'userhop' in any new terminal.
          userhop uninstall [--allow-leftovers] [--quiet]
                                              Remove UserHop and every account's hops (run as administrator).
                                              Accounts that aren't signed in are cleaned when they next sign in;
                                              until then, for at most 30 days, the program stays. --allow-leftovers
                                              removes it at once, even if that leaves shortcuts in such accounts,
                                              mainly in administrators'.
                                              --quiet, for scripts and winget, shows nothing but the administrator
                                              prompt, and that only if needed.
          userhop add <user> [--desktop] [--hotkey <keys>] [--run-as me|system]
                                              Set up a hop to <user>: creates the shortcut and asks for their password.
                                              --hotkey sets keys such as Ctrl+Alt+1 (Ctrl or Alt, a letter, digit or F-key).
                                              --run-as sets what your hop task runs as: me (admins only; their default)
                                              or system. Standard accounts always use system. Changing it clears your
                                              saved passwords. Without UserHop installed, only saves the password, for
                                              switching as administrator; that needs an administrator account.
          userhop remove <user>               Delete the shortcut and saved password for <user>. Also: forget.
          userhop status                      Check the installation (as administrator, also your saved passwords).
          userhop to <user> [--save] [--timing] [--password <password>]
                                              Switch to <user>. Also: hop. --timing prints how long each step took.
                                              Without a hop set up, or with --password or --save, switches as
                                              administrator, like tscon: with the saved password, or asking for it.
                                              --save saves the password that switched. --password works only in an
                                              administrator terminal, and your shell history keeps it;
                                              --password - reads it from piped input, or asks without echoing it.
          userhop password <user>             Update the saved password of <user>.
          userhop hotkey <user> <keys | none> Set or remove the hotkey of your hop to <user>.
          userhop hook <prehop | posthop> <command | none> [--to <user>]
                                              Set or remove a command run before or after switching, without admin
                                              rights: for every hop, or with --to only for hops to <user>.
          userhop sign-in <on | off>          Turn automatic sign-in on or off for this PC (run as administrator).
                                              When on, a hop to an account that isn't signed in signs it in with
                                              the saved password, instead of showing its tile on the sign-in screen.
          userhop update                      Ask GitHub whether a newer version is out. UserHop connects to the
                                              internet only for this, and for Check for updates in its window.
          userhop help                        Show this help.
        """;

    public static CliCommand Parse(string[] args)
    {
        if (args is ["add", var addTarget, .. var options] && IsUserName(addTarget))
        {
            return ParseAdd(addTarget, options, args);
        }

        if (args is ["to" or "hop", var toTarget, .. var toOptions] && IsUserName(toTarget))
        {
            return ParseTo(toTarget, toOptions, args);
        }

        if (args is ["uninstall", .. var uninstallOptions])
        {
            return ParseUninstall(uninstallOptions, args);
        }

        return args switch
        {
            [] or ["help" or "-h" or "--help" or "/?"] => new CliCommand(CliVerb.Help),
            ["install"] => new CliCommand(CliVerb.Install),
            ["install", "--add-to-path"] => new CliCommand(CliVerb.Install, AddToPath: true),
            ["remove" or "forget", var user] when IsUserName(user) => new CliCommand(CliVerb.Remove, user),
            ["status"] => new CliCommand(CliVerb.Status),
            ["update"] => new CliCommand(CliVerb.Update),
            ["sign-in", "on"] => new CliCommand(CliVerb.SignIn, TurnOn: true),
            ["sign-in", "off"] => new CliCommand(CliVerb.SignIn),
            ["password", var user] when IsUserName(user) => new CliCommand(CliVerb.Password, user),
            ["hook", var kind, var command] => ParseHook(kind, command, null, args),
            ["hook", var kind, var command, "--to", var user] when IsUserName(user) => ParseHook(kind, command, user, args),
            ["hotkey", var user, "none"] when IsUserName(user) => new CliCommand(CliVerb.Hotkey, user),
            ["hotkey", var user, var keys] when IsUserName(user) => new CliCommand(CliVerb.Hotkey, user, Hotkey: ParseHotkey(keys)),
            _ => throw Unexpected(args),
        };
    }

    private static CliCommand ParseAdd(string user, string[] options, string[] args)
    {
        var onDesktop = false;
        TaskKind? taskKind = null;
        Hotkey? hotkey = null;
        for (var i = 0; i < options.Length; i++)
        {
            switch (options[i])
            {
                case "--hotkey" when hotkey is null && i + 1 < options.Length:
                    hotkey = ParseHotkey(options[++i]);
                    break;
                case "--desktop" when !onDesktop:
                    onDesktop = true;
                    break;
                case "--run-as" when taskKind is null && i + 1 < options.Length:
                    taskKind = options[++i].ToLowerInvariant() switch
                    {
                        "me" => UserHop.TaskKind.User,
                        "system" => UserHop.TaskKind.System,
                        _ => throw Unexpected(args),
                    };
                    break;
                default:
                    throw Unexpected(args);
            }
        }

        return new CliCommand(CliVerb.Add, user, onDesktop, taskKind, hotkey);
    }

    private static CliCommand ParseTo(string user, string[] options, string[] args)
    {
        var timing = false;
        var save = false;
        string? password = null;
        for (var i = 0; i < options.Length; i++)
        {
            switch (options[i])
            {
                case "--timing" when !timing:
                    timing = true;
                    break;
                case "--save" when !save:
                    save = true;
                    break;
                case "--password" when password is null && i + 1 < options.Length && options[i + 1].Length > 0:
                    password = options[++i];
                    break;
                default:
                    throw Unexpected(args);
            }
        }

        return new CliCommand(CliVerb.Hop, user, Timing: timing, Password: password, Save: save);
    }

    private static CliCommand ParseUninstall(string[] options, string[] args)
    {
        var quiet = false;
        var allowLeftovers = false;
        foreach (var option in options)
        {
            switch (option)
            {
                case "--quiet" when !quiet:
                    quiet = true;
                    break;
                case AccountCleanup.AllowLeftoversOption when !allowLeftovers:
                    allowLeftovers = true;
                    break;
                default:
                    throw Unexpected(args);
            }
        }

        return new CliCommand(CliVerb.Uninstall, Quiet: quiet, AllowLeftovers: allowLeftovers);
    }

    private static CliCommand ParseHook(string kind, string command, string? user, string[] args)
    {
        HookKind? hookKind = kind switch
        {
            "prehop" => UserHop.HookKind.PreHop,
            "posthop" => UserHop.HookKind.PostHop,
            _ => null,
        };
        return hookKind is null || string.IsNullOrWhiteSpace(command)
            ? throw Unexpected(args)
            : new CliCommand(CliVerb.Hook, user, HookKind: hookKind, Command: command == "none" ? null : command);
    }

    private static Hotkey ParseHotkey(string keys) =>
        UserHop.Hotkey.TryParse(keys, out var hotkey)
            ? hotkey.Value
            : throw new UserHopException($"'{keys}' isn't a hotkey Windows accepts. Use Ctrl or Alt, optionally Shift, then a letter, digit or F1–F24, for example Ctrl+Alt+1.");

    private static UserHopException Unexpected(string[] args) =>
        new($"Unexpected arguments: {string.Join(' ', args.Select((arg, i) => i > 0 && args[i - 1] == "--password" ? "***" : arg))}{Environment.NewLine}{Environment.NewLine}{Usage}");

    private static bool IsUserName(string value) => !value.StartsWith('-');
}
