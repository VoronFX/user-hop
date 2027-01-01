using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using static UserHop.Native.DialogMethods;

namespace UserHop;

// What the "UserHop" shortcut opens: switch, add, change or remove hops, install and uninstall. Run
// from anywhere but the install folder, it offers to install or update from its own folder.
internal static class SetupWindow
{
    public const string UninstallVerb = "uninstall-from-window";

    private const string Separator = "  ·  ";
    private const int PinsLeftExitCode = 4;
    private const int HopsLeftExitCode = 5;
    private const int WaitingExitCode = 6;
    private const int DisabledLeftExitCode = 7;

    public static void Run()
    {
        // Groups the window with the pinned "UserHop" icon on the taskbar.
        _ = SetCurrentProcessExplicitAppUserModelID(JumpList.AppUserModelId);
        var config = HopConfig.Load();
        if (config is not null && Installer.SamePath(AppContext.BaseDirectory, config.InstallDirectory))
        {
            RefreshJumpLists(config);
            Wizard.Run(Home(config));
        }
        else
        {
            Wizard.Run(Install(config));
        }
    }

    // Hops set up before an update get the lists the new version builds. Not from an administrator
    // prompt, for the same reason as shortcuts: the lists are files in the user's own folders.
    private static void RefreshJumpLists(HopConfig config)
    {
        if (Account.IsCurrentProcessUacElevated)
        {
            return;
        }

        try
        {
            JumpList.Update(config);
        }
        catch (COMException)
        {
            // Lists are a convenience; the next add or remove tries again.
        }
    }

    // Opened by Settings > Apps > Uninstall.
    public static void RunUninstall()
    {
        _ = SetCurrentProcessExplicitAppUserModelID(JumpList.AppUserModelId);
        Wizard.Run(ConfirmUninstall(HopConfig.LoadInstalled(), back: null));
    }

    private static WizardPage Install(HopConfig? installed)
    {
        var kind = Installer.Classify();
        var installedVersion = UninstallEntry.ReadInstalledVersion() is { } version ? AppVersion.Format(version) : null;
        WizardPage? page = null;
        WizardPage? RunInstall(WizardChoice choice)
        {
            if (!RunElevated(choice.Checked ? "install --add-to-path" : "install"))
            {
                return page;
            }

            _ = Process.Start(HopConfig.LoadInstalled().WorkerPath);
            return null;
        }

        WizardButton openInstalled = new("Open the installed UserHop", choice =>
        {
            _ = Process.Start(installed!.WorkerPath);
            return null;
        });

        page = new WizardPage
        {
            Instruction = kind switch
            {
                InstallKind.Fresh => $"Install UserHop {AppVersion.Text}?",
                InstallKind.Upgrade => $"Update UserHop to {AppVersion.Text}?",
                InstallKind.Reinstall => $"Reinstall UserHop {AppVersion.Text}?",
                _ => $"UserHop {installedVersion} is already installed",
            },
            Content = kind switch
            {
                InstallKind.Fresh => $"UserHop installs to {HopConfig.DefaultInstallDirectory} for every account on this PC. Each account then sets up its own hops.",
                InstallKind.Upgrade => $"UserHop {installedVersion} is installed in {installed!.InstallDirectory}. Hops, shortcuts and saved passwords are kept.",
                InstallKind.Reinstall => $"This version is already installed in {installed!.InstallDirectory}. Hops, shortcuts and saved passwords are kept.",
                _ => $"This copy is older ({AppVersion.Text}). To go back to it, uninstall the installed version first.",
            },
            Checkbox = kind == InstallKind.Downgrade ? null : "Let terminals run 'userhop' (adds it to PATH)",
            Buttons = kind switch
            {
                InstallKind.Fresh => [new("Install", RunInstall, NeedsElevation: true)],
                InstallKind.Downgrade => [openInstalled],
                _ => [new(kind == InstallKind.Upgrade ? "Update" : "Reinstall", RunInstall, NeedsElevation: true), openInstalled],
            },
        };
        return page;
    }

