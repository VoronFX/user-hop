namespace UserHop;

// Per-user setup, run by each user once while signed in. Install runs it for the installing user.
internal static class Setup
{
    public static void Run(bool onDesktop, TextWriter output)
    {
        var config = HopConfig.Load() ?? throw new UserHopException("UserHop isn't installed on this computer.");
        var caller = Account.Current;
        if (!config.Users.Contains(caller.Sid))
        {
            throw new UserHopException(Authorization.Describe(HopDenial.CallerNotSetUp, caller, caller));
        }

        Shortcuts.RemoveRecorded();
        var created = config.Users
            .Where(user => user != caller.Sid)
            .Select(Account.FromSid)
            .Select(target => Shortcuts.Create(target, config, onDesktop))
            .ToList();
        Shortcuts.Record(created.SelectMany(shortcut => shortcut.Paths));

        foreach (var shortcut in created)
        {
            var icon = shortcut.HasAccountPicture ? "with their account picture" : "with the default icon (no account picture)";
            output.WriteLine($"Created 'Switch to {shortcut.Target.Name}' {icon}.");
        }

        output.WriteLine($"Find them in Start under UserHop ({Shortcuts.StartMenuFolder}). To pin one, right-click it and choose Pin to taskbar.");
    }
}
