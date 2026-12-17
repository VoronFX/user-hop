namespace UserHop.Tests;

public sealed class HotkeyTests
{
    [Theory]
    [InlineData("Ctrl+Alt+1", 0x0631, "Ctrl+Alt+1")]
    [InlineData("ctrl + shift + h", 0x0348, "Ctrl+Shift+H")]
    [InlineData("Alt+F5", 0x0474, "Alt+F5")]
    [InlineData("Control+Alt+Shift+F24", 0x0787, "Ctrl+Alt+Shift+F24")]
    public void ParsesIntoShellLinkFormatAndNormalizesTheText(string text, int expected, string normalized)
    {
        Assert.True(Hotkey.TryParse(text, out var hotkey));
        Assert.Equal(expected, hotkey.Value.Value);
        Assert.Equal(normalized, hotkey.Value.ToString());
    }

    [Theory]
    [InlineData("")]
    [InlineData("H")]
    [InlineData("Shift+H")]
    [InlineData("Ctrl+")]
    [InlineData("Ctrl+Ctrl+H")]
    [InlineData("Win+H")]
    [InlineData("Ctrl+Alt+Del")]
    [InlineData("Ctrl+Alt+F0")]
    [InlineData("Ctrl+Alt+F25")]
    [InlineData("Ctrl+Alt+F05")]
    [InlineData("Ctrl+Alt+é")]
    public void RejectsHotkeysWindowsWouldIgnoreOrThatAreMalformed(string text) =>
        Assert.False(Hotkey.TryParse(text, out _));
}