    private static WizardPage Home(HopConfig config)
    {
        var hops = HopRecords.ListAccounts();
        var buttons = hops.Select(target => new WizardButton($"Switch to {target.Name}\n{Describe(target)}", choice =>
        {
            _ = Launcher.Request(WorkerOperation.Hop, target.Sid);
            return null;
        })).ToList();
        if (hops.Count == 0)
        {
            buttons.Add(AddHopButton(config, back: () => Home(config)));
        }

        buttons.Add(new(hops.Count == 0 ? "Manage\nCheck for updates, uninstall" : "Manage\nAdd, change or remove hops, check for updates, uninstall", _ => Manage(config)));
        return new WizardPage
        {
            Instruction = hops.Count == 0 ? "Set up your first hop" : "Switch to another account",
            Content = hops.Count == 0 ? "A hop switches to another account in one click, without a password prompt." : null,
            CommandLinks = true,
            Buttons = buttons,
            CommonButtons = TdcbfCloseButton,
            Footer = $"UserHop {AppVersion.Text}, installed in {config.InstallDirectory}. In a terminal, 'userhop help' lists every command.",
        };
    }

    private static WizardButton AddHopButton(HopConfig config, Func<WizardPage> back) =>
        new("Add a hop\nEnter another account's password once; switching there won't ask again", _ => ChooseTarget(config, back));

    private static WizardPage Manage(HopConfig config)
    {
        var buttons = new List<WizardButton> { AddHopButton(config, back: () => Manage(config)) };
        if (HopRecords.List().Count > 0)
        {
            buttons.Add(new("Change or remove a hop", _ => ChooseHop(config)));
        }

        buttons.Add(AutoSignIn.IsOn
            ? new("Turn off automatic sign-in\nHops to accounts that aren't signed in will show their tile on the sign-in screen", _ => TurnOffSignIn(config), NeedsElevation: true)
            : new("Turn on automatic sign-in\nHops to accounts that aren't signed in sign them in", _ => ConfirmSignIn(config), NeedsElevation: true));
        buttons.Add(new("Check for updates\nAsks GitHub for the latest version; UserHop connects nowhere else", _ => CheckForUpdates(config)));
        buttons.Add(new("Uninstall UserHop\nRemove it for every account on this PC", _ => ConfirmUninstall(config, back: () => Manage(config)), NeedsElevation: true));
        return new WizardPage
        {
            Instruction = "Manage UserHop",
            CommandLinks = true,
            Buttons = buttons,
            Back = () => Home(config),
        };
    }

    private static WizardPage TurnOffSignIn(HopConfig config)
    {
        _ = RunElevated("sign-in off");
        return Manage(config);
    }

    private static WizardPage ConfirmSignIn(HopConfig config) => new()
    {
        Instruction = "Turn on automatic sign-in?",
        Content = "A hop to an account that isn't signed in then signs it in with the saved password, instead of stopping at its tile on the sign-in screen. "
            + "For this, Windows' sign-in screen loads a small part of UserHop, which does nothing unless a hop asks. This applies to every account on this PC.",
        Buttons = [new("Turn on", _ => RunElevated("sign-in on") ? Manage(config) : ConfirmSignIn(config), NeedsElevation: true)],
        Back = () => Manage(config),
    };

    private static WizardPage CheckForUpdates(HopConfig config) => new()
    {
        Instruction = "Checking for updates",
        Content = "Asking GitHub for the latest version of UserHop.",
        Pending = Task.Run(() => UpdateResult(config)),
        Back = () => Manage(config),
    };

    private static WizardPage UpdateResult(HopConfig config)
    {
        UpdateStatus update;
        try
        {
            update = UpdateCheck.Check();
        }
        catch (UserHopException e)
        {
            return new WizardPage
            {
                Icon = TdWarningIcon,
                Instruction = "Couldn't check for updates",
                Content = e.Message,
                CommonButtons = TdcbfOkButton,
                Back = () => Manage(config),
            };
        }

        if (!update.IsNewer)
        {
            return new WizardPage
            {
                Icon = TdInformationIcon,
                Instruction = "UserHop is up to date",
                Content = $"{AppVersion.Text} is the latest version.",
                CommonButtons = TdcbfOkButton,
                Back = () => Manage(config),
            };
        }

        // Run as administrator, the browser would start as administrator too.
        var elevated = Account.IsCurrentProcessElevated;
        return new WizardPage
        {
            Instruction = $"UserHop {AppVersion.Format(update.Latest)} is out",
            Content = elevated
                ? $"You have {AppVersion.Text}. Download the new version from {update.PageUrl}, open it and choose Update. Hops, shortcuts and saved passwords are kept."
                : $"You have {AppVersion.Text}. Download the new version, open it and choose Update. Hops, shortcuts and saved passwords are kept.",
            Buttons = elevated
                ? []
                :
                [
                    new("Open the download page", choice =>
                    {
                        _ = Process.Start(new ProcessStartInfo(update.PageUrl) { UseShellExecute = true });
                        return null;
                    }),
                ],
            CommonButtons = elevated ? TdcbfOkButton : TdcbfCancelButton,
            Back = () => Manage(config),
        };
    }

