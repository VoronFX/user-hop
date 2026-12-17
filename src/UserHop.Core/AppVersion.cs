namespace UserHop;

internal enum InstallKind
{
    Fresh,
    Upgrade,
    Reinstall,
    Downgrade,
}

internal static class AppVersion
{
    // From <Version> in Directory.Build.props.
    public static Version Current { get; } = typeof(AppVersion).Assembly.GetName().Version!;

    public static string Text => Format(Current);

    public static string Format(Version version) => version.ToString(3);

    // An installation without a recorded version predates versioning, so any copy is newer.
    public static InstallKind Classify(Version thisCopy, bool isInstalled, Version? installed) =>
        !isInstalled ? InstallKind.Fresh
        : installed is null ? InstallKind.Upgrade
        : thisCopy.CompareTo(installed) switch
        {
            > 0 => InstallKind.Upgrade,
            0 => InstallKind.Reinstall,
            _ => InstallKind.Downgrade,
        };
}
