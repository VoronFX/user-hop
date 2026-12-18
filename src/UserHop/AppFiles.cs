namespace UserHop;

internal static class AppFiles
{
    // The release build carries UserHopW.exe, the same program built as a windowed app, compressed.
    private const string EmbeddedWindowedCopy = "UserHopW.exe.deflate";


    // What to start where no terminal shows output, such as through the administrator prompt: the
    // windowed copy, where install put one next to this program, so Windows opens no console.
    public static string WindowlessPath
    {
        get
        {
            var copy = Path.Combine(AppContext.BaseDirectory, HopConfig.WindowedCopyFileName);
            return File.Exists(copy) ? copy : Environment.ProcessPath!;
        }
    }

    public static InstallSource InstallSource
    {
        get
        {
#if WINDOWED_COPY
            return new(Path.Combine(AppContext.BaseDirectory, HopConfig.ProgramFileName), () => File.OpenRead(Environment.ProcessPath!));
#else
            var assembly = typeof(AppFiles).Assembly;
            return new(
                Environment.ProcessPath!,
                assembly.GetManifestResourceInfo(EmbeddedWindowedCopy) is null
                    ? null
                    : () => new System.IO.Compression.DeflateStream(assembly.GetManifestResourceStream(EmbeddedWindowedCopy)!, System.IO.Compression.CompressionMode.Decompress));
#endif
        }
    }
}
