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

    // Shortcut Properties can set keys outside what TryParse accepts. Names come from the keyboard
    // layout, so only the navigation-vs-number-pad distinction is checked.
    [Theory]
    [InlineData(0x0E24)]
    [InlineData(0x0624)]
    public void NamesHomeAsANavigationKeyWithOrWithoutTheExtendedFlag(int value)
    {
        var navigation = new Hotkey((ushort)value).ToString();
        var numberPad = new Hotkey(0x0667).ToString();

        Assert.StartsWith("Ctrl+Alt+", navigation, StringComparison.Ordinal);
        Assert.DoesNotContain("0x", navigation, StringComparison.Ordinal);
        Assert.NotEqual(numberPad, navigation);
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
