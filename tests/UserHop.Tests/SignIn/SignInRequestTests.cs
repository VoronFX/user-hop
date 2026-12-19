using System.Buffers.Binary;
using System.Security.Principal;
using System.Text;

namespace UserHop.Tests;

public sealed class SignInRequestTests
{
    private static readonly Account s_account = new(new SecurityIdentifier("S-1-5-21-1-2-3-1001"), "PC", "Bob");

    [Fact]
    public void WritesTheLayoutTheProviderReads()
    {
        var request = new byte[SignInRequest.Size(s_account, 5)];

        SignInRequest.Write(request, s_account, "s3crë");

        Assert.Equal(0x31534855u, BinaryPrimitives.ReadUInt32LittleEndian(request));
        Assert.Equal([2, 3, 5, 0], [
            BinaryPrimitives.ReadUInt16LittleEndian(request.AsSpan(4)),
            BinaryPrimitives.ReadUInt16LittleEndian(request.AsSpan(6)),
            BinaryPrimitives.ReadUInt16LittleEndian(request.AsSpan(8)),
            BinaryPrimitives.ReadUInt16LittleEndian(request.AsSpan(10))]);
        Assert.Equal("PCBobs3crë", Encoding.Unicode.GetString(request.AsSpan(12)));
    }

    [Theory]
    [InlineData("PC", "Bob", 1, true)]
    [InlineData("PC", "Bob", 512, true)]
    [InlineData("PC", "Bob", 513, false)]
    [InlineData("PC", "Bob", 0, false)]
    [InlineData("PC", "", 1, false)]
    public void FitsOnlyWhatTheProviderAccepts(string domain, string name, int passwordLength, bool fits) =>
        Assert.Equal(fits, SignInRequest.Fits(s_account with { Domain = domain, Name = name }, passwordLength));
}
