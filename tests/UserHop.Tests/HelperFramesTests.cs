using System.Buffers.Binary;
using System.Text;

namespace UserHop.Tests;

public sealed class HelperFramesTests
{
    [Theory]
    [InlineData((byte)HelperRequestKind.Prompt, "Enter the password of bob.", @"PC\bob", 1326)]
    [InlineData((byte)HelperRequestKind.Information, "Password saved", "You can now switch to bob.", 0)]
    [InlineData((byte)HelperRequestKind.Error, "UserHop couldn't switch users", "", 0)]
    public void RoundTripsRequests(byte kind, string first, string second, int previousError)
    {
        var request = new HelperRequest((HelperRequestKind)kind, first, second, previousError);

        Assert.True(HelperFrames.TryDecode(HelperFrames.Encode(request), out var decoded));
        Assert.Equal(request, decoded);
    }

    [Theory]
    [MemberData(nameof(MalformedRequests))]
    public void RejectsMalformedRequests(byte[] frame) =>
        Assert.False(HelperFrames.TryDecode(frame, out _));

    public static TheoryData<byte[]> MalformedRequests()
    {
        var valid = HelperFrames.Encode(new HelperRequest(HelperRequestKind.Prompt, "message", "user"));
        var unknownKind = (byte[])valid.Clone();
        unknownKind[0] = 9;
        var negativeLength = (byte[])valid.Clone();
        BinaryPrimitives.WriteInt32LittleEndian(negativeLength.AsSpan(5), -1);
        byte[] trailingByte = [.. valid, 0];
        var overlongString = (byte[])valid.Clone();
        BinaryPrimitives.WriteInt32LittleEndian(overlongString.AsSpan(5), 1000);
        return new TheoryData<byte[]>
        {
            Array.Empty<byte>(),
            valid[..^1],
            trailingByte,
            unknownKind,
            negativeLength,
            overlongString,
            new byte[HelperFrames.MaxRequestLength + 1],
        };
    }

    [Fact]
    public void RoundTripsAPassword()
    {
        using var password = new SecretBuffer(5);
        "pä55w".CopyTo(password.Chars);

        Assert.True(HelperFrames.TryDecodePassword(HelperFrames.EncodePassword(password), out var decoded));

        using (decoded)
        {
            Assert.Equal("pä55w", new string(decoded!.Chars));
        }
    }

    [Fact]
    public void RoundTripsACancelledPrompt()
    {
        Assert.True(HelperFrames.TryDecodePassword(HelperFrames.EncodePassword(null), out var decoded));
        Assert.Null(decoded);
    }

    [Theory]
    [MemberData(nameof(MalformedPasswords))]
    public void RejectsMalformedPasswords(byte[] frame) =>
        Assert.False(HelperFrames.TryDecodePassword(frame, out _));

    public static TheoryData<byte[]> MalformedPasswords() => new()
    {
        Array.Empty<byte>(),
        Password(-2, string.Empty),
        Password(-1, "a"),
        Password(2, "a"),
        Password(1, "ab"),
        Password(3, "a\0b"),
        Password(HelperFrames.MaxPasswordLength + 1, new string('a', HelperFrames.MaxPasswordLength + 1)),
    };

    private static byte[] Password(int declaredLength, string value)
    {
        var text = Encoding.Unicode.GetBytes(value);
        var frame = new byte[4 + text.Length];
        BinaryPrimitives.WriteInt32LittleEndian(frame, declaredLength);
        text.CopyTo(frame, 4);
        return frame;
    }
}
