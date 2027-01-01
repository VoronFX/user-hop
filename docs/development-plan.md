# UserHop development plan

Goal: switch between signed-in Windows accounts in one click, with no password prompt and no UAC prompt, from an app that is quick to set up on a new machine and that other local users or programs cannot exploit.

## 1. Constraints

- `WTSConnectSession` (what `tscon` wraps) needs **admin rights** even with the correct password: an unelevated call fails with error 5. So some part of the app must run elevated without prompting the user each time.
- Whatever runs elevated must live in a folder that only admins can write to. A folder under `C:\` inherits "Authenticated Users: Modify", so any user could drop a `hostfxr.dll` or `wtsapi32.dll` next to the exe and get code execution with admin rights the next time someone hops.
- Passwords must not be readable by unelevated programs. A DPAPI `CurrentUser` file and Windows Credential Manager both fail this: any program running as the user can decrypt or read them.
- A worker running as the user gets the user's environment variables, which any program running as the user can set. A regular .NET build would load code from `DOTNET_STARTUP_HOOKS`, `CORECLR_PROFILER_PATH` or `DOTNET_ROOT`. The native (NativeAOT) build supports none of these, so it's required, not just faster.

## 2. Design

**Knowing the target's password is the permission to hop.** Anyone who knows it can already sign in as the target, so a hop gives nothing new. There's no user list and no rules: a hop exists once its caller has stored the target's password. One-way hops come naturally. A parent who knows a child's password can hop to the child; the child, not knowing the parent's password, can't hop back.

- **Each caller has one scheduled task**, runnable only by that caller (DACL `D:P(A;;FA;;;BA)(A;;FA;;;SY)(A;;GRGX;;;<caller SID>)`). It's created through one UAC prompt the first time the caller runs `userhop add`, in one of two kinds:

  | Kind | Who | How it runs | Worker arguments |
  |---|---|---|---|
  | **As the caller** | Admins, the default (`--run-as me`) | Interactive token, highest privileges, in the caller's session | `worker <op>:<target SID>` |
  | **As SYSTEM** | Standard accounts always; admins with `--run-as system` | Session 0. An admin approves it once; for another account, after a dialog naming that account. | `worker <caller SID> <op>:<target SID>`; the caller is fixed when the task is created, since a SYSTEM process can't tell who started it |

- **The worker** accepts only those exact argument formats, and the form must match its identity: a SYSTEM worker requires the caller argument, a worker running as the caller rejects it. It checks that the caller's session is active (on this PC's screen or over Remote Desktop) and that the target isn't the caller, then hops, stores a password or forgets one.
- **A SYSTEM worker can't show windows** (session 0 has no visible desktop). It starts `UserHop.exe ui` in the caller's session as the caller, writes one request to its standard input and reads the answer from its standard output: a password, or nothing for messages. The pipes are anonymous; nothing listens.
- **Changing a caller's task kind clears their saved passwords:** the new identity can't decrypt the old ones.

### Commands

| Command | Who | What |
|---|---|---|
| `userhop install [--add-to-path]` | Admin, once per PC | Copies the program to Program Files, creates the password key and the event source |
| `userhop add <user> [--desktop] [--run-as me\|system]` | Each person who wants to hop | Creates their task if needed (one UAC prompt), the "Switch to <user>" shortcut, and asks for `<user>`'s password. The option changes the task kind. Without an installation, only saves the password, for switching as administrator (administrators only). |
| `userhop remove <user>`, alias `forget` | The caller | Deletes the shortcut and the saved password; without an installation, only the saved password |
| `userhop password <user>` | The caller | Asks for and stores a new password |
| `userhop status` | Anyone | Checks the installation; elevated, also checks each saved password |
| `userhop update` | Anyone | Asks GitHub's API for the latest release (WinHTTP, the system proxy) and says whether it's newer; the window's Manage > Check for updates does the same. UserHop's only network access, and only on request. Windows' automatic proxy detection may fetch a WPAD script for it, as for any WinHTTP request |
| `userhop to <user> [--save] [--timing] [--password <pw> \| -]`, alias `hop` | The caller | Switches through the caller's task; shortcuts run `hop <SID>`, an argument kept stable so taskbar pins keep working. Without a hop set up, or with `--password` or `--save`, switches as administrator like `tscon`, no install needed: with the administrator's saved password, or one given now; `--save` saves it; `-` reads it from piped input or an unechoed prompt. Without an admin terminal it elevates itself (`UserHopW.exe` from an installation that has it) with `once <SID>`, which asks for the password itself |
| `UserHop.exe to <user>` | The caller | The same from your own shortcuts and scripts, with no console window (`UserHopW.exe` on Windows before 11 24H2); errors show in a dialog |
| `userhop hotkey <user> <keys \| none>` | The caller | Sets the hotkey on the Start menu shortcut (also `add --hotkey`) |
| `userhop hook <prehop \| posthop> <command \| none> [--to <user>]` | The caller | Commands run before or after a hop, unelevated: for every hop, or only for one target |
| `userhop sign-in <on \| off>` | Admin, per PC | Registers or unregisters `UserHopSignIn.dll` as a credential provider; see Hop flow. Also Manage > Turn on/off automatic sign-in. Off after install |
| `userhop uninstall [--allow-leftovers] [--quiet]` | Admin | Deletes settings, saved passwords, the event source and all hop tasks (listed from Task Scheduler), and every account's hops: of accounts that are signed in at once, of the others when they next sign in (see Security). `--allow-leftovers` doesn't wait for them. The window and Settings do the same as without options. `--quiet` is the entry's `QuietUninstallString`, which winget runs without admin rights: it asks for them itself, shows nothing else, and logs errors as event 1011 |

### Hop flow

1. The shortcut runs `UserHop.exe hop <target SID>` (`UserHopW.exe` on Windows before 11 24H2; unelevated, no window).
2. The launcher runs the user's PreHop hook, if any, then starts the caller's task with `hop:<target SID>`.
3. The worker finds the target's session, reads the saved password and calls `WTSConnectSession(target, caller's session)`: onto the screen, or into the caller's Remote Desktop connection, where the PC's screen stays locked. Into a Remote Desktop connection, a SYSTEM worker makes that call as the caller: called as SYSTEM, Windows skips the password and leaves the target's session on its lock screen. If Windows doesn't let the caller make the call, SYSTEM makes it after all and event 1008 says so.
   - Remote Desktop rights are Windows' to enforce, and Windows checks them when someone signs in, not when a session moves. So a hop brings in an account outside Remote Desktop Users, or one denied "log on through Remote Desktop Services": the policy denies signing in, not using a signed-in session, and the hop still needs the account's password. Decided to leave it that way.
   - **Target not signed in:** the caller's session is disconnected to the sign-in screen, with the target selected: UserHop sets the sign-in screen's last signed-in user (`HKLM\...\Authentication\LogonUI`, `LastLoggedOnUserSID` selects the tile). The selection stays until someone signs in. Skipped when "Don't display last signed-in" is on, for accounts hidden from the sign-in screen, and for SIDs that aren't user accounts. Windows' automatic sign-in (`AutoAdminLogon`) doesn't apply on a switch, so signing the target in needs a credential provider.
   - **Automatic sign-in**, when an admin turned it on: with the console as the destination, the worker checks the saved password with `LogonUser` (or asks for one), opens a pipe with a random name, `\\.\pipe\UserHop.SignIn.<32 hex digits>` (first instance, local only, DACL for SYSTEM alone), writes the name with its own process ID and creation time to `HKLM\SOFTWARE\UserHop\SignIn`, which only administrators and SYSTEM can change, then disconnects to the sign-in screen as above. LogonUI loads `UserHopSignIn.dll` (C++, static CRT, no other dependencies), which for `CPUS_LOGON` in the console session reads the name, connects allowing the server only identification-level impersonation, checks that the server is that process (so a reused process ID can't serve a name a stopped worker left behind) and the installed `UserHop.exe` or `UserHopW.exe` running elevated, and reads the domain, user name and password. The worker sends them only to `LogonUI.exe` in the new console session (another client is disconnected, and the worker waits again), and only while the target is still signed out. The provider reports one credential marked for automatic sign-in, packs it as `KERB_INTERACTIVE_UNLOCK_LOGON` for Negotiate, answers the worker with one byte, and only if that succeeds hands it to Windows; then it wipes it. So a request the worker gave up on is never used, and the provider also drops one after 30 seconds. The pipe waits 20 seconds for LogonUI and 30 for the answer; then, or after any failure, the hop has ended at the target's tile as without automatic sign-in.
   - Skipped, ending at the tile, where Windows allows only Windows Hello or smart cards: `scforceoption` (checked by the worker and the provider), and for Microsoft accounts (`NetUserGetInfo` level 24) `DevicePasswordLessBuildVersion` 2. Windows refuses password logons under the first anyway (tested); the second it enforces only by hiding the password provider. The worker logs event 1009 once the target's session appears, or 1001 with the reason. Not for Remote Desktop: a caller there is told to connect as the target. The password goes from the worker to LogonUI only through the pipe, never through the registry or a file.
   - **No saved password, or Windows rejects it:** the worker shows the Windows credential prompt, checks the new password with `LogonUser`, stores it and retries.
   - **SYSTEM tasks** check the saved password with `LogonUser` before switching: as SYSTEM, `WTSConnectSession` ignores the password, so without the check a changed password wouldn't stop the hop.

## 3. Storage

| Data | Where | Who can write | Who can read |
|---|---|---|---|
| Passwords | `HKLM\SOFTWARE\UserHop\Secrets\<caller SID>`, one value per target, DPAPI-encrypted with the caller and target SIDs in the entropy: as the caller (by their task, or elevated without installing), or as SYSTEM for SYSTEM tasks | Administrators, SYSTEM | Administrators, SYSTEM; only the caller can decrypt, or for SYSTEM tasks SYSTEM, which any admin can run as |
| Machine config: install folder | `HKLM\SOFTWARE\UserHop` | Administrators | Users |
| Hop record: targets, per-target hooks (`Hops\<target SID>`); hooks for every hop; created shortcuts | `HKCU\Software\UserHop` | That user | That user |
| Icons | `%LOCALAPPDATA%\UserHop\Icons` | That user | That user |

## 4. Security

- **Binaries** in `%ProgramFiles%`, writable only by admins. Each process calls `SetDefaultDllDirectories(System32)`, and P/Invokes load only from System32.
- **Task access:** only the caller (plus Administrators and SYSTEM) can see and run their task.
- **Worker input:** strictly parsed arguments: the request, and for SYSTEM tasks the caller's SID fixed when the task was created; canonical SIDs only.
- **Passwords:** only passwords that `LogonUser` accepts are stored. At most three attempts per prompt, so a stuck prompt can't lock the account out. Passwords never appear on a command line or in logs, and buffers are wiped after use.
- **What a malicious program running as the user can do:** trigger a hop or a password prompt (a nuisance). It can't read saved passwords. It can change the user's hooks, so hooks never run as administrator: from an administrator terminal, they start with the token of the user's unelevated Explorer, or not at all.
- **Automatic sign-in** puts UserHop code into LogonUI, where a crash would break every sign-in, so it's opt-in per PC and the provider is small and fails closed: any error, missing request or unexpected server means no credential, and the sign-in screen looks as without it. Planting a request takes an elevated process in Program Files and a password Windows accepts, so it gains nothing over signing in. Admins can exclude it with the "Exclude credential providers" policy; LogonUI loads only the build for Windows' own processor, so the x64 build refuses to turn it on under Windows on Arm.
- **Uninstall cleans every account as that account.** Shortcuts, icons, jump lists, taskbar pins and hop records are in folders and registry keys the account's own programs can turn into links, so no elevated process touches them. A SYSTEM task, which only administrators can start, runs `remove-hops` in the session of each account that has a hop task, or whose profile has hop shortcuts, icons or pins, without administrator rights also where UAC is off.
- **Accounts that aren't signed in are cleaned when they next sign in.** The task then stays as `finish-uninstall <last day>` with `UserHop.exe`, and runs 30 seconds after anyone signs in, when their taskbar is there. It keeps no list: each time, it looks at the profiles again. When no enabled account has anything left, or on the last day, after 30 days, it deletes the program and itself. Installing UserHop again deletes the task, which also stops a run of it that hangs from removing the new program. Everything else, above all the passwords, is deleted at once.
- **`--allow-leftovers` signs local standard accounts in without their password** (`LsaLogonUser` with `MSV1_0_S4U_LOGON`, as Windows' OpenSSH server does for key logins) and loads their profile, unless another program has its registry file open: Windows would then set the profile aside. Administrators are refused. Their sign-in has full rights, and while that token can be limited, the limited one would share its logon session with the full one, unlike under UAC. On Windows 11 (26300), such an account's pins stay, because Windows unpins only through its running Explorer. Accounts that aren't cleaned are named, with the reason in event 1010.
- **Without installing:** an administrator can save passwords for switching as administrator. Only a process they elevated, running as the account signed in to the session, reads or writes them; nothing stays elevated between uses. A program running as the user could replace the downloaded exe before the next approved elevation, which is why installing stays the recommendation for daily use.

## 5. Speed

Measured on the development PC: the launcher takes ~13 ms, Task Scheduler adds ~0–10 ms, and the worker ~30 ms before Windows switches. Windows' own switch takes 1.0–1.3 s, so UserHop adds about 5%. Every "switched" event in the Application log records the worker's stage timings; `to --timing` prints the launcher's.

## 6. Distribution

- GitHub Actions: CI builds, checks formatting and runs the tests on each push to `main` and each pull request. A `v*` tag matching `<Version>` creates a draft release, with the notes from `docs/release-notes/<version>.md`, one NativeAOT exe each for `win-x64` and `win-arm64`, `SHA256SUMS.txt` and a build provenance attestation for each exe (`gh attestation verify`); ARM64 is cross-compiled on the x64 runner. Actions are pinned to commit SHAs; building and testing run with a read-only token, and only the final job, which runs no build code, can write, sign and publish.
- **One file:** `UserHop.exe` is a console program whose manifest sets `consoleAllocationPolicy` to `detached`: from a terminal it prints and the terminal waits for it; from a shortcut, a task or the administrator prompt it gets no console (tested on 26300 for each way UserHop is started). It decides by whether a console or redirected output is attached: with one, it prints; without, errors show in dialogs, and status and help show their text in one. Windows before 11 24H2 ignores the setting, so the release build embeds `UserHopW.exe`, the same program built as a windowed app (Deflate-compressed, about 1.5 MB), and install writes it there; shortcuts, the jump list and the tasks then run it. An installation that has it keeps it across updates. Elsewhere on such Windows, `UserHop.exe` closes the console Windows gave it at once, so it shows only for a moment. Considered: carrying the console program inside a windowed one, which needs both files even to use from a terminal; and a tiny windowed launcher instead of a whole second build, which adds a process to every hop.
- First run: open the downloaded exe, which offers to install (or run `userhop install` as admin). Each account that hops then opens UserHop from Start, or runs `userhop add <user>`. Without installing, it switches as administrator, and `add`, `forget` and `to --save` manage saved passwords for that.
- Building from source: `build/publish.ps1` (needs the VS C++ build tools for NativeAOT). It builds the windowed copy first, then `UserHop.exe` with the copy embedded.
- Updates: opening a newer `UserHop.exe` offers Update, keeping hops, shortcuts and passwords; older copies are refused. Files in use move to `C:\Windows\Temp` and are deleted at the next restart; a user's own Temp folder would let an unelevated program swap them for links before then. The version is recorded in the Settings > Apps entry, which also uninstalls.
- **Later:** a winget manifest (`winget upgrade` then works with no updater in UserHop); after Check for updates, downloading the release and checking its SHA-256 and signature instead of opening the release page.
- **Signing (after v0.1.0):** unsigned downloads show "Windows protected your PC" and an unknown publisher at every administrator prompt. Signing names the publisher and lets SmartScreen reputation carry over between releases; no certificate gives instant SmartScreen trust since 2024. Options, checked December 2026:
  - **SignPath Foundation:** free for open source. The publisher shown is "SignPath Foundation". Needs an existing release, a verifiable reputation for downloadable programs, builds from the public repository, a manual approval per release, MFA, and a "Code signing policy" section with their attribution. Acceptance isn't guaranteed. First choice: it fits the release workflow.
  - **Certum Open Source (cloud):** €49/year, issued to the developer by name ("Open Source Developer"), for open-source, non-commercial software. Its key is in a cloud store unlocked from a phone app, so signing would run on a PC, not in GitHub Actions, and the attestation would have to cover the signed file. Fallback if SignPath declines.
  - **Not chosen:** Azure Artifact Signing ($9.99/month; individuals only in the USA and Canada), commercial OV certificates ($150–300/year; same SmartScreen behavior as Certum), EV ($400+/year; no longer bypasses SmartScreen).
  - Either way, the build signs `UserHopW.exe` and `UserHopSignIn.dll` before embedding them, then `UserHop.exe`. The DLL matters most: LogonUI loads it into every sign-in.
- **Microsoft Store: not now.** An MSIX package can't clean up tasks and passwords on uninstall, and its install folder changes with each version. Listing our own installer needs a paid certificate and adds only discoverability.

## 7. Decisions and what was dropped

| Option | Outcome | Why |
|---|---|---|
| Service mode (SYSTEM service + named pipe) | Dropped | Its advantages disappeared: no speed gain (Task Scheduler adds ~0–10 ms), one install already covers everyone, password changes need no UAC prompt in task mode. Only "standard accounts can hop" remained, at the cost of a SYSTEM endpoint reachable by every user. |
| Switching from SYSTEM with an empty password (spike S6) | Dropped | It's the "session hijacking" technique malware uses; security software flags it and it relies on undocumented behavior. |
| User list and hop rules | Replaced by "password = permission" | Simpler, and one-way hops follow from who knows which password. |
| Tasks for every admin at install | Dropped | Tasks are created on a caller's first `add`. |
| Tasks that run as an approving admin instead of SYSTEM | Rejected | Interactive tokens need the admin signed in, stored-password tasks break on every password change, and S4U logons can't use DPAPI. No security gain over SYSTEM. |
| Leaving other accounts' shortcuts at uninstall, as most programs leave other accounts' settings | Dropped | Those are settings; these are dead shortcuts on desktops and taskbars. The usual reason to keep them, a later reinstall, doesn't apply: uninstall deletes the passwords and tasks they need. |
| Cleaning all accounts at uninstall by signing them in without their password | Kept only for `--allow-leftovers`, and only for standard accounts | It can't unpin on Windows 11, doesn't work for domain accounts, and a security review questioned it for administrators (see Security). Waiting for the next sign-in covers all of them, at the price of a program and a task that stay for up to 30 days. |
| Regular (non-native) .NET build | Rejected | 4–5x slower start-up, and environment variables could load code into the elevated worker (see Constraints). |

## 8. Spike results (Windows 10 22H2, one local and one Microsoft account, both admins)

| # | Question | Result |
|---|---|---|
| S1 | Can an admin register a "highest privileges", interactive-token task for another user without their password, and start it with an argument? | Yes. The task runs elevated in its user's session with `$(Arg0)`; other users get `E_ACCESSDENIED` and don't see it. |
| S2 | Does `LogonUser` accept the local user name plus a Microsoft-account password? | Yes online, 7–17 ms. Offline is still untested (manual test 13). |
| S3 | Windows Hello-only (passwordless) Microsoft accounts | Not enabled here. `status` warns when `DevicePasswordLessBuildVersion` is 2. |
| S4 | NativeAOT start-up | 13–19 ms vs 45–90 ms for JIT, ReadyToRun or self-contained builds. |

## 9. Phases

0. **Spikes.** Done.
1. **Core and task mode.** Done.
2. **Setup experience:** shortcuts with round account-picture icons, `status`, hop timings, `install --add-to-path`. Done.
3. **Password-based hops:** `add` / `remove`, tasks created on first `add`, no user list. Done.
4. **SYSTEM tasks:** standard accounts can hop; admins can opt in with `--run-as system` and back with `--run-as me`. Done, and tested with a real standard account in a VM (StandardAccountTests).
5. **Extras.** Done.
   - Shortcut hotkeys (`add --hotkey`, `hotkey`), set on the Start menu shortcut, where Windows listens for them. The shortcut is the only record, so a key changed in its Properties counts too. The same keys in two accounts act as a toggle, so no separate toggle shortcut.
   - `hook` command with hooks for every hop and per target.
   - A "UserHop" Start shortcut with its own AppUserModelID: pinned, its jump list has a "Switch to" task per hop. Each hop shortcut has its own ID too, and its jump list has a "Switch to" task per other hop and "Open UserHop".
   - An app icon, drawn by `build/draw-icon.ps1`.
   - Tested live: hotkey, every-hop hook, jump list.
6. **Setup window**, in UserHop.exe as task dialog pages, so it adds nothing to install and stays native. Done.
   - Opened from anywhere but the install folder, it offers to install or update from the opened file.
   - Installed, it opens from a "UserHop" shortcut that install puts in every account's Start. It lists the account's hops to switch with one click, and adds, changes and removes hops, and uninstalls. Clicking "UserHop" always opens it, so a one-hop account isn't switched away by surprise; "Switch to" shortcuts, hotkeys and the jump list switch directly.
   - Hotkeys stay in the shortcut's Properties: task dialogs have no text box.
   - Considered: WinUI 3 or .NET WPF need a runtime Windows doesn't ship; .NET Framework 4.8 WPF ships with Windows but looks dated.
7. **Release prep:** the manual tests not yet automated (see docs/manual-tests.md). Done: suites for a real standard account and for Remote Desktop, and a runner that runs every suite inside a Hyper-V VM. Done: integration tests that install, set up hops and switch for real, also run in CI without switching. Done: version number (0.1.0, in `Directory.Build.props`), the Settings > Apps entry, updates that replace files in use, README, MIT license, GitHub Actions workflows, a security review and a code quality review by separate sessions, with their findings fixed. The console app and the windowed app became one `UserHop.exe` (see Distribution), with `hop` and `forget` as aliases of `to` and `remove`. Stays on .NET 11.
8. **Publish:** public repository and first release.
9. **Automatic sign-in** (0.2): a credential provider signs in an account a hop finds signed out, opt-in per PC. Spiked first with the password in the registry; built with the pipe instead, after the security review.
10. **Clean uninstall** (0.3): uninstalling removes every account's hops, as each account; those that aren't signed in are cleaned when they next sign in, or left with `--allow-leftovers`. `--quiet` for winget. Tested in VMs with four accounts, signed in and out. After a code review and a security review by separate sessions, administrators are no longer signed in without their password.
