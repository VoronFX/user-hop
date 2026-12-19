namespace UserHop.Tests;

public sealed class UpdateCheckTests
{
    [Theory]
    [InlineData("""{"url":"x","tag_name":"v1.2.3","assets":[{"name":"a"}]}""", "1.2.3")]
    [InlineData("""{"assets":[{"tag_name":"v9.9.9"}],"tag_name":"v0.10.0"}""", "0.10.0")]
    [InlineData("""{"tag_name":"v1.2.3-beta"}""", null)]
    [InlineData("""{"tag_name":"1.2.3"}""", null)]
    [InlineData("""{"tag_name":"v99999999999.0.0"}""", null)]
    [InlineData("""{"tag_name":"v\u0661.0.0"}""", null)]
    [InlineData("""{"tag_name":"v1.2.3\n"}""", null)]
    [InlineData("""{"message":"Not Found"}""", null)]
    [InlineData("""[{"tag_name":"v1.2.3"}]""", null)]
    [InlineData("""{"tag_name":""", null)]
    internal void ReadsTheVersionFromTheLatestReleaseTag(string json, string? expected) =>
        Assert.Equal(expected is null ? null : Version.Parse(expected), UpdateCheck.ParseLatestVersion(System.Text.Encoding.UTF8.GetBytes(json)));
}
