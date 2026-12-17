using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Text;

namespace UserHop;

internal abstract record HelperRequest;

// Shows the Windows credential prompt for the user name; the answer is the password.
internal sealed record PasswordRequest(string Message, string UserName, int PreviousError) : HelperRequest;

internal sealed record MessageRequest(bool IsError, string Instruction, string Content) : HelperRequest;

// The private exchange between a worker running as SYSTEM and the helper it starts in the caller's
// session, over the helper's standard input and output, little-endian:
//   request  = kind:1, previousError:4, firstChars:4, first:UTF-16, secondChars:4, second:UTF-16
//              prompt (1): previousError, message, user name; information (2) or error (3): 0, instruction, content
//   response = passwordChars:4 (-1 when cancelled), password:UTF-16
internal static class HelperFrames
{
    public const int MaxRequestLength = 64 * 1024;
    public const int MaxResponseLength = 4 + (Credentials.MaxPasswordLength * sizeof(char));

    private enum Kind : byte
    {
        Prompt = 1,
        Information = 2,
        Error = 3,
    }

    public static byte[] Encode(HelperRequest request)
    {
        var (kind, previousError, firstText, secondText) = request switch
        {
            PasswordRequest prompt => (Kind.Prompt, prompt.PreviousError, prompt.Message, prompt.UserName),
            MessageRequest message => (message.IsError ? Kind.Error : Kind.Information, 0, message.Instruction, message.Content),
            _ => throw new ArgumentOutOfRangeException(nameof(request)),
        };
        var first = Encoding.Unicode.GetBytes(firstText);
        var second = Encoding.Unicode.GetBytes(secondText);
        var frame = new byte[1 + 4 + 4 + first.Length + 4 + second.Length];
        frame[0] = (byte)kind;
        BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(1), previousError);
        BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(5), firstText.Length);
        first.CopyTo(frame, 9);
        var offset = 9 + first.Length;
        BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(offset), secondText.Length);
        second.CopyTo(frame, offset + 4);
        return frame;
    }

    public static bool TryDecode(ReadOnlySpan<byte> frame, [NotNullWhen(true)] out HelperRequest? request)
    {
        request = null;
        if (frame.Length is < 13 or > MaxRequestLength || !Enum.IsDefined((Kind)frame[0]))
        {
            return false;
        }

        var previousError = BinaryPrimitives.ReadInt32LittleEndian(frame[1..]);
        var rest = frame[5..];
        if (!TryReadString(ref rest, out var first) || !TryReadString(ref rest, out var second) || !rest.IsEmpty)
        {
            return false;
        }

        request = (Kind)frame[0] switch
        {
            Kind.Prompt => new PasswordRequest(first, second, previousError),
            var kind => new MessageRequest(kind == Kind.Error, first, second),
        };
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

        ArgumentOutOfRangeException.ThrowIfGreaterThan(password.Length, Credentials.MaxPasswordLength);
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

        if (length is < 0 or > Credentials.MaxPasswordLength || frame.Length != 4 + (length * sizeof(char)))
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
