using System.Runtime.InteropServices;

namespace UserHop.Native;

internal static unsafe partial class WinHttpMethods
{
    public const uint AccessTypeAutomaticProxy = 4;
    public const uint FlagSecure = 0x00800000;
    public const uint QueryStatusCode = 19;
    public const uint QueryFlagNumber = 0x20000000;

    [LibraryImport("winhttp.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    public static partial nint WinHttpOpen(string userAgent, uint accessType, string? proxyName, string? proxyBypass, uint flags);

    [LibraryImport("winhttp.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool WinHttpSetTimeouts(nint handle, int resolveTimeout, int connectTimeout, int sendTimeout, int receiveTimeout);

    [LibraryImport("winhttp.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    public static partial nint WinHttpConnect(nint session, string serverName, ushort serverPort, uint reserved);

    [LibraryImport("winhttp.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    public static partial nint WinHttpOpenRequest(nint connect, string verb, string objectName, string? version, string? referrer, nint acceptTypes, uint flags);

    [LibraryImport("winhttp.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool WinHttpSendRequest(nint request, string headers, int headersLength, nint optional, uint optionalLength, uint totalLength, nint context);

    [LibraryImport("winhttp.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool WinHttpReceiveResponse(nint request, nint reserved);

    [LibraryImport("winhttp.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool WinHttpQueryHeaders(nint request, uint infoLevel, nint name, void* buffer, ref uint bufferLength, nint index);

    [LibraryImport("winhttp.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool WinHttpReadData(nint request, void* buffer, uint bytesToRead, out uint bytesRead);

    [LibraryImport("winhttp.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool WinHttpCloseHandle(nint handle);
}
