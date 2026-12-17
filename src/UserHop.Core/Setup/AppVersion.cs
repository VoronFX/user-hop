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
        : ThreeParts(thisCopy).CompareTo(ThreeParts(installed)) switch
        {
            > 0 => InstallKind.Upgrade,
            0 => InstallKind.Reinstall,
            _ => InstallKind.Downgrade,
        };

    // The assembly version has four parts; the Settings entry records three.
    private static Version ThreeParts(Version version) => new(version.Major, version.Minor, Math.Max(version.Build, 0));
}
