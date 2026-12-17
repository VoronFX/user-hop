using static UserHop.Native.NativeMethods;

namespace UserHop;

// What a click on the "UserHop" shortcut does: hop to the only target, or ask which one.
internal static class Picker
{
    public static void Run()
    {
        // Groups the picker dialog with the pinned "UserHop" icon on the taskbar.
        _ = SetCurrentProcessExplicitAppUserModelID(JumpList.AppUserModelId);

        var targets = HopRecords.ListAccounts();
        if (targets.Count == 0)
        {
            Dialogs.Information("No hops set up yet", "In a terminal, run: userhop add <user>");
            return;
        }

        var choice = targets.Count == 1 ? 0 : Dialogs.Choose("Switch to", [.. targets.Select(target => target.Name)]);
        if (choice is { } index)
        {
            _ = Launcher.Request(WorkerOperation.Hop, targets[index].Sid.Value);
        }
    }
}
