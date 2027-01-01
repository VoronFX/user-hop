# UserHop

[![CI](https://github.com/VoronFX/user-hop/actions/workflows/ci.yml/badge.svg)](https://github.com/VoronFX/user-hop/actions/workflows/ci.yml)
[![Latest release](https://img.shields.io/github/v/release/VoronFX/user-hop)](https://github.com/VoronFX/user-hop/releases/latest)
[![License: MIT](https://img.shields.io/github/license/VoronFX/user-hop)](LICENSE)

One-click switch between Windows user accounts, no password prompt.

Windows' own "Switch user" always ends at the sign-in screen. UserHop saves the other account's password once, then switches straight to that account's desktop from a Start menu shortcut, a hotkey or the taskbar. There's no UAC prompt and no background service.

<p align="center">
  <img src="docs/images/switching.webp" alt="Switching through four accounts: Home double-clicks its &quot;Switch to Work&quot; desktop shortcut, Work picks &quot;Switch to Kids&quot; from the pinned UserHop's right-click list, Kids picks &quot;Switch to Cat&quot; in the UserHop window, which signs Cat in, and Cat clicks its pinned &quot;Switch to Home&quot;">
</p>

- **Switch from anywhere:** a "Switch to *name*" shortcut in Start (optionally on the desktop), with that account's picture as its icon. Pin it and give it a hotkey. Right-click the pinned UserHop app for a "Switch to" list, or a pinned "Switch to" shortcut for the other hops and the UserHop window.
- **Any account that knows a password can hop.** Knowing the other account's password is the permission. Standard (non-admin) accounts can hop too, after an admin approves it once.
- **Over Remote Desktop:** a hop moves the other account's session, unlocked, into your Remote Desktop window.
- **Signed-out accounts:** a hop shows the sign-in screen with that account selected, ready for its password or PIN. With **automatic sign-in** turned on, it signs the account in with its saved password instead.
- **One file:** a single NativeAOT `UserHop.exe` of about 5 MB that works installed or straight from Downloads. No .NET runtime, no service.
- **Hooks:** run your own command before or after a hop, for example to pause music.

## Why

For years I've kept separate Windows accounts for work and personal use. The isolation gives peace of mind and keeps things tidy, but switching between the accounts took too many clicks and steps. So I wrote a small tool for myself to take the friction out. Now that AI has helped me improve it, I'm sharing it in the hope that others find it useful too.

## Requirements

- Windows 10 or 11, x64 or ARM64.
- An administrator to install it.
- Accounts that sign in with a password. Microsoft accounts work with their Microsoft account password. If "Only allow Windows Hello sign-in" is on, turn it off in Settings > Accounts > Sign-in options.

## Install

1. Download `UserHop-<version>-win-x64.exe` (or `win-arm64`) from [Releases](https://github.com/VoronFX/user-hop/releases).
2. Open it and choose **Install**. Check "Let terminals run 'userhop'" to use the `userhop` command in any terminal.

UserHop isn't code-signed yet, so Windows may show "Windows protected your PC". Choose **More info**, then **Run anyway**. To check that a file was built by this repo's release workflow, run `gh attestation verify <file> --repo VoronFX/user-hop`. Each release's notes link its files' VirusTotal scans.

Install copies UserHop to `Program Files\UserHop` and adds "UserHop" to every account's Start menu. To update, open a newer UserHop and choose **Update**; your hops, shortcuts and saved passwords are kept. **Manage** > **Check for updates** in the UserHop window tells you when a newer version is out. To install from an administrator terminal instead, run `.\UserHop-<version>-win-x64.exe install --add-to-path`.

On Windows 10, and Windows 11 before 24H2, install also adds `UserHopW.exe`, the same program built as a windowed app, which shortcuts and hotkeys run: those Windows versions would open a console window for `UserHop.exe`. There, the downloaded file shows a console window for a moment whenever it runs without a terminal: when you open it, and at each of its administrator prompts.

## Set up a hop

Each account sets up its own hops:

1. Open **UserHop** from Start and choose **Add a hop**. Once you have hops, it's under **Manage**.
2. Pick the account to switch to and choose **Set up**. The first hop asks for administrator approval once; standard accounts need an administrator to enter their password there.
3. Enter the other account's password.

"Switch to *name*" is now in Start, and UserHop lists it at the top. To add a hotkey, open the shortcut's file location, then **Properties** > **Shortcut key**, or run `userhop hotkey <user> Ctrl+Alt+H`.

To switch both ways, set up a hop from each account.

![The UserHop window, with hops to three accounts](docs/images/window.png)

## Use it without installing

Without installing, the downloaded file switches as administrator, like `tscon`: each switch asks for administrator approval. In a terminal, run it by its file name, or rename it to `userhop.exe` and run `userhop`.

- `userhop to <user>` asks for the password and saves nothing. In an administrator terminal, `--password -` reads it from piped input or asks without echoing it.
- `userhop add <user>`, or `userhop to <user> --save`, saves the password, so later switches only ask for administrator approval, and from an administrator terminal for nothing. This needs an administrator account; installing later reuses the saved passwords.
- `userhop forget <user>` deletes a saved password. Deleting the last one leaves nothing of UserHop on the PC; so does `userhop uninstall`.

The saved passwords are kept like installed hops' passwords (see [How it works](#how-it-works)), and only your own programs running as administrator can read them. Installing is still the better choice for daily use: hops then need no administrator approval, and UserHop runs from Program Files, where other programs can't replace it.

## Commands

```
userhop install [--add-to-path]     Install UserHop on this PC (run as administrator).
userhop uninstall [--allow-leftovers] [--quiet]
                                    Remove UserHop and every account's hops (run as administrator).
userhop add <user> [--desktop] [--hotkey <keys>] [--run-as me|system]
                                    Set up a hop to <user>: creates the shortcut and asks for their password.
userhop remove <user>               Delete the shortcut and saved password for <user>. Also: forget.
userhop status                      Check the installation (as administrator, also your saved passwords).
userhop to <user> [--save] [--timing] [--password <password>]
                                    Switch to <user>. Also: hop.
userhop password <user>             Update the saved password of <user>.
userhop hotkey <user> <keys | none> Set or remove the hotkey of your hop to <user>.
userhop hook <prehop | posthop> <command | none> [--to <user>]
                                    Set or remove a command run before or after switching.
userhop sign-in <on | off>          Turn automatic sign-in on or off for this PC (run as administrator).
userhop update                      Ask GitHub whether a newer version is out.
```

With UserHop installed, run `add`, `remove` and `hotkey` in a terminal without administrator rights: run as administrator, UserHop doesn't change files in your own folders, because other programs could redirect them. Accounts that always run as administrator, with UAC off, aren't affected. `userhop help` explains each option.

For your own shortcuts and scripts, `UserHop.exe to <user>` switches without a console window; errors show in a dialog. On Windows before 11 24H2, use the installed `UserHopW.exe` instead, which opens no console window there.

## How it works

Switching to another account's session takes administrator rights and that account's password (the `WTSConnectSession` call behind `tscon`). UserHop provides both without prompting:

- **Administrator rights:** setting up the first hop creates a scheduled task for your account that runs UserHop's worker elevated. Only your account, administrators and SYSTEM can see or start it. Standard accounts get a task that runs as SYSTEM.
- **Passwords:** saved in `HKLM\SOFTWARE\UserHop\Secrets`, which only administrators and SYSTEM can read, and encrypted with DPAPI by your task. A task that runs as you is the only one that can decrypt them; for a SYSTEM task, any administrator could, since administrators can run programs as SYSTEM. UserHop saves a password only after Windows accepts it, and asks again when it changes.

A hop starts your task, which connects the other account's session to your screen. UserHop adds about 50 ms to Windows' own 1–1.3 second switch.

### Automatic sign-in

Off unless an administrator turns it on for the PC, with **Manage** > **Turn on automatic sign-in** or `userhop sign-in on`. It then registers `UserHopSignIn.dll`, a credential provider, which Windows' sign-in screen loads. A hop to an account that isn't signed in checks the saved password with Windows, sends the screen to the sign-in screen, and offers the password there once:

- over a named pipe only SYSTEM can open, with a random name so no program can create it first, and only to the sign-in screen of the session that took over the PC's screen;
- the provider takes it only from the installed, elevated UserHop, only to sign in (never to unlock a session or answer a password prompt), and only when the PC's screen shows the sign-in screen;
- the provider hands it to Windows only while the hop still waits, up to 20 seconds for the sign-in screen and 30 more for it to use the password.

Without such an offer, the provider adds nothing to the sign-in screen. If anything fails, the hop ends at the account's tile, as with automatic sign-in off. So does a hop on a PC where Windows allows only Windows Hello or smart cards for that account: "Interactive logon: Require Windows Hello for Business or smart card", or, for Microsoft accounts, "Only allow Windows Hello sign-in" in Settings. Policies that require Ctrl+Alt+Del first, or that exclude credential providers, also leave it there. To exclude UserHop's with Group Policy, add `{D42DEC71-630B-4532-A4AF-2C4570016ACC}` to **Exclude credential providers** (Computer Configuration > Administrative Templates > System > Logon). `userhop sign-in off` and uninstalling unregister it.

### Security

- A program running as you can start a hop or a password prompt, but it can't read saved passwords, and hooks don't run as administrator. Used without installing, UserHop is only as safe as the folder its file is in: a program that replaces it there runs as administrator at your next approval.
- The installed files are in Program Files, where only administrators can write. The native build doesn't load code from .NET environment variables, which any program running as you could set.
- Over Remote Desktop, a hop can bring in an account that isn't allowed to connect remotely: Windows doesn't check Remote Desktop Users when a session moves. The hop still needs that account's password.
- Hops are logged in the Application event log under the "UserHop" source.
- UserHop connects to the internet only when you ask it to check for updates (**Manage** > **Check for updates** in its window, or `userhop update`): it asks GitHub for the latest version number. GitHub sees your IP address and UserHop's version; nothing else is sent, and there's no telemetry. The [privacy policy](PRIVACY.md) lists everything UserHop stores and how to delete it.
- To report a vulnerability, see [SECURITY.md](SECURITY.md).

## Uninstall

Settings > Apps > UserHop > **Uninstall**, or **Manage** > **Uninstall UserHop** in the UserHop window, or `userhop uninstall` as administrator. Each of them deletes the settings, every account's saved passwords and hop tasks, and the hops, shortcuts and taskbar pins of the accounts that are signed in.

Accounts that aren't signed in are cleaned shortly after they next sign in. Until all have, or for 30 days, `UserHop.exe` and one scheduled task stay on the PC; then they're deleted too. If there's no account to wait for, they go at once.

`userhop uninstall --allow-leftovers` waits for nobody and deletes everything at once, even if that leaves something in accounts that aren't signed in. It still cleans local standard accounts, except their taskbar pins on Windows 11, but not administrators. It names the accounts that keep something. Clicking a pin that's left makes Windows offer to delete it.

Disabled accounts keep their shortcuts, and UserHop's entries stay in the Application event log.

## Build from source

Needs the [.NET 11 SDK](https://dotnet.microsoft.com/download) and Visual Studio's "Desktop development with C++" workload, which NativeAOT uses to link.

```powershell
dotnet test
.\build\publish.ps1                      # artifacts\win-x64\UserHop
.\build\publish.ps1 -Runtime win-arm64   # needs the ARM64 C++ build tools
```

The integration tests in `tests/integration` install and uninstall the published build, so they need an administrator and a PC without UserHop. `tests/vm/Invoke-VmTests.ps1` runs them all inside a Hyper-V VM instead, so nothing switches on your screen; [docs/manual-tests.md](docs/manual-tests.md) describes both.

The animation at the top is recorded in a Hyper-V VM too, by the scripts in `docs/capture`: `New-DemoCheckpoint.ps1` sets up the four accounts from the VM tests' checkpoint, `Record-Demo.ps1` records the switches, and `Render-Demo.ps1` (needs ffmpeg) draws the pointer and writes `docs/images/switching.webp`. `Capture-SocialPreview.ps1` captures Home's jump list in the same checkpoint and writes `docs/images/social-preview.png`, the repository's social preview.

`build/publish.ps1` builds UserHop twice: as a windowed app, `UserHopW.exe`, which it compresses and embeds, then as `UserHop.exe`, a console program whose manifest asks Windows (11 24H2 and later) for no console unless a terminal started it. It also builds `UserHopSignIn.dll`, the C++ credential provider for automatic sign-in in `src/UserHop.SignIn`, with `build/build-signin.ps1`, and embeds it too.

[docs/development-plan.md](docs/development-plan.md) covers the design and decisions.

## Code signing policy

UserHop has applied for free code signing for open source projects: once accepted, free code signing provided by [SignPath.io](https://about.signpath.io), certificate by [SignPath Foundation](https://signpath.org). Until then, releases aren't signed; check them with `gh attestation verify` as described under [Install](#install).

- **Builds:** every release file is built from this repository by the [release workflow](.github/workflows/release.yml) on GitHub Actions, from the tagged commit, and attested by GitHub.
- **Team:** [Ihor Voronin](https://github.com/VoronFX) is the author, reviews every outside contribution before it's merged, and approves each release before it's signed.
- **Privacy:** This program will not transfer any information to other networked systems unless specifically requested by the user or the person installing or operating it. The only connection UserHop makes is the update check, when you ask for it. See the [privacy policy](PRIVACY.md).

## License

[MIT](LICENSE)
