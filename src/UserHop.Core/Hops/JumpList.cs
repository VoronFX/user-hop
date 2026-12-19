using System.Runtime.InteropServices;
using System.Security.Principal;
using UserHop.Native;

namespace UserHop;

// The right-click menus of pinned UserHop shortcuts, rebuilt whenever hops are added or removed. The
// "UserHop" shortcut's lists a "Switch to" task per hop of the current account; each hop shortcut's
// lists the other hops and "Open UserHop".
internal static class JumpList
{
    public const string AppUserModelId = "UserHop.App";

    // A distinct ID per target keeps pinned hop shortcuts from merging on the taskbar.
    public static string HopAppUserModelId(SecurityIdentifier target) => $"UserHop.Hop.{target.Value}";

    public static void Update(HopConfig config)
    {
        var targets = HopRecords.ListAccounts();
        if (targets.Count == 0)
        {
            Delete(AppUserModelId);
        }
        else
        {
            Commit(AppUserModelId, [.. targets.Select(target => Shortcuts.CreateHopLink(target, config))]);
        }

        foreach (var target in targets)
        {
            List<IShellLinkW> others = [.. targets.Where(other => other.Sid != target.Sid).Select(other => Shortcuts.CreateHopLink(other, config))];
            Commit(HopAppUserModelId(target.Sid), others.Count == 0
                ? [Shortcuts.CreateOpenAppLink(config)]
                : [.. others, Shortcuts.CreateSeparator(), Shortcuts.CreateOpenAppLink(config)]);
        }

        foreach (var deleted in HopRecords.ListDeleted())
        {
            DeleteHop(deleted);
        }
    }

    public static void DeleteHop(SecurityIdentifier target) => Delete(HopAppUserModelId(target));

    // Runs before the hop records are removed, which name the hop shortcuts' lists.
    public static void DeleteAll()
    {
        Delete(AppUserModelId);
        foreach (var target in HopRecords.List())
        {
            DeleteHop(target);
        }
    }

    private static void Commit(string appUserModelId, IReadOnlyList<IShellLinkW> tasks)
    {
        var list = ComObjects.Create<ICustomDestinationList>(ShellIds.DestinationListClass, ShellIds.CustomDestinationList);
        list.SetAppID(appUserModelId);
        list.BeginList(out _, ShellIds.ObjectArray, out var removed);
        if (removed != 0)
        {
            _ = Marshal.Release(removed);
        }

        var collection = ComObjects.Create<IObjectCollection>(ShellIds.EnumerableObjectCollectionClass, ShellIds.ObjectCollection);
        foreach (var task in tasks)
        {
            collection.AddObject(task);
        }

        list.AddUserTasks(collection);
        list.CommitList();
    }

    private static void Delete(string appUserModelId)
    {
        try
        {
            ComObjects.Create<ICustomDestinationList>(ShellIds.DestinationListClass, ShellIds.CustomDestinationList).DeleteList(appUserModelId);
        }
        catch (COMException)
        {
            // There was no list to delete.
        }
    }
}
