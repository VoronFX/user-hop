using System.Runtime.InteropServices;

[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

namespace UserHop.Native;

internal static unsafe partial class NativeMethods
{
    public const int ErrorAccessDenied = 5;
    public const int ErrorLogonFailure = 1326;
    public const int ErrorCancelled = 1223;

    // Terminal services
    public const int WtsUserName = 5;
    public const int WtsDomainName = 7;
    public const int WtsConnectState = 8;
    public const int WtsSessionInfoClass = 24;

    // WTSINFOW: eight DWORDs, the station, domain and user names (32, 17 and 21 characters), then
    // ConnectTime, DisconnectTime, LastInputTime and LogonTime, each 8-byte aligned.
    public const int WtsInfoLogonTimeOffset = 200;
    public const int WtsActive = 0;
    public static readonly nint WtsCurrentServerHandle = 0;

    [StructLayout(LayoutKind.Sequential)]
    public struct WtsSessionInfo
    {
        public uint SessionId;
        public nint WinStationName;
        public int State;
    }

    [LibraryImport("wtsapi32.dll", EntryPoint = "WTSEnumerateSessionsW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool WTSEnumerateSessions(nint server, int reserved, int version, out nint sessionInfo, out int count);

    [LibraryImport("wtsapi32.dll", EntryPoint = "WTSQuerySessionInformationW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool WTSQuerySessionInformation(nint server, uint sessionId, int infoClass, out nint buffer, out uint bytesReturned);

    [LibraryImport("wtsapi32.dll")]
    public static partial void WTSFreeMemory(nint memory);

    [LibraryImport("wtsapi32.dll", EntryPoint = "WTSConnectSessionW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool WTSConnectSession(uint logonId, uint targetLogonId, char* password, [MarshalAs(UnmanagedType.Bool)] bool wait);

    [LibraryImport("wtsapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool WTSDisconnectSession(nint server, uint sessionId, [MarshalAs(UnmanagedType.Bool)] bool wait);

    [LibraryImport("kernel32.dll")]
    public static partial uint WTSGetActiveConsoleSessionId();

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool ProcessIdToSessionId(uint processId, out uint sessionId);

    // Process
    public const uint LoadLibrarySearchSystem32 = 0x800;

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool SetDefaultDllDirectories(uint directoryFlags);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool CloseHandle(nint handle);

    [LibraryImport("kernel32.dll")]
    public static partial nint LocalFree(nint memory);

    public const uint MoveFileDelayUntilReboot = 0x4;

    [LibraryImport("kernel32.dll", EntryPoint = "MoveFileExW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool MoveFileEx(string existingFileName, string? newFileName, uint flags);

    // Logon
    public const int Logon32LogonInteractive = 2;
    public const int Logon32ProviderDefault = 0;

    [LibraryImport("advapi32.dll", EntryPoint = "LogonUserW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool LogonUser(string userName, string domain, char* password, int logonType, int logonProvider, out nint token);

    // DPAPI
    public const int CryptProtectUiForbidden = 0x1;

    [StructLayout(LayoutKind.Sequential)]
    public struct DataBlob
    {
        public int Size;
        public byte* Data;
    }

    [LibraryImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool CryptProtectData(DataBlob* dataIn, char* description, DataBlob* entropy, nint reserved, nint prompt, int flags, DataBlob* dataOut);

    [LibraryImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool CryptUnprotectData(DataBlob* dataIn, nint description, DataBlob* entropy, nint reserved, nint prompt, int flags, DataBlob* dataOut);

    // Tokens
    public const int TokenElevationType = 18;
    public const int TokenElevationTypeFull = 2;

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetTokenInformation(nint token, int informationClass, out int information, int length, out int returnLength);

    // Profiles
    public const uint ProfileTypeTemporary = 0x1;

    [LibraryImport("userenv.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetProfileType(out uint type);

    // Local groups
    [LibraryImport("netapi32.dll", StringMarshalling = StringMarshalling.Utf16)]
    public static partial int NetLocalGroupGetMembers(string? serverName, string groupName, int level, out nint buffer, int preferredMaxLength, out int entriesRead, out int totalEntries, nint resumeHandle);

    [LibraryImport("netapi32.dll")]
    public static partial int NetApiBufferFree(nint buffer);

    // Event log
    public const ushort EventLogError = 1;
    public const ushort EventLogWarning = 2;
    public const ushort EventLogInformation = 4;

    [LibraryImport("advapi32.dll", EntryPoint = "RegisterEventSourceW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    public static partial nint RegisterEventSource(string? serverName, string sourceName);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool DeregisterEventSource(nint eventLog);

    [LibraryImport("advapi32.dll", EntryPoint = "ReportEventW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool ReportEvent(nint eventLog, ushort type, ushort category, uint eventId, nint userSid, ushort stringCount, uint dataSize, char** strings, nint rawData);

    // Credential UI
    public const int CredUiWinGeneric = 0x1;
    public const int CredPackGenericCredentials = 0x4;

    [StructLayout(LayoutKind.Sequential)]
    public struct CredUiInfo
    {
        public int Size;
        public nint Parent;
        public char* MessageText;
        public char* CaptionText;
        public nint Banner;
    }

    [LibraryImport("credui.dll", EntryPoint = "CredUIPromptForWindowsCredentialsW")]
    public static partial int CredUIPromptForWindowsCredentials(CredUiInfo* uiInfo, int authError, ref uint authPackage, void* inAuthBuffer, uint inAuthBufferSize, out nint outAuthBuffer, out uint outAuthBufferSize, int* save, int flags);

    [LibraryImport("credui.dll", EntryPoint = "CredPackAuthenticationBufferW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool CredPackAuthenticationBuffer(int flags, char* userName, char* password, byte* packedCredentials, ref int packedCredentialsSize);

    [LibraryImport("credui.dll", EntryPoint = "CredUnPackAuthenticationBufferW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool CredUnPackAuthenticationBuffer(int flags, void* authBuffer, uint authBufferSize, char* userName, ref int maxUserName, char* domainName, ref int maxDomainName, char* password, ref int maxPassword);

    // Windows and keyboard
    public const int AsfwAny = -1;

    public static readonly nint HwndBroadcast = 0xFFFF;
    public const uint WmSettingChange = 0x001A;
    public const uint SmtoAbortIfHung = 0x0002;

    [LibraryImport("user32.dll", EntryPoint = "SendMessageTimeoutW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    public static partial nint SendMessageTimeout(nint window, uint message, nuint wParam, string lParam, uint flags, uint timeout, out nuint result);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool AllowSetForegroundWindow(int processId);

    public const uint MapvkVkToVsc = 0;

    [LibraryImport("user32.dll", EntryPoint = "MapVirtualKeyW")]
    public static partial uint MapVirtualKey(uint code, uint mapType);

    [LibraryImport("user32.dll", EntryPoint = "GetKeyNameTextW")]
    public static partial int GetKeyNameText(int keyParameter, char* buffer, int size);

    // Local accounts
    public const int FilterNormalAccount = 0x2;
    public const uint UfAccountDisable = 0x2;

    [StructLayout(LayoutKind.Sequential)]
    public struct UserInfo1
    {
        public char* Name;
        public char* Password;
        public uint PasswordAge;
        public uint Privilege;
        public char* HomeDirectory;
        public char* Comment;
        public uint Flags;
        public char* ScriptPath;
    }

    // LSA logon sessions
    [StructLayout(LayoutKind.Sequential)]
    public struct LsaUnicodeString
    {
        public ushort Length;
        public ushort MaximumLength;
        public char* Buffer;

        public override readonly string ToString() => Buffer is null ? string.Empty : new string(Buffer, 0, Length / sizeof(char));
    }

    // The start of SECURITY_LOGON_SESSION_DATA, up to the fields UserHop reads.
    [StructLayout(LayoutKind.Sequential)]
    public struct SecurityLogonSessionData
    {
        public uint Size;
        public uint LogonIdLowPart;
        public int LogonIdHighPart;
        public LsaUnicodeString UserName;
        public LsaUnicodeString LogonDomain;
        public LsaUnicodeString AuthenticationPackage;
        public uint LogonType;
        public uint Session;
        public nint Sid;
        public long LogonTime;
    }

    public const uint LogonTypeInteractive = 2;
    public const uint LogonTypeRemoteInteractive = 10;
    public const uint LogonTypeCachedInteractive = 11;
    public const uint LogonTypeCachedRemoteInteractive = 12;

    [LibraryImport("secur32.dll")]
    public static partial int LsaEnumerateLogonSessions(out uint count, out nint logonIds);

    [LibraryImport("secur32.dll")]
    public static partial int LsaGetLogonSessionData(nint logonId, out SecurityLogonSessionData* data);

    [LibraryImport("secur32.dll")]
    public static partial int LsaFreeReturnBuffer(nint buffer);

    public const int SidTypeUser = 1;

    [LibraryImport("advapi32.dll", EntryPoint = "LookupAccountSidW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool LookupAccountSid(char* systemName, byte* sid, char* name, ref uint nameLength, char* domain, ref uint domainLength, out int use);

    [LibraryImport("netapi32.dll")]
    public static partial int NetUserEnum(char* serverName, int level, int filter, out nint buffer, int preferredMaxLength, out int entriesRead, out int totalEntries, ref uint resumeHandle);

    // COM
    public const uint ClsctxInprocServer = 0x1;

    [LibraryImport("ole32.dll")]
    public static partial int CoCreateInstance(in Guid clsid, nint outer, uint context, in Guid iid, out nint instance);
}