    private static WizardPage ChooseTarget(HopConfig config, Func<WizardPage> back)
    {
        var caller = Account.Current;
        var existing = HopRecords.List();
        var administrators = Account.GetLocalAdministrators();
        var candidates = Account.ListLocal().Where(account => account.Sid != caller.Sid && !existing.Contains(account.Sid)).ToList();
        return candidates.Count == 0
            ? new WizardPage
            {
                Icon = TdInformationIcon,
                Instruction = "No accounts left to add",
                Content = "Every other account on this PC already has a hop, or there are no other accounts.",
                CommonButtons = TdcbfOkButton,
                Back = back,
            }
            : new WizardPage
            {
                Instruction = "Which account should the hop switch to?",
                CommandLinks = true,
                Buttons = [.. candidates.Select(target => new WizardButton(
                    $"{target.Name}\n{(administrators.Contains(target.Sid) ? "Administrator" : "Standard account")}",
                    _ => AddOptions(config, target, back)))],
                Back = back,
            };
    }

    private static WizardPage AddOptions(HopConfig config, Account target, Func<WizardPage> back)
    {
        var caller = Account.Current;
        var hasTask = HopTask.GetKind(caller) is not null;
        var askKind = !hasTask && Account.GetLocalAdministrators().Contains(caller.Sid);
        return new WizardPage
        {
            Instruction = $"Add a hop to {target.Name}",
            Content = hasTask
                ? $"Creates 'Switch to {target.Name}' in Start, then asks for {target.Name}'s password."
                : $"Creates 'Switch to {target.Name}' in Start, then asks for {target.Name}'s password. Your account's first hop needs an administrator to approve it once.",
            Options = askKind ? ["Run my hops as me", "Run my hops as SYSTEM"] : [],
            Details = askKind ? "This applies to all your hops. Running as you is the usual choice; changing it later clears your saved passwords." : null,
            Checkbox = "Also put a shortcut on the desktop",
            Buttons = [new("Set up", choice => SetUp(config, target, choice, askKind), NeedsElevation: !hasTask)],
            Back = () => ChooseTarget(config, back),
        };
    }

    private static WizardPage SetUp(HopConfig config, Account target, WizardChoice choice, bool askedKind)
    {
        TaskKind? kind = askedKind ? choice.Option == 1 ? TaskKind.System : TaskKind.User : null;
        _ = Hops.Create(target, choice.Checked, kind, hotkey: null, TextWriter.Null);
        return new WizardPage
        {
            Icon = TdInformationIcon,
            Instruction = $"Last step: {target.Name}'s password",
            Content = $"'Switch to {target.Name}' is in Start > UserHop. To pin it, right-click it and choose Pin to taskbar; to give it a hotkey, set one in its Properties.\n\nEnter {target.Name}'s password once, and UserHop saves it encrypted so switching won't ask again.",
            Buttons = [new("Enter the password", _ => RequestPassword(target))],
            Back = () => Home(config),
        };
    }

    private static WizardPage ChooseHop(HopConfig config) => new()
    {
        Instruction = "Which hop?",
        CommandLinks = true,
        Buttons =
        [
            .. HopRecords.ListAccounts().Select(target => new WizardButton($"{target.Name}\n{Describe(target)}", _ => Change(config, target))),
            .. HopRecords.ListDeleted().Select(target => new WizardButton(
                $"Deleted account\n{target}", _ => ConfirmRemove(config, target, "the deleted account", back: () => ChooseHop(config)))),
        ],
        Back = () => Manage(config),
    };

