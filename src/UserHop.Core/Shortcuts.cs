using System.Runtime.InteropServices;
using Microsoft.Win32;
using UserHop.Native;

namespace UserHop;

internal sealed record CreatedShortcut(Account Target, IReadOnlyList<string> Paths, bool HasAccountPicture);

// Per-user "Switch to <user>" shortcuts. The paths UserHop created are recorded in HKCU, so
// cleanup deletes only those and never a shortcut the user made.
internal static class Shortcuts
{
    private const string KeyPath = @"Software\UserHop";
    private const string CreatedValueName = "Shortcuts";

    public static string StartMenuFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "UserHop");

    private static string IconFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "UserHop", "Icons");

    private static string DesktopFolder => Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);

    public static string FileName(Account target) => $"Switch to {target.Name}.lnk";

    public static string? TargetNameFromFileName(string path)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        return name.StartsWith("Switch to ", StringComparison.Ordinal) ? name["Switch to ".Length..] : null;
    }

    // Creates or rewrites the target's shortcuts. A desktop copy made earlier is kept. The hotkey goes
    // only on the Start menu copy, so two shortcuts never compete for the same keys.
    public static CreatedShortcut Create(Account target, HopConfig config, bool onDesktop, Hotkey? hotkey)
    {
        var icon = CreateIcon(target);
        var desktopCopy = Path.Combine(DesktopFolder, FileName(target));
        var startMenuCopy = Path.Combine(StartMenuFolder, FileName(target));
        var paths = onDesktop || ReadRecord().Contains(desktopCopy, StringComparer.OrdinalIgnoreCase) && File.Exists(desktopCopy)
            ? new List<string> { startMenuCopy, desktopCopy }
            : [startMenuCopy];
        foreach (var path in paths)
        {
            _ = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            Save(path, target, config, icon, path == startMenuCopy ? hotkey : null);
        }

        WriteRecord(ReadRecord().Union(paths, StringComparer.OrdinalIgnoreCase));
        return new CreatedShortcut(target, paths, icon is not null);
    }

    // Returns true if any shortcut to the target was deleted.
    public static bool Remove(Account target)
    {
        var record = ReadRecord();
        var removed = record.Where(path => string.Equals(Path.GetFileName(path), FileName(target), StringComparison.OrdinalIgnoreCase)).ToList();
        foreach (var path in removed)
        {
            File.Delete(path);
        }

        WriteRecord(record.Except(removed, StringComparer.OrdinalIgnoreCase));
        File.Delete(Path.Combine(IconFolder, $"{target.Sid.Value}.ico"));
        DeleteEmptyFolders();
        return removed.Count > 0;
    }

    // Shortcuts UserHop created that still exist.
    public static IReadOnlyList<string> List() => [.. ReadRecord().Where(File.Exists)];

    public static void RemoveAll()
    {
        foreach (var path in ReadRecord())
        {
            File.Delete(path);
        }

        WriteRecord([]);
        if (Directory.Exists(IconFolder))
        {
            foreach (var icon in Directory.EnumerateFiles(IconFolder, "S-1-*.ico"))
            {
                File.Delete(icon);
            }
        }

        DeleteEmptyFolders();
    }

    private static string[] ReadRecord()
    {
        using var key = Registry.CurrentUser.OpenSubKey(KeyPath);
        return key?.GetValue(CreatedValueName) as string[] ?? [];
    }

    private static void WriteRecord(IEnumerable<string> paths)
    {
        var values = paths.ToArray();
        using var key = Registry.CurrentUser.CreateSubKey(KeyPath);
        if (values.Length == 0)
        {
            key.DeleteValue(CreatedValueName, throwOnMissingValue: false);
        }
        else
        {
            key.SetValue(CreatedValueName, values, RegistryValueKind.MultiString);
        }
    }

    private static void DeleteEmptyFolders()
    {
        DeleteFolderIfEmpty(StartMenuFolder);
        DeleteFolderIfEmpty(IconFolder);
        DeleteFolderIfEmpty(Path.GetDirectoryName(IconFolder)!);
    }

    private static string? CreateIcon(Account target)
    {
        if (AccountPicture.FindFile(target.Sid) is not { } picture)
        {
            return null;
        }

        _ = Directory.CreateDirectory(IconFolder);
        var path = Path.Combine(IconFolder, $"{target.Sid.Value}.ico");
        File.WriteAllBytes(path, IconRenderer.FromImageFile(picture));
        return path;
    }

    private static void Save(string path, Account target, HopConfig config, string? icon, Hotkey? hotkey)
    {
        var link = ComObjects.Create<IShellLinkW>(ShellIds.ShellLinkClass, ShellIds.ShellLink);
        link.SetPath(config.WorkerPath);
        link.SetArguments($"hop {target.Sid.Value}");
        link.SetWorkingDirectory(config.InstallDirectory);
        link.SetDescription($"Switch to {target.Name} with UserHop");
        if (icon is not null)
        {
            link.SetIconLocation(icon, 0);
        }

        if (hotkey is { } keys)
        {
            link.SetHotkey(keys.Value);
        }

        // A distinct ID per target keeps pinned shortcuts from merging on the taskbar.
        var appUserModelId = Marshal.StringToCoTaskMemUni($"UserHop.Hop.{target.Sid.Value}");
        try
        {
            var properties = (IPropertyStore)link;
            properties.SetValue(PropertyKey.AppUserModelId, PropVariant.FromString(appUserModelId));
            properties.Commit();
        }
        finally
        {
            Marshal.FreeCoTaskMem(appUserModelId);
        }

        ((IPersistFile)link).Save(path, remember: true);
    }

    private static void DeleteFolderIfEmpty(string folder)
    {
        if (Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any())
        {
            Directory.Delete(folder);
        }
    }
}
