using System.Runtime.InteropServices;
using System.Security.Principal;

namespace UserHop;

// A hop exists when its caller has stored the target's password: knowing it is the permission.
internal static class Hops
{
    public static void Add(string targetNameOrSid, bool onDesktop, TaskKind? taskKind, Hotkey? hotkey, TextWriter output)
    {
        var target = Account.Resolve(targetNameOrSid);
        var shortcut = Create(target, onDesktop, taskKind, hotkey, output);
        var icon = shortcut.HasAccountPicture ? "with their account picture" : "with the default icon (no account picture)";
        output.WriteLine($"Created 'Switch to {target.Name}' {icon} in Start > UserHop. To pin it, right-click it and choose Pin to taskbar.");
        DescribeHotkey(target, output);

        _ = Launcher.Request(WorkerOperation.SetPassword, target.Sid);
        output.WriteLine($"Enter {target.Name}'s password in the prompt that opens. If you cancel, the first switch asks again.");
    }

    // Everything but the password: the caller's task, the record, the shortcut and the jump list.
    public static CreatedShortcut Create(Account target, bool onDesktop, TaskKind? taskKind, Hotkey? hotkey, TextWriter output)
    {
        RequireUnelevated();
        var config = HopConfig.LoadInstalled();
        var caller = Account.Current;
        if (caller.Sid == target.Sid)
        {
            throw new UserHopException(Authorization.Describe(HopDenial.TargetIsCaller, caller));
        }

        if (hotkey is { } keys)
        {
            EnsureHotkeyIsFree(target, keys);
        }

        HopTask.EnsureRegistered(caller, config, taskKind, output);

        HopRecords.Add(target.Sid);
        var shortcut = Shortcuts.Create(target, config, onDesktop, hotkey ?? Shortcuts.GetHotkey(target.Sid));
        UpdateJumpList(config, output);
        return shortcut;
    }

    public static void Remove(string targetNameOrSid, TextWriter output)
    {
        RequireUnelevated();
        var config = HopConfig.LoadInstalled();
        var caller = Account.Current;
        SecurityIdentifier target;
        string name;
        if (SidText.TryParse(targetNameOrSid, out var sid) && HopRecords.ListDeleted().Contains(sid))
        {
            (target, name) = (sid, "the deleted account");
        }
        else
        {
            var account = Account.Resolve(targetNameOrSid);
            (target, name) = (account.Sid, account.Name);
        }

        var removedShortcut = Shortcuts.Remove(target);
        HopRecords.Remove(target);
        UpdateJumpList(config, output);
        if (HopTask.GetKind(caller) is not null)
        {
            _ = Launcher.Request(WorkerOperation.Forget, target);
        }

        output.WriteLine(removedShortcut
            ? $"Removed the hop to {name}: its shortcut and saved password."
            : $"Removed the saved password of {name}, if there was one. There was no shortcut to delete.");
    }

    // A null hotkey removes it.
    public static void SetHotkey(string targetNameOrSid, Hotkey? hotkey, TextWriter output)
    {
        RequireUnelevated();
        var config = HopConfig.LoadInstalled();
        var target = RequireHop(targetNameOrSid);
        if (hotkey is { } keys)
        {
            EnsureHotkeyIsFree(target, keys);
        }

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

    // After uninstall: the current account's shortcuts, icons, jump list and hop records.
    public static void RemoveAll()
    {
        RequireUnelevated();
        JumpList.Delete();
        Shortcuts.RemoveAll();
        HopRecords.RemoveAll();
    }

    // Whether switching to the target can go through the caller's task with a saved password.
    public static bool IsSetUp(Account target) =>
        HopConfig.Load() is not null && HopRecords.Contains(target.Sid) && HopTask.GetKind(Account.Current) is not null;

    public static Account RequireHop(string targetNameOrSid)
    {
        var target = Account.Resolve(targetNameOrSid);
        return HopRecords.Contains(target.Sid)
            ? target
            : throw new UserHopException($"You have no hop to {target.Name}. Set one up with 'userhop add {target.Name}'.");
    }

    // Elevated, UserHop doesn't create or delete files in the user's own folders: any program running
    // as the user can turn those folders into links, and an elevated write or delete would follow them.
    private static void RequireUnelevated()
    {
        if (Account.IsCurrentProcessElevated)
        {
            throw new UserHopException("Run this in a terminal without administrator rights. Elevated, UserHop doesn't change files in your own folders, because other programs could redirect them.");
        }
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
        foreach (var other in HopRecords.ListAccounts().Where(account => account.Sid != target.Sid))
        {
            if (Shortcuts.GetHotkey(other.Sid) == hotkey)
            {
                throw new UserHopException($"{hotkey} already switches to {other.Name}.");
            }
        }
    }

    private static void DescribeHotkey(Account target, TextWriter output) =>
        output.WriteLine(Shortcuts.GetHotkey(target.Sid) is { } hotkey
            ? $"Press {hotkey} to switch to {target.Name}. It works once Windows has seen the shortcut in Start, usually right away; if another app uses the same keys, that app wins."
            : $"No hotkey for {target.Name}. Set one with 'userhop hotkey {target.Name} Ctrl+Alt+<key>'.");
}