    private static WizardPage Change(HopConfig config, Account target)
    {
        var buttons = new List<WizardButton>
        {
            new($"Change the saved password\nAfter {target.Name}'s password changes, or if switching asks for it", _ => RequestPassword(target)),
        };
        if (!Shortcuts.HasDesktopCopy(target.Sid))
        {
            buttons.Add(new("Put a shortcut on the desktop", choice =>
            {
                _ = Shortcuts.Create(target, config, onDesktop: true, Shortcuts.GetHotkey(target.Sid));
                return Change(config, target);
            }));
        }

        buttons.Add(new("Remove this hop\nDeletes its shortcuts and saved password", _ => ConfirmRemove(config, target.Sid, target.Name, back: () => Change(config, target))));
        return new WizardPage
        {
            Instruction = $"Your hop to {target.Name}",
            Content = Shortcuts.GetHotkey(target.Sid) is { } hotkey
                ? $"Hotkey: {hotkey}. To change it, open the shortcut's Properties."
                : "No hotkey. To set one, open the shortcut's Properties in Start > UserHop.",
            CommandLinks = true,
            Buttons = buttons,
            Back = () => ChooseHop(config),
        };
    }

    private static WizardPage ConfirmRemove(HopConfig config, SecurityIdentifier target, string name, Func<WizardPage> back) => new()
    {
        Icon = TdWarningIcon,
        Instruction = $"Remove the hop to {name}?",
        Content = "Deletes its shortcuts and its saved password. You can add it again later.",
        Buttons =
        [
            new("Remove", _ =>
            {
                Hops.Remove(target.Value, TextWriter.Null);
                return Home(config);
            }),
        ],
        Back = back,
    };

    private static WizardPage ConfirmUninstall(HopConfig config, Func<WizardPage>? back) => new()
    {
        Icon = TdWarningIcon,
        Instruction = "Uninstall UserHop?",
        Content = "Removes UserHop from this PC, with every account's hops, shortcuts and saved passwords.",
        Buttons = [new("Uninstall", _ => Uninstall() ?? ConfirmUninstall(config, back), NeedsElevation: true)],
        Back = back,
    };

    // Null if the prompt was cancelled or the elevated run failed; that run shows its own error.
    private static WizardPage? Uninstall()
    {
        // Started from Start, this program is in the install folder, which Windows couldn't delete then.
        Environment.CurrentDirectory = Environment.SystemDirectory;
        return Elevation.Run(AppFiles.WindowlessPath, UninstallVerb) switch
        {
            0 => Uninstalled("Its hops, shortcuts and saved passwords are removed from every account."),
            DisabledLeftExitCode => Uninstalled("Its hops, shortcuts and saved passwords are removed from every account, except the hops and shortcuts of disabled ones."),
            WaitingExitCode => Uninstalled("Its saved passwords are deleted. Accounts that aren't signed in now lose their hops and shortcuts when they next sign in. Until then, for at most 30 days, the program stays on this PC."),
            PinsLeftExitCode => Uninstalled("Its hops, shortcuts and saved passwords are removed from every account, but it may still be pinned to some account's taskbar; unpin it there."),
            HopsLeftExitCode => Uninstalled("Its saved passwords are deleted, but not every account's hops could be removed. The Application event log says whose and why; delete their shortcuts there, in Start > UserHop and on the desktop."),
            _ => null,
        };
    }

    private static WizardPage Uninstalled(string content) => new()
    {
        Icon = TdInformationIcon,
        Instruction = "UserHop is uninstalled",
        Content = content,
        CommonButtons = TdcbfCloseButton,
    };

    public static int UninstallElevated() => Installer.Uninstall(TextWriter.Null, wait: true) switch
    {
        CleanupResult.Clean => 0,
        CleanupResult.Disabled => DisabledLeftExitCode,
        CleanupResult.Waiting => WaitingExitCode,
        CleanupResult.PinsLeft => PinsLeftExitCode,
        _ => HopsLeftExitCode,
    };

    private static WizardPage? RequestPassword(Account target)
    {
        _ = Launcher.Request(WorkerOperation.SetPassword, target.Sid);
        return null;
    }

    private static string Describe(Account target)
    {
        var parts = new List<string>
        {
            Sessions.FindSessionOf(target) is not null ? "signed in" : AutoSignIn.IsOn ? "signed out: signs them in" : "signed out: opens the sign-in screen",
        };
        if (Shortcuts.GetHotkey(target.Sid) is { } hotkey)
        {
            parts.Add(hotkey.ToString());
        }

        return string.Join(Separator, parts);
    }

    // False if the prompt was cancelled or the elevated run failed; that run shows its own error.
    private static bool RunElevated(string arguments) => Elevation.Run(AppFiles.WindowlessPath, arguments) == 0;
}
