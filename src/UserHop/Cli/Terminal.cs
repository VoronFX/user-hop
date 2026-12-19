using System.Runtime.InteropServices;

namespace UserHop;

internal static partial class Terminal
{
    private const int StdInputHandle = -10;
    private const int StdOutputHandle = -11;
    private const int StdErrorHandle = -12;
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

            // FreeConsole closes the console's handles but leaves their values as the standard handles. Windows
            // reuses those values for other objects, which Process.Start would then pass to the child, or fail on.
            // Standard handles redirected to a file or pipe stay.
            ReadOnlySpan<int> standardHandles = [StdInputHandle, StdOutputHandle, StdErrorHandle];
            Span<bool> wasConsole = stackalloc bool[standardHandles.Length];
            for (var i = 0; i < standardHandles.Length; i++)
            {
                wasConsole[i] = GetConsoleMode(GetStdHandle(standardHandles[i]), out _);
            }

            _ = FreeConsole();
            for (var i = 0; i < standardHandles.Length; i++)
            {
                if (wasConsole[i])
                {
                    _ = SetStdHandle(standardHandles[i], 0);
                }
            }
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
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetStdHandle(int handle, nint value);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetConsoleMode(nint handle, out uint mode);

    [LibraryImport("kernel32.dll")]
    private static partial uint GetFileType(nint file);
}
