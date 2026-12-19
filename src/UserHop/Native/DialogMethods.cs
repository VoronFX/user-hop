using System.Runtime.InteropServices;

[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

namespace UserHop.Native;

internal static unsafe partial class DialogMethods
{
    // TaskDialog. TASKDIALOGCONFIG and TASKDIALOG_BUTTON are byte-packed (pshpack1 in CommCtrl.h).
    public const int TdcbfOkButton = 0x1;
    public static readonly nint TdErrorIcon = 0xFFFE;
    public static readonly nint TdInformationIcon = 0xFFFD;
    public const int TdcbfYesButton = 0x2;
    public const int TdcbfNoButton = 0x4;
    public const int IdYes = 6;
    public static readonly nint TdWarningIcon = 0xFFFF;
    public const int TdfUseHiconMain = 0x0002;
    public const int TdfAllowDialogCancellation = 0x0008;
    public const int TdfUseCommandLinks = 0x0010;
    public const int TdfShowMarqueeProgressBar = 0x0400;
    public const int TdfCallbackTimer = 0x0800;
    public const int TdcbfCancelButton = 0x0008;
    public const int TdcbfCloseButton = 0x0020;
    public const int TdnCreated = 0;
    public const int TdnNavigated = 1;
    public const int TdnButtonClicked = 2;
    public const int TdnTimer = 4;
    public const int TdnRadioButtonClicked = 6;
    public const int TdnVerificationClicked = 8;
    public const uint TdmNavigatePage = 0x0400 + 101;
    public const uint TdmSetProgressBarMarquee = 0x0400 + 107;
    public const uint TdmSetButtonElevationRequiredState = 0x0400 + 115;
    public const int SFalse = 1;

    [LibraryImport("comctl32.dll", StringMarshalling = StringMarshalling.Utf16)]
    public static partial int TaskDialog(nint owner, nint instance, string? windowTitle, string? mainInstruction, string? content, int commonButtons, nint icon, out int button);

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

    [LibraryImport("user32.dll", EntryPoint = "SendMessageW")]
    public static partial nint SendMessage(nint window, uint message, nuint wParam, nint lParam);

    [LibraryImport("shell32.dll", EntryPoint = "ExtractIconExW", StringMarshalling = StringMarshalling.Utf16)]
    public static partial uint ExtractIconEx(string file, int index, nint* largeIcons, nint* smallIcons, uint count);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool DestroyIcon(nint icon);

    [LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16)]
    public static partial int SetCurrentProcessExplicitAppUserModelID(string appId);
}
