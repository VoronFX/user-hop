namespace UserHop.Tests;

public sealed class PathVariableTests
{
    private const string Directory = @"C:\Program Files\UserHop";

    [Theory]
    [InlineData(@"%SystemRoot%\system32;C:\Tools", @"%SystemRoot%\system32;C:\Tools;C:\Program Files\UserHop")]
    [InlineData(@"C:\Tools;", @"C:\Tools;C:\Program Files\UserHop")]
    [InlineData("", @"C:\Program Files\UserHop")]
    [InlineData(@"C:\Tools;c:\program files\userhop\;C:\Other", @"C:\Tools;c:\program files\userhop\;C:\Other")]
    public void AddsTheDirectoryOnceAndKeepsOtherEntriesUnexpanded(string path, string expected) =>
        Assert.Equal(expected, PathVariable.WithEntry(path, Directory));

    [Theory]
    [InlineData(@"%SystemRoot%\system32;C:\Program Files\UserHop;C:\Tools", @"%SystemRoot%\system32;C:\Tools")]
    [InlineData(@"C:\Tools;c:\program files\userhop\", @"C:\Tools")]
    [InlineData(@"C:\Tools;C:\Program Files\UserHop2", @"C:\Tools;C:\Program Files\UserHop2")]
    public void RemovesOnlyThatDirectory(string path, string expected) =>
        Assert.Equal(expected, PathVariable.WithoutEntry(path, Directory));
}
