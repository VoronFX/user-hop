using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Text;

namespace UserHop;

internal enum HelperRequestKind : byte
{
    Prompt = 1,
    Information = 2,
    Error = 3,
}

// Prompt: First is the message and Second the user name. Information and Error: First is the
// instruction and Second the content.
internal sealed record HelperRequest(HelperRequestKind Kind, string First, string Second, int PreviousError = 0);

// The private exchange between a worker running as SYSTEM and the helper it starts in the caller's
// session, over the helper's standard input and output, little-endian:
//   request  = kind:1, previousError:4, firstChars:4, first:UTF-16, secondChars:4, second:UTF-16
//   response = passwordChars:4 (-1 when cancelled), password:UTF-16
internal static class HelperFrames
{
    public const int MaxRequestLength = 64 * 1024;
    public const int MaxPasswordLength = 512;
    public const int MaxResponseLength = 4 + (MaxPasswordLength * sizeof(char));

    public static byte[] Encode(HelperRequest request)
    {
        var first = Encoding.Unicode.GetBytes(request.First);
        var second = Encoding.Unicode.GetBytes(request.Second);
        var frame = new byte[1 + 4 + 4 + first.Length + 4 + second.Length];
        frame[0] = (byte)request.Kind;
        BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(1), request.PreviousError);
        BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(5), request.First.Length);
        first.CopyTo(frame, 9);
        var offset = 9 + first.Length;
        BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(offset), request.Second.Length);
        second.CopyTo(frame, offset + 4);
        return frame;
    }

    public static bool TryDecode(ReadOnlySpan<byte> frame, [NotNullWhen(true)] out HelperRequest? request)
    {
        request = null;
        if (frame.Length is < 13 or > MaxRequestLength || !Enum.IsDefined((HelperRequestKind)frame[0]))
        {
            return false;
        }

        var previousError = BinaryPrimitives.ReadInt32LittleEndian(frame[1..]);
        var rest = frame[5..];
        if (!TryReadString(ref rest, out var first) || !TryReadString(ref rest, out var second) || !rest.IsEmpty)
        {
            return false;
        }

        request = new HelperRequest((HelperRequestKind)frame[0], first, second, previousError);
        return true;
    }

    // The returned frame contains the password; the caller must clear it after writing it.
    public static byte[] EncodePassword(SecretBuffer? password)
    {
        if (password is null)
        {
            var cancelled = new byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(cancelled, -1);
            return cancelled;
        }

        ArgumentOutOfRangeException.ThrowIfGreaterThan(password.Length, MaxPasswordLength);
        var bytes = MemoryMarshal.AsBytes(password.Chars);
        var frame = new byte[4 + bytes.Length];
        BinaryPrimitives.WriteInt32LittleEndian(frame, password.Length);
        bytes.CopyTo(frame.AsSpan(4));
        return frame;
    }

    // Returns true with a null password when the user cancelled.
    public static bool TryDecodePassword(ReadOnlySpan<byte> frame, out SecretBuffer? password)
    {
        password = null;
        if (frame.Length < 4)
        {
            return false;
        }

        var length = BinaryPrimitives.ReadInt32LittleEndian(frame);
        if (length == -1)
        {
            return frame.Length == 4;
        }

        if (length is < 0 or > MaxPasswordLength || frame.Length != 4 + (length * sizeof(char)))
        {
            return false;
        }

        var secret = new SecretBuffer(length);
        frame[4..].CopyTo(MemoryMarshal.AsBytes(secret.Chars));
        if (secret.Chars.Contains('\0'))
        {
            secret.Dispose();
            return false;
        }

        password = secret;
        return true;
    }

    private static bool TryReadString(ref ReadOnlySpan<byte> data, out string value)
    {
        value = string.Empty;
        if (data.Length < 4)
        {
            return false;
        }

        var chars = BinaryPrimitives.ReadInt32LittleEndian(data);
        if (chars < 0 || (long)chars * sizeof(char) > data.Length - 4)
        {
            return false;
        }

        value = Encoding.Unicode.GetString(data.Slice(4, chars * sizeof(char)));
        data = data[(4 + (chars * sizeof(char)))..];
        return true;
    }
}
