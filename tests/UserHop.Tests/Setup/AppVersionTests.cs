namespace UserHop.Tests;

public sealed class AppVersionTests
{
    [Theory]
    [InlineData("1.2.0", null, InstallKind.Fresh)]
    [InlineData("1.2.0", "1.1.9", InstallKind.Upgrade)]
    [InlineData("1.2.0", "1.2.0", InstallKind.Reinstall)]
    [InlineData("1.2.0", "1.10.0", InstallKind.Downgrade)]
    internal void ClassifiesAnInstallAgainstTheInstalledVersion(string thisCopy, string? installed, InstallKind expected) =>
        Assert.Equal(expected, AppVersion.Classify(Version.Parse(thisCopy), installed is null ? null : Version.Parse(installed)));

    [Fact]
    internal void TreatsTheRecordedVersionOfThisCopyAsAReinstall() =>
        Assert.Equal(InstallKind.Reinstall, AppVersion.Classify(AppVersion.Current, Version.Parse(AppVersion.Text)));
}
