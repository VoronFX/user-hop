namespace UserHop;

// A hop exists when its caller has stored the target's password: knowing it is the permission.
internal static class Hops
{
    public static void Add(string targetNameOrSid, bool onDesktop, bool runAsSystem, TextWriter output)
    {
        var config = HopConfig.LoadInstalled();
        var caller = Account.Current;
        var target = Account.Resolve(targetNameOrSid);
        if (caller.Sid == target.Sid)
        {
            throw new UserHopException(Authorization.Describe(HopDenial.TargetIsCaller, target));
        }

        HopTask.EnsureRegistered(caller, config, runAsSystem, output);

        var shortcut = Shortcuts.Create(target, config, onDesktop);
        var icon = shortcut.HasAccountPicture ? "with their account picture" : "with the default icon (no account picture)";
        output.WriteLine($"Created 'Switch to {target.Name}' {icon} in Start > UserHop. To pin it, right-click it and choose Pin to taskbar.");

        _ = Launcher.Request(WorkerOperation.SetPassword, target.Sid.Value);
        output.WriteLine($"Enter {target.Name}'s password in the prompt that opens. If you cancel, the first switch asks again.");
    }

    public static void Remove(string targetNameOrSid, TextWriter output)
    {
        _ = HopConfig.LoadInstalled();
        var caller = Account.Current;
        var target = Account.Resolve(targetNameOrSid);

        var removedShortcut = Shortcuts.Remove(target);
        if (HopTask.GetKind(caller) is not null)
        {
            _ = Launcher.Request(WorkerOperation.Forget, target.Sid.Value);
        }

        output.WriteLine(removedShortcut
            ? $"Removed the hop to {target.Name}: its shortcut and stored password."
            : $"Removed the stored password of {target.Name}, if there was one. There was no shortcut to delete.");
    }
}
