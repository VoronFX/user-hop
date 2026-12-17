namespace UserHop.Tests;

public sealed class InstallerTests
{
    [Theory]
    [InlineData(@"C:\Program Files\UserHop\", @"c:\program files\userhop", true)]
    [InlineData(@"C:\Program Files\UserHop", @"C:\Program Files\UserHop2", false)]
    [InlineData(@"C:\Program Files\UserHop\..\UserHop", @"C:\Program Files\UserHop", true)]
    public void ComparesInstallFolders(string first, string second, bool same) =>
        Assert.Equal(same, Installer.SamePath(first, second));
}
