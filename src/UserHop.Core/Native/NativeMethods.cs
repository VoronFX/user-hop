using System.Runtime.InteropServices;

[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

namespace UserHop.Native;

internal static unsafe partial class NativeMethods
{
    public const int ErrorLogonFailure = 1326;
    public const int ErrorCancelled = 1223;

    // Terminal services
    public const int WtsUserName = 5;
    public const int WtsDomainName = 7;
    public const int WtsConnectState = 8;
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

    // Dialogs
    public const int TdcbfOkButton = 0x1;
    public static readonly nint TdErrorIcon = 0xFFFE;
    public static readonly nint TdInformationIcon = 0xFFFD;

    [LibraryImport("comctl32.dll", StringMarshalling = StringMarshalling.Utf16)]
    public static partial int TaskDialog(nint owner, nint instance, string? windowTitle, string? mainInstruction, string? content, int commonButtons, nint icon, out int button);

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

    // Starting the session helper as the console user, from SYSTEM
    public const uint HandleFlagInherit = 0x1;
    public const uint CreateUnicodeEnvironment = 0x400;
    public const int StartfUseStdHandles = 0x100;
    public const uint Infinite = 0xFFFFFFFF;

    [StructLayout(LayoutKind.Sequential)]
    public struct SecurityAttributes
    {
        public int Length;
        public nint SecurityDescriptor;
        public int InheritHandle;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct StartupInfo
    {
        public int Size;
        public char* Reserved;
        public char* Desktop;
        public char* Title;
        public int X;
        public int Y;
        public int XSize;
        public int YSize;
        public int XCountChars;
        public int YCountChars;
        public int FillAttribute;
        public int Flags;
        public short ShowWindow;
        public short Reserved2Size;
        public nint Reserved2;
        public nint StdInput;
        public nint StdOutput;
        public nint StdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct ProcessInformation
    {
        public nint Process;
        public nint Thread;
        public int ProcessId;
        public int ThreadId;
    }

    public const uint ExtendedStartupInfoPresent = 0x80000;
    public const nuint ProcThreadAttributeHandleList = 0x20002;

    [StructLayout(LayoutKind.Sequential)]
    public struct StartupInfoEx
    {
        public StartupInfo StartupInfo;
        public void* AttributeList;
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool InitializeProcThreadAttributeList(void* attributeList, int attributeCount, int flags, ref nuint size);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool UpdateProcThreadAttribute(void* attributeList, uint flags, nuint attribute, void* value, nuint size, void* previousValue, nuint* returnSize);

    [LibraryImport("kernel32.dll")]
    public static partial void DeleteProcThreadAttributeList(void* attributeList);

    [LibraryImport("wtsapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool WTSQueryUserToken(uint sessionId, out nint token);

    [LibraryImport("userenv.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool CreateEnvironmentBlock(out nint environment, nint token, [MarshalAs(UnmanagedType.Bool)] bool inherit);

    [LibraryImport("userenv.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool DestroyEnvironmentBlock(nint environment);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool CreatePipe(out nint readPipe, out nint writePipe, SecurityAttributes* attributes, uint size);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool SetHandleInformation(nint handle, uint mask, uint flags);

    [LibraryImport("advapi32.dll", EntryPoint = "CreateProcessAsUserW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool CreateProcessAsUser(
        nint token,
        string? applicationName,
        char* commandLine,
        nint processAttributes,
        nint threadAttributes,
        [MarshalAs(UnmanagedType.Bool)] bool inheritHandles,
        uint creationFlags,
        nint environment,
        string? currentDirectory,
        StartupInfo* startupInfo,
        out ProcessInformation processInformation);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    public static partial uint WaitForSingleObject(nint handle, uint milliseconds);

    // Dialog buttons and results
    public const int TdcbfYesButton = 0x2;
    public const int TdcbfNoButton = 0x4;
    public const int IdYes = 6;
    public static readonly nint TdWarningIcon = 0xFFFF;

    // The setup window. TASKDIALOGCONFIG and TASKDIALOG_BUTTON are byte-packed (pshpack1 in CommCtrl.h).
    public const int TdfUseHiconMain = 0x0002;
    public const int TdfAllowDialogCancellation = 0x0008;
    public const int TdfUseCommandLinks = 0x0010;
    public const int TdcbfCancelButton = 0x0008;
    public const int TdcbfCloseButton = 0x0020;
    public const int TdnCreated = 0;
    public const int TdnNavigated = 1;
    public const int TdnButtonClicked = 2;
    public const int TdnRadioButtonClicked = 6;
    public const int TdnVerificationClicked = 8;
    public const uint TdmNavigatePage = 0x0400 + 101;
    public const uint TdmSetButtonElevationRequiredState = 0x0400 + 115;
    public const int SFalse = 1;

    [LibraryImport("user32.dll", EntryPoint = "SendMessageW")]
    public static partial nint SendMessage(nint window, uint message, nuint wParam, nint lParam);

    [LibraryImport("shell32.dll", EntryPoint = "ExtractIconExW", StringMarshalling = StringMarshalling.Utf16)]
    public static partial uint ExtractIconEx(string file, int index, nint* largeIcons, nint* smallIcons, uint count);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool DestroyIcon(nint icon);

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

    [LibraryImport("netapi32.dll")]
    public static partial int NetUserEnum(char* serverName, int level, int filter, out nint buffer, int preferredMaxLength, out int entriesRead, out int totalEntries, ref uint resumeHandle);

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct TaskDialogButton
    {
        public int ButtonId;
        public char* Text;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct TaskDialogConfig
    {
        public uint Size;
        public nint Owner;
        public nint Instance;
        public int Flags;
        public int CommonButtons;
        public char* WindowTitle;
        public nint MainIcon;
        public char* MainInstruction;
        public char* Content;
        public uint ButtonCount;
        public TaskDialogButton* Buttons;
        public int DefaultButton;
        public uint RadioButtonCount;
        public nint RadioButtons;
        public int DefaultRadioButton;
        public char* VerificationText;
        public char* ExpandedInformation;
        public char* ExpandedControlText;
        public char* CollapsedControlText;
        public nint FooterIcon;
        public char* Footer;
        public nint Callback;
        public nint CallbackData;
        public uint Width;
    }

    [LibraryImport("comctl32.dll")]
    public static partial int TaskDialogIndirect(TaskDialogConfig* config, out int button, nint radioButton, nint verificationChecked);

    [LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16)]
    public static partial int SetCurrentProcessExplicitAppUserModelID(string appId);

    // COM
    public const uint ClsctxInprocServer = 0x1;

    [LibraryImport("ole32.dll")]
    public static partial int CoCreateInstance(in Guid clsid, nint outer, uint context, in Guid iid, out nint instance);
}
