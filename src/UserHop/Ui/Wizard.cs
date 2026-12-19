using System.Runtime.InteropServices;
using static UserHop.Native.DialogMethods;

namespace UserHop;

// The state of a page's options and checkbox when one of its buttons is clicked.
internal readonly record struct WizardChoice(int Option, bool Checked);

// A button's handler returns the next page, or null to close the window.
internal sealed record WizardButton(string Text, Func<WizardChoice, WizardPage?> OnClick, bool NeedsElevation = false);

internal sealed class WizardPage
{
    public required string Instruction { get; init; }

    public string? Content { get; init; }

    // A TD_*_ICON value; null shows the app icon.
    public nint? Icon { get; init; }

    // Shows the buttons as large links with a second line (after "\n"), one per row.
    public bool CommandLinks { get; init; }

    public IReadOnlyList<WizardButton> Buttons { get; init; } = [];

    public IReadOnlyList<string> Options { get; init; } = [];

    public string? Checkbox { get; init; }

    public string? Details { get; init; }

    public string? Footer { get; init; }

    // Work that would freeze the window, such as a network request: the page shows a progress bar until
    // the task's page replaces it. Cancel still goes Back; the task's page is then dropped.
    public Task<WizardPage>? Pending { get; init; }

    public int CommonButtons { get; init; } = TdcbfCancelButton;

    // Where Cancel, Close, OK, Esc and the title bar's X lead; null closes the window.
    public Func<WizardPage>? Back { get; init; }
}

// Button and option IDs of the page shown. Each page gets IDs no earlier page used: a click can arrive
// after its page was replaced (UI Automation can deliver one late), and must not press a button of the
// next page that happens to have the same ID. Cancel, Close and OK keep their IDs on every page, so a late
// one still goes back from the page shown.
internal sealed class WizardIds
{
    // Above the common buttons' IDs, IDOK (1) to IDCLOSE (8).
    private const int FirstId = 100;

    private int _next = FirstId;
    private int _buttonCount;
    private int _optionCount;

    public int FirstButton { get; private set; }

    public int FirstOption { get; private set; }

    public static bool IsCommonButton(int id) => id is > 0 and < FirstId;

    public void StartPage(int buttons, int options)
    {
        (FirstButton, _buttonCount) = (_next, buttons);
        (FirstOption, _optionCount) = (_next + buttons, options);
        _next += buttons + options;
    }

    // -1 for an ID that isn't one of this page's.
    public int ButtonIndex(int id) => IndexIn(id, FirstButton, _buttonCount);

    public int OptionIndex(int id) => IndexIn(id, FirstOption, _optionCount);

    private static int IndexIn(int id, int first, int count) => id >= first && id < first + count ? id - first : -1;
}

// One window whose pages are task dialogs, so moving between pages doesn't flash new windows.
internal sealed unsafe class Wizard : IDisposable
{
    private readonly WizardIds _ids = new();
    private readonly List<nint> _allocations = [];
    private readonly nint _icon;
    private GCHandle _self;
    private WizardPage _page;
    private int _option;
    private bool _checked;

    private Wizard(WizardPage first)
    {
        _page = first;
        nint icon = 0;
        _ = ExtractIconEx(Environment.ProcessPath!, 0, &icon, null, 1);
        _icon = icon;
    }

    public static void Run(WizardPage first)
    {
        using var wizard = new Wizard(first);
        wizard._self = GCHandle.Alloc(wizard);

        // The final states aren't needed (the callback tracks them), but without somewhere to put the
        // checkbox's, TaskDialog disables it.
        int option, isChecked;
        _ = TaskDialogIndirect(wizard.Build(first), out _, (nint)(&option), (nint)(&isChecked));
    }

    public void Dispose()
    {
        if (_self.IsAllocated)
        {
            _self.Free();
        }

        foreach (var allocation in _allocations)
        {
            NativeMemory.Free((void*)allocation);
        }

        if (_icon != 0)
        {
            _ = DestroyIcon(_icon);
        }
    }

    public static WizardPage ErrorPage(string message, WizardPage returnTo) => new()
    {
        Icon = TdErrorIcon,
        Instruction = "UserHop couldn't do that",
        Content = message,
        CommonButtons = TdcbfOkButton,
        Back = () => returnTo,
    };

    [UnmanagedCallersOnly]
    private static int Callback(nint window, uint notification, nuint wParam, nint lParam, nint data) =>
        ((Wizard)GCHandle.FromIntPtr(data).Target!).OnNotification(window, (int)notification, wParam);

