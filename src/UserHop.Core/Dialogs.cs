using System.Runtime.InteropServices;
using static UserHop.Native.NativeMethods;

namespace UserHop;

// TaskDialog needs Common Controls 6, which only UserHop.exe's manifest enables, so the console
// app must not call this.
internal static unsafe class Dialogs
{
    private const string Title = "UserHop";

    public static void Error(string instruction, string content) => Show(instruction, content, TdErrorIcon);

    public static void Information(string instruction, string content) => Show(instruction, content, TdInformationIcon);

    public static bool Confirm(string instruction, string content) =>
        TaskDialog(0, 0, Title, instruction, content, TdcbfYesButton | TdcbfNoButton, TdWarningIcon, out var button) == 0 && button == IdYes;

    // Shows one command link per option; returns the chosen index, or null when cancelled.
    public static int? Choose(string instruction, IReadOnlyList<string> options)
    {
        const int FirstButtonId = 100;
        var texts = options.Select(Marshal.StringToHGlobalUni).ToArray();
        try
        {
            var buttons = stackalloc TaskDialogButton[options.Count];
            for (var i = 0; i < options.Count; i++)
            {
                buttons[i] = new TaskDialogButton { ButtonId = FirstButtonId + i, Text = (char*)texts[i] };
            }

            fixed (char* title = Title)
            fixed (char* mainInstruction = instruction)
            {
                var config = new TaskDialogConfig
                {
                    Size = (uint)sizeof(TaskDialogConfig),
                    Flags = TdfUseCommandLinks | TdfAllowDialogCancellation,
                    CommonButtons = TdcbfCancelButton,
                    WindowTitle = title,
                    MainInstruction = mainInstruction,
                    ButtonCount = (uint)options.Count,
                    Buttons = buttons,
                };
                return TaskDialogIndirect(&config, out var pressed, 0, 0) == 0 && pressed - FirstButtonId is var index && index >= 0 && index < options.Count
                    ? index
                    : null;
            }
        }
        finally
        {
            foreach (var text in texts)
            {
                Marshal.FreeHGlobal(text);
            }
        }
    }

    private static void Show(string instruction, string content, nint icon) =>
        _ = TaskDialog(0, 0, Title, instruction, content, TdcbfOkButton, icon, out _);
}
