using static UserHop.Native.NativeMethods;

namespace UserHop;

internal static class ProcessHardening
{
    // Stops DLLs from being loaded from the app or current directory, including DLLs that Windows
    // components load on UserHop's behalf.
    public static void Apply() => _ = SetDefaultDllDirectories(LoadLibrarySearchSystem32);
}
