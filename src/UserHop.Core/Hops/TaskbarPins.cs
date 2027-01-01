using System.Runtime.InteropServices;
using UserHop.Native;
using static UserHop.Native.ShellMethods;

namespace UserHop;

// UserHop's shortcuts pinned to the taskbar. Windows pins a copy, which stays when the shortcut is deleted, so it's
// unpinned first.
internal static class TaskbarPins
{
    // Does nothing if the shortcut isn't pinned. Windows 11 unpins through the account's Explorer, so there the pin
    // of an account that isn't signed in stays.
    public static void Remove(string shortcut)
    {
        if (!File.Exists(shortcut) || SHCreateItemFromParsingName(shortcut, 0, ShellIds.ShellItem, out var item) < 0)
        {
            return;
        }

        try
        {
            _ = ComObjects.Create<IStartMenuPinnedList>(ShellIds.StartMenuPinClass, ShellIds.StartMenuPinnedList).RemoveFromList(item);
        }
        catch (COMException)
        {
            // A dead pin mustn't keep the hop from being removed.
        }
        finally
        {
            _ = Marshal.Release(item);
        }
    }
}
