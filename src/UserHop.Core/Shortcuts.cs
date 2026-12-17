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

    public static string FileName(Account target) => $"Switch to {target.Name}.lnk";

    public static CreatedShortcut Create(Account target, HopConfig config, bool onDesktop)
    {
        var icon = CreateIcon(target);
        var folders = onDesktop
            ? [StartMenuFolder, Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)]
            : new[] { StartMenuFolder };
        var paths = folders.Select(folder => Path.Combine(folder, FileName(target))).ToList();
        foreach (var path in paths)
        {
            _ = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            Save(path, target, config, icon);
        }

        return new CreatedShortcut(target, paths, icon is not null);
    }

    public static void Record(IEnumerable<string> paths)
    {
        using var key = Registry.CurrentUser.CreateSubKey(KeyPath);
        key.SetValue(CreatedValueName, paths.ToArray(), RegistryValueKind.MultiString);
    }

    public static void RemoveRecorded()
    {
        using (var key = Registry.CurrentUser.OpenSubKey(KeyPath, writable: true))
        {
            foreach (var path in key?.GetValue(CreatedValueName) as string[] ?? [])
            {
                File.Delete(path);
            }

            key?.DeleteValue(CreatedValueName, throwOnMissingValue: false);
        }

        DeleteFolderIfEmpty(StartMenuFolder);
        if (Directory.Exists(IconFolder))
        {
            foreach (var icon in Directory.EnumerateFiles(IconFolder, "S-1-*.ico"))
            {
                File.Delete(icon);
            }

            DeleteFolderIfEmpty(IconFolder);
            DeleteFolderIfEmpty(Path.GetDirectoryName(IconFolder)!);
        }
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

    private static void Save(string path, Account target, HopConfig config, string? icon)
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
