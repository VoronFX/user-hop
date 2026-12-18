using System.Runtime.InteropServices;

namespace UserHop;

internal static partial class Terminal
{
    private const int StdOutputHandle = -11;
    private const uint FileTypeDisk = 1;
    private const uint FileTypePipe = 3;

    // Whether a terminal, or a program reading the output, shows what this run prints. Windows before
    // 11 24H2 gives UserHop.exe a console of its own when it isn't started from a terminal; nobody reads
    // that one, so it's closed at once.
    public static unsafe bool Attach()
    {
        if (GetConsoleWindow() != 0)
        {
            var processes = stackalloc uint[2];
            if (GetConsoleProcessList(processes, 2) != 1)
            {
                return true;
            }

            _ = FreeConsole();
        }

        return GetFileType(GetStdHandle(StdOutputHandle)) is FileTypeDisk or FileTypePipe;
    }

    [LibraryImport("kernel32.dll")]
    private static partial nint GetConsoleWindow();

    [LibraryImport("kernel32.dll")]
    private static unsafe partial uint GetConsoleProcessList(uint* processList, uint count);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool FreeConsole();

    [LibraryImport("kernel32.dll")]
    private static partial nint GetStdHandle(int handle);

    [LibraryImport("kernel32.dll")]
    private static partial uint GetFileType(nint file);
}
