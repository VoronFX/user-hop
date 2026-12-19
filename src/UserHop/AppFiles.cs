namespace UserHop;

internal static class AppFiles
{
    // The release build carries UserHopW.exe, the same program built as a windowed app, and the automatic
    // sign-in DLL, compressed.
    private const string EmbeddedWindowedCopy = "UserHopW.exe.deflate";
    private const string EmbeddedSignInProvider = "UserHopSignIn.dll.deflate";

    // What to start where no terminal shows output, such as through the administrator prompt: from the
    // installed copy, the windowed copy where install added one, so Windows opens no console. Never a
    // UserHopW.exe next to a downloaded copy: anything that can add files to Downloads could have put it there.
    public static string WindowlessPath
    {
        get
        {
            var running = Environment.ProcessPath!;
            return HopConfig.Load() is { } config && Installer.SamePath(Path.GetDirectoryName(running)!, config.InstallDirectory)
                ? config.WorkerPath
                : running;
        }
    }

    public static InstallSource InstallSource
    {
        get
        {
#if WINDOWED_COPY
            var signInProvider = Path.Combine(AppContext.BaseDirectory, AutoSignIn.ProviderFileName);
            return new(
                Path.Combine(AppContext.BaseDirectory, HopConfig.ProgramFileName),
                () => File.OpenRead(Environment.ProcessPath!),
                File.Exists(signInProvider) ? () => File.OpenRead(signInProvider) : null);
#else
            return new(Environment.ProcessPath!, OpenEmbedded(EmbeddedWindowedCopy), OpenEmbedded(EmbeddedSignInProvider));
#endif
        }
    }

#if !WINDOWED_COPY
    private static Func<Stream>? OpenEmbedded(string name)
    {
        var assembly = typeof(AppFiles).Assembly;
        return assembly.GetManifestResourceInfo(name) is null
            ? null
            : () => new System.IO.Compression.DeflateStream(assembly.GetManifestResourceStream(name)!, System.IO.Compression.CompressionMode.Decompress);
    }
#endif
}
