using System.Runtime.InteropServices;
using System.Security.Principal;
using UserHop.Native;

namespace UserHop;

internal sealed record CreatedShortcut(Account Target, IReadOnlyList<string> Paths, bool HasAccountPicture);

// Per-user "Switch to <user>" shortcuts: one in Start > UserHop, optionally a copy on the desktop.
// Each hop records its shortcut's file name, so a renamed account's shortcut is still found. Any program
// running as the user can edit that record, so only a "Switch to *.lnk" name inside the two shortcut
// folders is ever used.
internal static class Shortcuts
{
    private const string FileNamePrefix = "Switch to ";
    private const string FileNameExtension = ".lnk";
    private const string AppShortcutFileName = "UserHop.lnk";
    private const uint StgmRead = 0;

    private static string StartMenuFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "UserHop");

    private static string CommonStartMenuFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), "UserHop");

    private static string IconFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "UserHop", "Icons");

    private static string DesktopFolder => Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);

    // Creates or rewrites the target's shortcuts, renaming them if the account was renamed. A desktop
    // copy made earlier is kept. The hotkey goes only on the Start menu copy, so two shortcuts never
    // compete for the same keys.
    public static CreatedShortcut Create(Account target, HopConfig config, bool onDesktop, Hotkey? hotkey)
    {
        RequireUnelevated();
        var fileName = $"{FileNamePrefix}{target.Name}{FileNameExtension}";
        var previous = RecordedFileName(target.Sid);
        onDesktop |= previous is not null && File.Exists(Path.Combine(DesktopFolder, previous));
        if (previous is not null && previous != fileName)
        {
            DeleteCopies(previous);
        }

        var icon = CreateIcon(target);
        var startMenuCopy = Path.Combine(StartMenuFolder, fileName);
        List<string> paths = onDesktop ? [startMenuCopy, Path.Combine(DesktopFolder, fileName)] : [startMenuCopy];
        foreach (var path in paths)
        {
            _ = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            Save(path, target, config, icon, path == startMenuCopy ? hotkey : null);
        }

        HopRecords.SetShortcut(target.Sid, fileName);
        return new CreatedShortcut(target, paths, icon is not null);
    }

    // Returns true if any shortcut to the target was deleted.
    public static bool Remove(SecurityIdentifier target)
    {
        RequireUnelevated();
        var removed = false;
        if (RecordedFileName(target) is { } fileName)
        {
            foreach (var path in CopiesOf(fileName))
            {
                TaskbarPins.Remove(path);
            }

            removed = DeleteCopies(fileName);
        }

        DeleteFile(IconPath(target));
        DeleteEmptyFolders();
        return removed;
    }

    // Elevated through UAC, UserHop doesn't create or delete files in the user's own folders: the user's
    // unelevated programs can turn those folders into links, and an elevated write or delete would
    // follow them.
    public static void RequireUnelevated()
    {
        if (Account.IsCurrentProcessUacElevated)
        {
            throw new UserHopException("UserHop is running as administrator, so it doesn't change files in your own folders: other programs could redirect them. Run it without administrator rights.");
        }
    }

    public static bool Exists(SecurityIdentifier target) =>
        RecordedFileName(target) is { } fileName && File.Exists(Path.Combine(StartMenuFolder, fileName));

    public static bool HasDesktopCopy(SecurityIdentifier target) =>
        RecordedFileName(target) is { } fileName && File.Exists(Path.Combine(DesktopFolder, fileName));

    // The hotkey lives only on the shortcut, so a key changed in the shortcut's Properties counts too.
    // Explorer also honors one set on the desktop copy.
    public static Hotkey? GetHotkey(SecurityIdentifier target)
    {
        if (RecordedFileName(target) is not { } fileName)
        {
            return null;
        }

        foreach (var path in CopiesOf(fileName))
        {
            if (File.Exists(path))
            {
                var link = ComObjects.Create<IShellLinkW>(ShellIds.ShellLinkClass, ShellIds.ShellLink);
                ((IPersistFile)link).Load(path, StgmRead);
                link.GetHotkey(out var value);
                if (value != 0)
                {
                    return new Hotkey(value);
                }
            }
        }

        return null;
    }

    // An item for the jump list: switches to the target, with their account picture when there is one.
    public static IShellLinkW CreateHopLink(Account target, HopConfig config)
    {
        var icon = IconPath(target.Sid);
        return CreateLink(
            config, $"hop {target.Sid.Value}", $"Switch to {target.Name} with UserHop", File.Exists(icon) ? icon : null, appUserModelId: null, title: $"Switch to {target.Name}");
    }

    public static IShellLinkW CreateOpenAppLink(HopConfig config) =>
        CreateLink(config, string.Empty, "Open the UserHop window", icon: null, appUserModelId: null, title: "Open UserHop");

    public static IShellLinkW CreateSeparator()
    {
        var link = ComObjects.Create<IShellLinkW>(ShellIds.ShellLinkClass, ShellIds.ShellLink);
        var properties = (IPropertyStore)link;
        properties.SetValue(PropertyKey.IsDestListSeparator, PropVariant.True);
        properties.Commit();
        return link;
    }

    // The "UserHop" shortcut in every account's Start, made by install: it opens the setup window, and
    // pinned, its right-click menu lists the account's own hops.
    public static void CreateAppShortcut(HopConfig config)
    {
        _ = Directory.CreateDirectory(CommonStartMenuFolder);
        var link = CreateLink(config, string.Empty, "Switch users with UserHop", icon: null, JumpList.AppUserModelId, title: null);
        ((IPersistFile)link).Save(Path.Combine(CommonStartMenuFolder, AppShortcutFileName), remember: true);
    }

    public static void RemoveAppShortcut()
    {
        DeleteFile(Path.Combine(CommonStartMenuFolder, AppShortcutFileName));
        DeleteFolderIfEmpty(CommonStartMenuFolder);
    }

    // The current account's hop shortcuts and icons, and all its pins.
    public static void RemoveAll()
    {
        RequireUnelevated();
        TaskbarPins.RemoveAll();
        foreach (var target in HopRecords.List())
        {
            _ = Remove(target);
        }

        if (Directory.Exists(IconFolder))
        {
            foreach (var icon in Directory.EnumerateFiles(IconFolder, "S-1-*.ico"))
            {
                File.Delete(icon);
            }
        }

        DeleteEmptyFolders();
    }

    // Whether another account, given by its profile folder, has hop shortcuts, icons or pins.
    public static bool AnyIn(string profileFolder) =>
        Directory.Exists(Path.Combine(profileFolder, @"AppData\Roaming\Microsoft\Windows\Start Menu\Programs\UserHop"))
        || Directory.Exists(Path.Combine(profileFolder, @"AppData\Local\UserHop"))
        || TaskbarPins.ListIn(Path.Combine(profileFolder, @"AppData\Roaming")).Count > 0;

    public static bool IsUserHopShortcutFileName(string name) =>
        IsHopShortcutFileName(name) || string.Equals(name, AppShortcutFileName, StringComparison.OrdinalIgnoreCase);

    public static bool IsHopShortcutFileName(string name) =>
        name.StartsWith(FileNamePrefix, StringComparison.Ordinal)
        && name.EndsWith(FileNameExtension, StringComparison.OrdinalIgnoreCase)
        && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;

    private static string? RecordedFileName(SecurityIdentifier target) =>
        HopRecords.GetShortcut(target) is { } name && IsHopShortcutFileName(name) ? name : null;

    private static string[] CopiesOf(string fileName) => [Path.Combine(StartMenuFolder, fileName), Path.Combine(DesktopFolder, fileName)];

    private static bool DeleteCopies(string fileName)
    {
        var deleted = false;
        foreach (var path in CopiesOf(fileName))
        {
            deleted |= DeleteFile(path);
        }

        return deleted;
    }

    // Unlike File.Delete, doesn't throw when the folder is gone too.
    private static bool DeleteFile(string path)
    {
        if (!File.Exists(path))
        {
            return false;
        }

        File.Delete(path);
        return true;
    }

    private static void DeleteEmptyFolders()
    {
        DeleteFolderIfEmpty(StartMenuFolder);
        DeleteFolderIfEmpty(IconFolder);
        DeleteFolderIfEmpty(Path.GetDirectoryName(IconFolder)!);
    }

    private static string IconPath(SecurityIdentifier target) => Path.Combine(IconFolder, $"{target.Value}.ico");

    private static string? CreateIcon(Account target)
    {
        if (AccountPicture.FindFile(target.Sid) is not { } picture)
        {
            return null;
        }

        _ = Directory.CreateDirectory(IconFolder);
        var path = IconPath(target.Sid);
        File.WriteAllBytes(path, IconRenderer.FromImageFile(picture));
        return path;
    }

    private static void Save(string path, Account target, HopConfig config, string? icon, Hotkey? hotkey)
    {
        var link = CreateLink(config, $"hop {target.Sid.Value}", $"Switch to {target.Name} with UserHop", icon, JumpList.HopAppUserModelId(target.Sid), title: null);
        if (hotkey is { } keys)
        {
            link.SetHotkey(keys.Value);
        }

        ((IPersistFile)link).Save(path, remember: true);
    }

    private static IShellLinkW CreateLink(HopConfig config, string arguments, string description, string? icon, string? appUserModelId, string? title)
    {
        var link = ComObjects.Create<IShellLinkW>(ShellIds.ShellLinkClass, ShellIds.ShellLink);
        link.SetPath(config.WorkerPath);
        link.SetArguments(arguments);
        link.SetWorkingDirectory(config.InstallDirectory);
        link.SetDescription(description);
        link.SetIconLocation(icon ?? config.WorkerPath, 0);

        var properties = (IPropertyStore)link;
        SetString(properties, PropertyKey.AppUserModelId, appUserModelId);
        SetString(properties, PropertyKey.Title, title);
        properties.Commit();
        return link;
    }

    private static void SetString(IPropertyStore properties, PropertyKey key, string? value)
    {
        if (value is null)
        {
            return;
        }

        var text = Marshal.StringToCoTaskMemUni(value);
        try
        {
            properties.SetValue(key, PropVariant.FromString(text));
        }
        finally
        {
            Marshal.FreeCoTaskMem(text);
        }
    }

    private static void DeleteFolderIfEmpty(string folder)
    {
        if (Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any())
        {
            Directory.Delete(folder);
        }
    }
}
