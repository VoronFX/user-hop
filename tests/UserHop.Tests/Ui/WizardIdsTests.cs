namespace UserHop.Tests;

public sealed class WizardIdsTests
{
    [Fact]
    public void GivesEachPageIdsNoEarlierPageUsed()
    {
        var ids = new WizardIds();
        ids.StartPage(buttons: 2, options: 1);
        var firstPage = (Button: ids.FirstButton, Option: ids.FirstOption);

        ids.StartPage(buttons: 2, options: 1);

        Assert.Equal(-1, ids.ButtonIndex(firstPage.Button));
        Assert.Equal(-1, ids.OptionIndex(firstPage.Option));
        Assert.Equal(0, ids.ButtonIndex(ids.FirstButton));
        Assert.Equal(1, ids.ButtonIndex(ids.FirstButton + 1));
        Assert.Equal(0, ids.OptionIndex(ids.FirstOption));
    }

    [Fact]
    public void KeepsPageIdsApartFromCommonButtons()
    {
        var ids = new WizardIds();
        ids.StartPage(buttons: 1, options: 0);

        Assert.True(WizardIds.IsCommonButton(2));
        Assert.False(WizardIds.IsCommonButton(ids.FirstButton));
    }
}
