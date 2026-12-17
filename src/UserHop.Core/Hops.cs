using System.Runtime.InteropServices;

namespace UserHop;

// A hop exists when its caller has stored the target's password: knowing it is the permission.
internal static class Hops
{
    public static void Add(string targetNameOrSid, bool onDesktop, TaskKind? taskKind, Hotkey? hotkey, TextWriter output)
    {
        var config = HopConfig.LoadInstalled();
        var caller = Account.Current;
        var target = Account.Resolve(targetNameOrSid);
        if (caller.Sid == target.Sid)
        {
            throw new UserHopException(Authorization.Describe(HopDenial.TargetIsCaller, target));
        }

        if (hotkey is { } keys)
        {
            EnsureHotkeyIsFree(target, keys);
        }

        HopTask.EnsureRegistered(caller, config, taskKind, output);

        HopRecords.Add(target.Sid);
        if (hotkey is not null)
        {
            HopRecords.SetHotkey(target.Sid, hotkey);
        }

        var shortcut = Shortcuts.Create(target, config, onDesktop, HopRecords.GetHotkey(target.Sid));
        var icon = shortcut.HasAccountPicture ? "with their account picture" : "with the default icon (no account picture)";
        output.WriteLine($"Created 'Switch to {target.Name}' {icon} in Start > UserHop. To pin it, right-click it and choose Pin to taskbar.");
        DescribeHotkey(target, output);
        UpdateJumpList(config, output);

        _ = Launcher.Request(WorkerOperation.SetPassword, target.Sid.Value);
        output.WriteLine($"Enter {target.Name}'s password in the prompt that opens. If you cancel, the first switch asks again.");
    }

    public static void Remove(string targetNameOrSid, TextWriter output)
    {
        var config = HopConfig.LoadInstalled();
        var caller = Account.Current;
        var target = Account.Resolve(targetNameOrSid);

        var removedShortcut = Shortcuts.Remove(target);
        HopRecords.Remove(target.Sid);
        UpdateJumpList(config, output);
        if (HopTask.GetKind(caller) is not null)
        {
            _ = Launcher.Request(WorkerOperation.Forget, target.Sid.Value);
        }

        output.WriteLine(removedShortcut
            ? $"Removed the hop to {target.Name}: its shortcut and stored password."
            : $"Removed the stored password of {target.Name}, if there was one. There was no shortcut to delete.");
    }

    // A null hotkey removes it.
    public static void SetHotkey(string targetNameOrSid, Hotkey? hotkey, TextWriter output)
    {
        var config = HopConfig.LoadInstalled();
        var target = RequireHop(targetNameOrSid);
        if (hotkey is { } keys)
        {
            EnsureHotkeyIsFree(target, keys);
        }

        HopRecords.SetHotkey(target.Sid, hotkey);
        _ = Shortcuts.Create(target, config, onDesktop: false, hotkey);
        DescribeHotkey(target, output);
    }

    // A null target means the hook for every hop; a null command removes the hook.
    public static void SetHook(HookKind kind, string? command, string? targetNameOrSid, TextWriter output)
    {
        _ = HopConfig.LoadInstalled();
        var target = targetNameOrSid is null ? null : RequireHop(targetNameOrSid);
        HopRecords.SetHook(target?.Sid, kind, command);
        var scope = target is null ? "every hop" : $"hops to {target.Name}";
        output.WriteLine(command is null
            ? $"Removed the {kind} command for {scope}."
            : $"The {kind} command for {scope} is now: {command}");
    }

    public static Account RequireHop(string targetNameOrSid)
    {
        var target = Account.Resolve(targetNameOrSid);
        return HopRecords.Contains(target.Sid)
            ? target
            : throw new UserHopException($"You have no hop to {target.Name}. Set one up with 'userhop add {target.Name}'.");
    }

    // The jump list is a convenience; failing to update it mustn't fail the hop setup.
    private static void UpdateJumpList(HopConfig config, TextWriter output)
    {
        try
        {
            JumpList.Update(config);
        }
        catch (COMException e)
        {
            output.WriteLine($"Couldn't update the UserHop jump list: {e.Message}");
        }
    }

    private static void EnsureHotkeyIsFree(Account target, Hotkey hotkey)
    {
        foreach (var other in HopRecords.List().Where(sid => sid != target.Sid))
        {
            if (HopRecords.GetHotkey(other) == hotkey)
            {
                throw new UserHopException($"{hotkey} already switches to {Account.FromSid(other).Name}.");
            }
        }
    }

    private static void DescribeHotkey(Account target, TextWriter output) =>
        output.WriteLine(HopRecords.GetHotkey(target.Sid) is { } hotkey
            ? $"Press {hotkey} to switch to {target.Name}. It works once Windows has seen the shortcut in Start, usually right away; if another app uses the same keys, that app wins."
            : $"No hotkey for {target.Name}. Set one with 'userhop hotkey {target.Name} Ctrl+Alt+<key>'.");
}
