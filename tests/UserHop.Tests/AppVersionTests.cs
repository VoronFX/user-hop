namespace UserHop.Tests;

public sealed class AppVersionTests
{
    [Theory]
    [InlineData("1.2.0", false, null, InstallKind.Fresh)]
    [InlineData("1.2.0", true, null, InstallKind.Upgrade)]
    [InlineData("1.2.0", true, "1.1.9", InstallKind.Upgrade)]
    [InlineData("1.2.0", true, "1.2.0", InstallKind.Reinstall)]
    [InlineData("1.2.0", true, "1.10.0", InstallKind.Downgrade)]
    internal void ClassifiesAnInstallAgainstTheInstalledVersion(string thisCopy, bool isInstalled, string? installed, InstallKind expected) =>
        Assert.Equal(expected, AppVersion.Classify(Version.Parse(thisCopy), isInstalled, installed is null ? null : Version.Parse(installed)));
}
