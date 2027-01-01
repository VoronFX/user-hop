using System.Runtime.InteropServices;
using static UserHop.Native.NativeMethods;

namespace UserHop.Native;

// Signing an account in from SYSTEM without its password, loading its profile, and limiting its token.
internal static unsafe partial class LogonMethods
{
    public const int LogonTypeNetwork = 3;

    // MsV1_0S4ULogon
    public const int ServiceForUserLogonMessage = 12;

    // sizeof(QUOTA_LIMITS)
    public const int QuotaLimitsLength = 48;

    // LSA_STRING
    [StructLayout(LayoutKind.Sequential)]
    public struct LsaAnsiString
    {
        public ushort Length;
        public ushort MaximumLength;
        public byte* Buffer;
    }

    // MSV1_0_S4U_LOGON
    [StructLayout(LayoutKind.Sequential)]
    public struct ServiceForUserLogon
    {
        public int MessageType;
        public uint Flags;
        public LsaUnicodeString UserName;
        public LsaUnicodeString Domain;
    }

    // TOKEN_SOURCE
    [StructLayout(LayoutKind.Sequential)]
    public struct TokenSource
    {
        public const int NameLength = 8;

        public fixed byte Name[NameLength];
        public long Identifier;
    }

    [LibraryImport("secur32.dll")]
    public static partial int LsaConnectUntrusted(out nint lsa);

    [LibraryImport("secur32.dll")]
    public static partial int LsaDeregisterLogonProcess(nint lsa);

    [LibraryImport("secur32.dll")]
    public static partial int LsaLookupAuthenticationPackage(nint lsa, in LsaAnsiString packageName, out uint package);

    [LibraryImport("secur32.dll")]
    public static partial int LsaLogonUser(
        nint lsa,
        in LsaAnsiString originName,
        int logonType,
        uint package,
        void* authenticationInformation,
        uint authenticationInformationLength,
        nint localGroups,
        TokenSource* source,
        out nint profileBuffer,
        out uint profileBufferLength,
        out long logonId,
        out nint token,
        void* quotas,
        out int subStatus);

    [LibraryImport("advapi32.dll")]
    public static partial int LsaNtStatusToWinError(int status);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool AllocateLocallyUniqueId(long* identifier);

    // LUA_TOKEN
    public const uint LuaToken = 0x4;
    public const uint MaximumAllowed = 0x2000000;
    public const int SecurityImpersonation = 2;
    public const int TokenPrimary = 1;
    public const int TokenOwner = 4;
    public const int TokenDefaultDacl = 6;
    public const int TokenElevation = 20;
    public const int TokenIntegrityLevel = 25;

    // SE_GROUP_INTEGRITY
    public const uint GroupIntegrity = 0x20;

    [StructLayout(LayoutKind.Sequential)]
    public struct SidAndAttributes
    {
        public byte* Sid;
        public uint Attributes;
    }

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool CreateRestrictedToken(
        nint token, uint flags, uint disableSidCount, nint sidsToDisable, uint deletePrivilegeCount, nint privilegesToDelete, uint restrictedSidCount, nint sidsToRestrict, out nint restrictedToken);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool DuplicateTokenEx(nint token, uint access, nint attributes, int impersonationLevel, int tokenType, out nint newToken);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool SetTokenInformation(nint token, int informationClass, void* information, int length);

    // PI_NOUI
    public const int ProfileNoUi = 1;

    // PROFILEINFOW
    [StructLayout(LayoutKind.Sequential)]
    public struct ProfileInfo
    {
        public int Size;
        public int Flags;
        public char* UserName;
        public char* ProfilePath;
        public char* DefaultPath;
        public char* ServerName;
        public char* PolicyPath;
        public nint Profile;
    }

    [LibraryImport("userenv.dll", EntryPoint = "LoadUserProfileW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool LoadUserProfile(nint token, ProfileInfo* profileInfo);

    [LibraryImport("userenv.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool UnloadUserProfile(nint token, nint profile);
}
