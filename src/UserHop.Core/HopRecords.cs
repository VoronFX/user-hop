using System.Security.Principal;
using Microsoft.Win32;

namespace UserHop;

internal enum HookKind
{
    PreHop,
    PostHop,
}

// The caller's own list of hops, in HKCU: one subkey per target, holding that hop's hotkey and hooks.
// Hooks that run for every hop are values on the parent key. Nothing here is secret; the passwords
// live in the admin-only store.
internal static class HopRecords
{
    private const string RootPath = @"Software\UserHop";
    private const string HopsPath = RootPath + @"\Hops";
    private const string HotkeyValueName = "Hotkey";

    public static IReadOnlyList<SecurityIdentifier> List()
    {
        MigrateFromShortcuts();
        using var key = Registry.CurrentUser.OpenSubKey(HopsPath);
        return [.. (key?.GetSubKeyNames() ?? []).Select(name => SidText.TryParse(name, out var sid) ? sid : null).OfType<SecurityIdentifier>()];
    }

    public static bool Contains(SecurityIdentifier target) => List().Contains(target);

    // The targets that still exist, by name.
    public static IReadOnlyList<Account> ListAccounts() =>
        [.. List().Select(Account.TryFromSid).OfType<Account>().OrderBy(account => account.Name, StringComparer.OrdinalIgnoreCase)];

    public static void Add(SecurityIdentifier target)
    {
        MigrateFromShortcuts();
        Registry.CurrentUser.CreateSubKey(HopPath(target)).Dispose();
    }

    public static void Remove(SecurityIdentifier target) =>
        Registry.CurrentUser.DeleteSubKeyTree(HopPath(target), throwOnMissingSubKey: false);

    public static Hotkey? GetHotkey(SecurityIdentifier target) =>
        Read(HopPath(target), HotkeyValueName) is { } text && Hotkey.TryParse(text, out var hotkey) ? hotkey : null;

    public static void SetHotkey(SecurityIdentifier target, Hotkey? hotkey) =>
        Write(HopPath(target), HotkeyValueName, hotkey?.ToString());

    // A null target means the hooks that run for every hop.
    public static string? GetHook(SecurityIdentifier? target, HookKind kind) =>
        Read(target is null ? RootPath : HopPath(target), kind.ToString());

    public static void SetHook(SecurityIdentifier? target, HookKind kind, string? command) =>
        Write(target is null ? RootPath : HopPath(target), kind.ToString(), command);

    private static string HopPath(SecurityIdentifier target) => $@"{HopsPath}\{target.Value}";

    private static string? Read(string path, string name)
    {
        using var key = Registry.CurrentUser.OpenSubKey(path);
        return key?.GetValue(name) as string is { Length: > 0 } value ? value : null;
    }

    private static void Write(string path, string name, string? value)
    {
        using var key = Registry.CurrentUser.CreateSubKey(path);
        if (value is null)
        {
            key.DeleteValue(name, throwOnMissingValue: false);
        }
        else
        {
            key.SetValue(name, value);
        }
    }

    // Hops set up before this record existed are known only by their shortcuts.
    private static void MigrateFromShortcuts()
    {
        using var existing = Registry.CurrentUser.OpenSubKey(HopsPath);
        if (existing is not null)
        {
            return;
        }

        using var hops = Registry.CurrentUser.CreateSubKey(HopsPath);
        foreach (var shortcut in Shortcuts.List())
        {
            if (Shortcuts.TargetNameFromFileName(shortcut) is { } name)
            {
                try
                {
                    hops.CreateSubKey(Account.Resolve(name).Sid.Value).Dispose();
                }
                catch (UserHopException)
                {
                    // The account was deleted or renamed; its shortcut no longer works either.
                }
            }
        }
    }
}
