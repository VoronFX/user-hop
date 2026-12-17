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

    public static InstallKind Classify(Version thisCopy, Version? installed) =>
        installed is null ? InstallKind.Fresh
        : thisCopy.CompareTo(installed) switch
        {
            > 0 => InstallKind.Upgrade,
            0 => InstallKind.Reinstall,
            _ => InstallKind.Downgrade,
        };
}
