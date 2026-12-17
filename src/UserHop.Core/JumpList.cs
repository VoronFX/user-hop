using System.Runtime.InteropServices;
using UserHop.Native;

namespace UserHop;

// The right-click menu of the pinned "UserHop" shortcut: one "Switch to" task per hop. Rebuilt
// whenever hops are added or removed; with no hops left, the list and the shortcut are removed.
internal static class JumpList
{
    public const string AppUserModelId = "UserHop.App";

    public static void Update(HopConfig config)
    {
        var targets = HopRecords.ListAccounts();
        if (targets.Count == 0)
        {
            Delete();
            Shortcuts.RemoveAppShortcut();
            return;
        }

        Shortcuts.EnsureAppShortcut(config);
        var list = ComObjects.Create<ICustomDestinationList>(ShellIds.DestinationListClass, ShellIds.CustomDestinationList);
        list.SetAppID(AppUserModelId);
        list.BeginList(out _, ShellIds.ObjectArray, out var removed);
        if (removed != 0)
        {
            _ = Marshal.Release(removed);
        }

        var tasks = ComObjects.Create<IObjectCollection>(ShellIds.EnumerableObjectCollectionClass, ShellIds.ObjectCollection);
        foreach (var target in targets)
        {
            tasks.AddObject(Shortcuts.CreateHopLink(target, config));
        }

        list.AddUserTasks(tasks);
        list.CommitList();
    }

    public static void Delete()
    {
        try
        {
            ComObjects.Create<ICustomDestinationList>(ShellIds.DestinationListClass, ShellIds.CustomDestinationList).DeleteList(AppUserModelId);
        }
        catch (COMException)
        {
            // There was no list to delete.
        }
    }
}
