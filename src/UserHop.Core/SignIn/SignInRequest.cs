using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace UserHop;

// What the worker sends UserHopSignIn.dll, the format SignIn.cpp reads: a header, then the domain, user name
// and password in UTF-16 without terminators. Lengths are in UTF-16 code units, and each has a limit there.
// The provider answers a request it accepts with one byte, Accepted.
internal static class SignInRequest
{
    public const uint Magic = 0x31534855; // "UHS1"
    public const byte Accepted = 1;
    public const int HeaderSize = 12;
    public const int MaxDomainLength = 255;
    public const int MaxUserLength = 256;
    public const int MaxPasswordLength = 512;

    public static bool Fits(Account account, int passwordLength) =>
        account.Domain.Length is > 0 and <= MaxDomainLength
        && account.Name.Length is > 0 and <= MaxUserLength
        && passwordLength is > 0 and <= MaxPasswordLength;

    public static int Size(Account account, int passwordLength) =>
        HeaderSize + ((account.Domain.Length + account.Name.Length + passwordLength) * sizeof(char));

    public static void Write(Span<byte> destination, Account account, ReadOnlySpan<char> password)
    {
        if (!Fits(account, password.Length) || destination.Length != Size(account, password.Length))
        {
            throw new ArgumentException("The sign-in request doesn't fit.", nameof(destination));
        }

        BinaryPrimitives.WriteUInt32LittleEndian(destination, Magic);
        BinaryPrimitives.WriteUInt16LittleEndian(destination[4..], (ushort)account.Domain.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(destination[6..], (ushort)account.Name.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(destination[8..], (ushort)password.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(destination[10..], 0);
        var rest = Append(destination[HeaderSize..], account.Domain);
        rest = Append(rest, account.Name);
        _ = Append(rest, password);
    }

    private static Span<byte> Append(Span<byte> destination, ReadOnlySpan<char> text)
    {
        MemoryMarshal.AsBytes(text).CopyTo(destination);
        return destination[(text.Length * sizeof(char))..];
    }
}
