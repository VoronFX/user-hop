using static UserHop.Native.DialogMethods;

namespace UserHop;

// TaskDialog needs Common Controls 6, which only UserHop.exe's manifest enables; that's why the
// dialog code lives in UserHop.exe and not in UserHop.Core.
internal static class Dialogs
{
    private const string Title = "UserHop";

    public static void Error(string instruction, string content) => Show(instruction, content, TdErrorIcon);

    public static void Information(string instruction, string content) => Show(instruction, content, TdInformationIcon);

    public static bool Confirm(string instruction, string content) =>
        TaskDialog(0, 0, Title, instruction, content, TdcbfYesButton | TdcbfNoButton, TdWarningIcon, out var button) == 0 && button == IdYes;

    private static void Show(string instruction, string content, nint icon) =>
        _ = TaskDialog(0, 0, Title, instruction, content, TdcbfOkButton, icon, out _);
}
