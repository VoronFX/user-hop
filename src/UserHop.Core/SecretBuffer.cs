using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace UserHop;

// A password kept in pinned memory with a terminating null, so it can be passed to Win32 as a
// pointer and wiped on Dispose. Strings can't be wiped and may be copied by the GC.
internal sealed unsafe class SecretBuffer : IDisposable
{
    private readonly char[] _chars;

    public SecretBuffer(int length)
    {
        _chars = GC.AllocateArray<char>(length + 1, pinned: true);
        Length = length;
    }

    public int Length { get; private set; }

    public Span<char> Chars => _chars.AsSpan(0, Length);

    public char* Pointer => (char*)Marshal.UnsafeAddrOfPinnedArrayElement(_chars, 0);

    public void Truncate(int length)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(length, Length);
        _chars.AsSpan(length).Clear();
        Length = length;
    }

    public void Dispose() => CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(_chars.AsSpan()));
}