    private int OnNotification(nint window, int notification, nuint wParam)
    {
        switch (notification)
        {
            case TdnCreated or TdnNavigated:
                for (var i = 0; i < _page.Buttons.Count; i++)
                {
                    if (_page.Buttons[i].NeedsElevation)
                    {
                        _ = SendMessage(window, TdmSetButtonElevationRequiredState, (nuint)(_ids.FirstButton + i), 1);
                    }
                }

                if (_page.Pending is not null)
                {
                    _ = SendMessage(window, TdmSetProgressBarMarquee, 1, 0);
                }

                return 0;

            case TdnTimer when _page.Pending is { IsCompleted: true } pending:
                var page = _page;
                _page = pending.IsCompletedSuccessfully
                    ? pending.Result
                    : new WizardPage { Icon = TdErrorIcon, Instruction = "UserHop couldn't do that", Content = pending.Exception?.InnerException?.Message, CommonButtons = TdcbfOkButton, Back = page.Back };
                _ = SendMessage(window, TdmNavigatePage, 0, (nint)Build(_page));
                return 0;

            case TdnRadioButtonClicked:
                if (_ids.OptionIndex((int)wParam) is >= 0 and var option)
                {
                    _option = option;
                }

                return 0;

            case TdnVerificationClicked:
                _checked = wParam != 0;
                return 0;

            case TdnButtonClicked:
                var index = _ids.ButtonIndex((int)wParam);
                if (index < 0 && !WizardIds.IsCommonButton((int)wParam))
                {
                    return SFalse;
                }

                if (NextPage(index) is not { } next)
                {
                    return 0;
                }

                _page = next;
                _ = SendMessage(window, TdmNavigatePage, 0, (nint)Build(next));
                return SFalse;

            default:
                return 0;
        }
    }

    // index is the clicked button's, or -1 for a common button: Cancel, Close or OK.
    private WizardPage? NextPage(int index)
    {
        var page = _page;
        try
        {
            return index >= 0
                ? page.Buttons[index].OnClick(new WizardChoice(_option, _checked))
                : page.Back?.Invoke();
        }
#pragma warning disable CA1031 // An exception can't cross the native callback; it would end the process.
        catch (Exception e)
#pragma warning restore CA1031
        {
            return ErrorPage(e.Message, page);
        }
    }

    private TaskDialogConfig* Build(WizardPage page)
    {
        _option = 0;
        _checked = false;
        _ids.StartPage(page.Buttons.Count, page.Options.Count);

        var buttons = (TaskDialogButton*)Allocate(sizeof(TaskDialogButton) * page.Buttons.Count);
        for (var i = 0; i < page.Buttons.Count; i++)
        {
            buttons[i] = new TaskDialogButton { ButtonId = _ids.FirstButton + i, Text = Text(page.Buttons[i].Text) };
        }

        var options = (TaskDialogButton*)Allocate(sizeof(TaskDialogButton) * page.Options.Count);
        for (var i = 0; i < page.Options.Count; i++)
        {
            options[i] = new TaskDialogButton { ButtonId = _ids.FirstOption + i, Text = Text(page.Options[i]) };
        }

        var useAppIcon = page.Icon is null && _icon != 0;
        var config = (TaskDialogConfig*)Allocate(sizeof(TaskDialogConfig));
        *config = new TaskDialogConfig
        {
            Size = (uint)sizeof(TaskDialogConfig),
            Flags = TdfAllowDialogCancellation | (page.CommandLinks ? TdfUseCommandLinks : 0) | (useAppIcon ? TdfUseHiconMain : 0)
                | (page.Pending is null ? 0 : TdfShowMarqueeProgressBar | TdfCallbackTimer),
            CommonButtons = page.CommonButtons,
            WindowTitle = Text("UserHop"),
            MainIcon = page.Icon ?? (useAppIcon ? _icon : 0),
            MainInstruction = Text(page.Instruction),
            Content = Text(page.Content),
            ButtonCount = (uint)page.Buttons.Count,
            Buttons = buttons,
            RadioButtonCount = (uint)page.Options.Count,
            RadioButtons = (nint)options,
            DefaultRadioButton = _ids.FirstOption,
            VerificationText = Text(page.Checkbox),
            ExpandedInformation = Text(page.Details),
            FooterIcon = page.Footer is null ? 0 : TdInformationIcon,
            Footer = Text(page.Footer),
            Callback = (nint)(delegate* unmanaged<nint, uint, nuint, nint, nint, int>)&Callback,
            CallbackData = GCHandle.ToIntPtr(_self),
        };
        return config;
    }

    private char* Text(string? text)
    {
        if (text is null)
        {
            return null;
        }

        var buffer = (char*)Allocate((text.Length + 1) * sizeof(char));
        text.CopyTo(new Span<char>(buffer, text.Length));
        return buffer;
    }

    // Zeroed, so strings come out terminated. Freed when the window closes: the dialog may read a
    // page's memory until it has navigated away.
    private void* Allocate(int size)
    {
        var memory = NativeMemory.AllocZeroed((nuint)Math.Max(size, 1));
        _allocations.Add((nint)memory);
        return memory;
    }
}
