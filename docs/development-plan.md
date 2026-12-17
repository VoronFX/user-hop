# UserHop development plan

Goal: switch between signed-in Windows accounts in one click, with no password prompt and no UAC prompt, from an app that is quick to set up on a new machine and that other local users or programs cannot exploit.

## 1. Constraints

- `WTSConnectSession` (what `tscon` wraps) needs **admin rights** even with the correct password: an unelevated call fails with error 5. So some part of the app must run elevated without prompting the user each time.
- Whatever runs elevated must live in a folder that only admins can write to. A folder under `C:\` inherits "Authenticated Users: Modify", so any user could drop a `hostfxr.dll` or `wtsapi32.dll` next to the exe and get code execution with admin rights the next time someone hops.
- Passwords must not be readable by unelevated programs. A DPAPI `CurrentUser` file and Windows Credential Manager both fail this: any program running as the user can decrypt or read them.
- The elevated worker gets the user's environment variables, which any program running as the user can set. A regular .NET build would load code from `DOTNET_STARTUP_HOOKS`, `CORECLR_PROFILER_PATH` or `DOTNET_ROOT`. The native (NativeAOT) build supports none of these, so it's required, not just faster.

## 2. Design

**Knowing the target's password is the permission to hop.** Anyone who knows it can already sign in as the target, so a hop gives nothing new. There's no user list and no rules: a hop exists once its caller has stored the target's password. One-way hops come naturally. A parent who knows a child's password can hop to the child; the child, not knowing the parent's password, can't hop back.

- **Only admin accounts can hop.** The worker runs elevated as the caller, so the caller must be an admin. Targets can be any account.
- **Each caller has one scheduled task**: "highest privileges", interactive token, runnable only by that caller (DACL `D:P(A;;FA;;;BA)(A;;FA;;;SY)(A;;GRGX;;;<caller SID>)`). It's created through one UAC prompt the first time the caller runs `userhop add`.
- **The worker** (`UserHop.exe worker <op>:<target SID>`) runs in the caller's session, elevated. It accepts only that exact argument format, checks that the caller's session is the one on screen and that the target isn't the caller, then hops, stores a password or forgets one.

### Commands

| Command | Who | What |
|---|---|---|
| `userhop install [--add-to-path]` | Admin, once per PC | Copies the program to Program Files, creates the password key and the event source |
| `userhop add <user> [--desktop]` | Each person who wants to hop | Creates their task if needed (one UAC prompt), the "Switch to <user>" shortcut, and asks for `<user>`'s password |
| `userhop remove <user>` | The caller | Deletes the shortcut and the stored password |
| `userhop password <user>` | The caller | Asks for and stores a new password |
| `userhop status` | Anyone | Checks the installation; elevated, also checks each stored password |
| `userhop hop <user> [--timing]` | The caller | Switches; shortcuts run `UserHop.exe hop <SID>` |
| `userhop uninstall` | Admin | Removes all tasks (listed from Task Scheduler), settings, passwords, the event source and the caller's shortcuts |

### Hop flow

1. The shortcut runs `UserHop.exe hop <target SID>` (unelevated, no window).
2. The launcher runs the user's PreHop hook, if any, then starts the caller's task with `hop:<target SID>`.
3. The worker finds the target's session, reads the stored password and calls `WTSConnectSession(target, console)`.
   - **Target not signed in:** the caller's session is disconnected to the sign-in screen.
   - **No stored password, or Windows rejects it:** the worker shows the Windows credential prompt, checks the new password with `LogonUser`, stores it and retries.

## 3. Storage

| Data | Where | Who can write | Who can read |
|---|---|---|---|
| Passwords | `HKLM\SOFTWARE\UserHop\Secrets\<caller SID>`, one value per target, DPAPI-encrypted as the caller with the target SID in the entropy | Administrators, SYSTEM | Administrators, SYSTEM; only the caller can decrypt |
| Machine config: install folder | `HKLM\SOFTWARE\UserHop` | Administrators | Users |
| Shortcut record, hooks | `HKCU\Software\UserHop` | That user | That user |
| Icons | `%LOCALAPPDATA%\UserHop\Icons` | That user | That user |

## 4. Security

- **Binaries** in `%ProgramFiles%`, writable only by admins. Each process calls `SetDefaultDllDirectories(System32)`, and P/Invokes load only from System32.
- **Task access:** only the caller (plus Administrators and SYSTEM) can see and run their task.
- **Worker input:** one strictly parsed argument; canonical SIDs only.
- **Passwords:** only passwords that `LogonUser` accepts are stored. At most three attempts per prompt, so a stuck prompt can't lock the account out. Passwords never appear on a command line or in logs, and buffers are wiped after use.
- **What a malicious program running as the user can do:** trigger a hop or a password prompt (a nuisance). It can't read stored passwords.

## 5. Speed

Measured on the development PC: the launcher takes ~13 ms, Task Scheduler adds ~0–10 ms, and the worker ~30 ms before Windows switches. Windows' own switch takes 1.0–1.3 s, so UserHop adds about 5%. Every "switched" event in the Application log records the worker's stage timings; `hop --timing` prints the launcher's.

## 6. Distribution

- GitHub Actions builds NativeAOT `win-x64` and `win-arm64` zips with SHA-256 checksums on each tag.
- First run: unzip, run `userhop install` as admin, then `userhop add <user>` from each account that hops.
- Building from source: `build/publish.ps1` (needs the VS C++ build tools for NativeAOT).
- **Later:** a winget manifest; code signing to avoid the SmartScreen warning (SignPath Foundation is free for OSS; Azure Trusted Signing is paid).

## 7. Decisions and what was dropped

| Option | Outcome | Why |
|---|---|---|
| Service mode (SYSTEM service + named pipe) | Dropped | Its advantages disappeared: no speed gain (Task Scheduler adds ~0–10 ms), one install already covers everyone, password changes need no UAC prompt in task mode. Only "standard accounts can hop" remained, at the cost of a SYSTEM endpoint reachable by every user. |
| Switching from SYSTEM with an empty password (spike S6) | Dropped | It's the "session hijacking" technique malware uses; security software flags it and it relies on undocumented behavior. |
| User list and hop rules | Replaced by "password = permission" | Simpler, and one-way hops follow from who knows which password. |
| Tasks for every admin at install | Dropped | Tasks are created on a caller's first `add`. |
| Standard accounts as callers | Not supported | Would need a per-caller SYSTEM task and a prompt helper in the caller's session. Revisit only on real demand. |
| Regular (non-native) .NET build | Rejected | 4–5x slower start-up, and environment variables could load code into the elevated worker (see Constraints). |

## 8. Spike results (Windows 10 22H2, one local and one Microsoft account, both admins)

| # | Question | Result |
|---|---|---|
| S1 | Can an admin register a "highest privileges", interactive-token task for another user without their password, and start it with an argument? | Yes. The task runs elevated in its user's session with `$(Arg0)`; other users get `E_ACCESSDENIED` and don't see it. |
| S2 | Does `LogonUser` accept the local user name plus a Microsoft-account password? | Yes online, 7–17 ms. Offline is still untested (manual test 10). |
| S3 | Windows Hello-only (passwordless) Microsoft accounts | Not enabled here. `status` warns when `DevicePasswordLessBuildVersion` is 2. |
| S4 | NativeAOT start-up | 13–19 ms vs 45–90 ms for JIT, ReadyToRun or self-contained builds. |

## 9. Phases

0. **Spikes.** Done.
1. **Core and task mode.** Done.
2. **Setup experience:** shortcuts with round account-picture icons, `status`, hop timings, `install --add-to-path`. Done.
3. **Password-based hops:** `add` / `remove`, tasks created on first `add`, no user list. Done.
4. **Extras:** commands to manage hooks, shortcut hotkeys, jump list, a "toggle" shortcut for two-account setups.
5. **Optional setup window** (WinUI 3, which supports NativeAOT).
6. **Release prep:** version number, README, license, GitHub Actions workflows, security review, remaining manual tests.
7. **Publish:** commit email and license decisions, public repo, first release, install on the second PC.
