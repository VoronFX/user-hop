namespace UserHop.Tests;

public sealed class ShortcutsTests
{
    [Theory]
    [InlineData("Switch to Bob.lnk", true)]
    [InlineData(@"Switch to ..\..\Windows\System32\kernel32.dll", false)]
    [InlineData(@"Switch to Bob\..\..\x.lnk", false)]
    [InlineData(@"C:\Windows\Switch to Bob.lnk", false)]
    [InlineData("Switch to Bob.dll", false)]
    [InlineData("kernel32.lnk", false)]
    public void AcceptsOnlyHopShortcutFileNames(string name, bool accepted) =>
        Assert.Equal(accepted, Shortcuts.IsHopShortcutFileName(name));

    [Theory]
    [InlineData("UserHop.lnk", true)]
    [InlineData("Switch to Bob.lnk", true)]
    [InlineData("Microsoft Edge.lnk", false)]
    public void RecognizesItsOwnPinsOnTheTaskbar(string name, bool own) =>
        Assert.Equal(own, Shortcuts.IsUserHopShortcutFileName(name));
}
