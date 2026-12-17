# UserHop development plan

Goal: switch between signed-in Windows accounts in one click, with no password prompt and no UAC prompt, from an app that is quick to set up on a new machine and that other local users or programs cannot exploit.

## 1. Constraints found so far

- `WTSConnectSession` (what `tscon` wraps) needs **admin rights** even with the correct password: an unelevated call fails with error 5. So some part of the app must run elevated without prompting the user each time.
- Whatever runs elevated must live in a folder that only admins can write to. A folder under `C:\` inherits "Authenticated Users: Modify", so any user can drop a `hostfxr.dll` or `wtsapi32.dll` next to the exe and get code execution with admin rights the next time someone hops.
- The current scheme (a DPAPI `CurrentUser` file per target) can be decrypted by **any program running as the source user**, even unelevated. Windows Credential Manager has the same weakness. It doesn't need a Microsoft account (generic credentials work for local accounts), but `CredRead` works from any unelevated process of that user, so it's not suitable for these passwords.
- `LogonUser` checks a user name and password without admin rights in ~1–20 ms (measured with a local account), so a new password can be validated before it's stored.
- Task Scheduler starts a process in ~50 ms (measured), no slower than a direct start. Speed doesn't favor either mode.

## 2. Architecture

The user picks one of two **modes** per machine at install time. Both share the launcher, shortcuts, icons, authorization rules, the hop itself and the password-changed flow. They differ only in how the elevated part is started and where passwords are stored.

| | **Task mode** (built first) | **Service mode** (later option) |
|---|---|---|
| Elevated part | Scheduled task per source user: "highest privileges", interactive token. Started on demand with the target as a task argument. | LocalSystem service, auto-start, listening on a named pipe |
| Runs as | The source user, elevated | SYSTEM |
| Users without admin rights | Can't use it: their task runs unelevated. The installer detects this and offers service mode. | Supported |
| Who can trigger | Only the task's user (task security descriptor) and admins | Any interactive user; the service checks the caller on every request |
| Passwords | Readable only by Administrators and SYSTEM; encrypted for the source user (see Storage) | Readable only by SYSTEM; encrypted for SYSTEM |
| Changed password | The elevated hop process itself prompts, validates and stores it. No UAC prompt | The client prompts; the service validates and stores it. No UAC prompt |
| Attack surface | Nothing listening; only fixed task arguments | A SYSTEM pipe endpoint reachable by every interactive user |
| Always running | No | Yes (a few MB) |
| Setup | One task per source user, registered by the installer | One service per machine |

Both modes give comparable secrecy: Administrators-only and SYSTEM-only keys both block unelevated programs, and neither stops an attacker who already has admin rights.

**Why task mode first:** it covers admin accounts (the common case for people with several accounts on their own PC), has no listening surface, nothing runs all the time, and it needs less code before a usable release. Service mode adds support for users without admin rights.

**Costs of service mode:**

1. **Bigger attack surface.** A bug in request parsing or authorization becomes a route to SYSTEM.
   - Mitigations: a minimal fixed-size protocol, authorizing the caller before parsing anything else, required-privileges trimming, and testing whether a less privileged service account can call `WTSConnectSession`.
2. **More code:** service lifecycle, IPC, upgrades (the exe is locked while the service runs), and a clear error if the service isn't running.
3. **Adoption friction:** an unsigned SYSTEM service from GitHub is more likely to be flagged by security software or blocked on managed machines.

A purely per-user (portable) install isn't possible securely in either mode, because a user-writable exe that gets elevated without a prompt is the escalation hole described above. Shortcuts, icons, hooks and preferences stay per user.

### Components (one NativeAOT exe, `UserHop.exe`, installed in `%ProgramFiles%\UserHop`)

- **Launcher** (`UserHop.exe hop <user>`): the target of every shortcut. Runs unelevated, has no console, and passes the request to the elevated part for the installed mode.
- **Task-mode worker** (`UserHop.exe task-hop <user>`): what the task runs, elevated, in the user's session.
- **Service** (`UserHop.exe service`): service mode only.
- **Shared core:** authorization, the secret store for the mode, `WTSConnectSession`, error mapping, and the password-changed flow. Both modes call it.
- **Admin commands** (`install [--mode task|service]`, `uninstall`, `config`): relaunch themselves elevated through a UAC prompt.
- **User commands** (`setup`, `password <user>`, `shortcut <user>`, `status`): run unelevated. `password` goes through the elevated part the same way `hop` does.

NativeAOT gives a single file with no .NET runtime to install and ~10–20 ms startup, and there's no `hostfxr.dll` to plant.

### Hop flow

1. The user clicks the shortcut, which runs `UserHop.exe hop alice`.
2. The launcher runs the user's pre-hop hooks, if any, unelevated.
3. The launcher starts the elevated part:
   - **Task mode:** runs the user's task with argument `alice`.
   - **Service mode:** sends `hop alice` over `\\.\pipe\UserHop`.
4. The elevated part authorizes the request (see Security), reads the stored password and calls `WTSConnectSession(target, console)`.
5. Results:
   - **Success:** the screen switches.
   - **Target not signed in:** disconnects the caller's session to the sign-in screen (configurable).
   - **Error 1326 (wrong password):** shows the Windows credential prompt (`CredUIPromptForWindowsCredentials`), saying the stored password was rejected. The new password is checked with `LogonUser`, stored, and the hop retried.
     - In task mode the elevated worker shows the prompt itself.
     - In service mode the launcher shows it and sends the password to the service.

## 3. Storage

Each mode has its own password store. Changing modes removes the old mode's store; passwords are entered again.

| Data | Where | Who can write | Who can read |
|---|---|---|---|
| Passwords, task mode | `HKLM\SOFTWARE\UserHop\Task\<source SID>`, DPAPI-encrypted as the source user | Administrators, SYSTEM | Administrators, SYSTEM; only the source user can decrypt |
| Passwords, service mode | `HKLM\SOFTWARE\UserHop\Service`, DPAPI-encrypted as SYSTEM | SYSTEM | SYSTEM |
| Machine config: mode, allowed hop pairs, behavior options | `HKLM\SOFTWARE\UserHop` | Administrators | Users |
| Per-user prefs and hooks | `HKCU\Software\UserHop` | That user | That user |
| Icons | `%LOCALAPPDATA%\UserHop\icons` | That user | That user |

In task mode, the per-user encryption means another admin who reads the key still can't simply decrypt it. Passwords never leave the elevated part, and no command reads one back.

## 4. Security

- **Binaries:** installed in `%ProgramFiles%`, so only admins can write to them. At startup the process calls `SetDefaultDllDirectories(System32)`, and the assembly gets `DefaultDllImportSearchPaths(System32)`.
- **Authorization of a hop, in both modes:** all of these must hold:
  1. The requester's session is the active console session, so only the person at the keyboard can hop.
     - Task mode: the worker's own session.
     - Service mode: `GetNamedPipeClientSessionId`.
  2. The requester is a configured source user.
  3. The target is allowed for that source.
- **Task mode:**
  - Each task's security descriptor allows only its user, plus Administrators and SYSTEM, to run it.
  - The worker accepts only a configured target name as its argument and rejects anything else.
- **Service mode, pipe:**
  - The service creates it with `FILE_FLAG_FIRST_PIPE_INSTANCE`, and its DACL lets SYSTEM own it and Interactive users connect.
  - The launcher checks that the pipe's server process runs as SYSTEM, so a fake pipe can't capture passwords.
- **Setting a password:** only a password that `LogonUser` accepts is stored, so a requester can store only a password they already know. Failed checks are rate-limited so they can't push the account towards lockout.
- **What a malicious program running as the user can still do:** trigger a hop or a password prompt, which is a nuisance. It can't read passwords. That's an improvement over the current setup.
- **Passwords in memory:** passwords never appear on a command line or in logs. Buffers are cleared after use.
- **Uninstall and mode change:** remove the tasks or the service, plus that mode's secrets.

## 5. Speed

- **Target:** under 50 ms from click until Windows starts switching. The rest is Windows' own display switching.
- **Today:** `schtasks.exe` + Task Scheduler (~50 ms measured) + a JIT-compiled .NET process + `cmd` + `tscon`. The whole chain hasn't been measured.
- **New hop path:** a NativeAOT launcher, then one Task Scheduler start (task mode) or one pipe round-trip (service mode), then `WTSConnectSession`. Starting the task through the Task Scheduler API avoids the `schtasks.exe` console flash.
- **Measurement:** `UserHop.exe hop <user> --timing` reports the time spent in each stage.

## 6. Shortcuts and icons

- `setup`, or `shortcut <user>`, creates `Start Menu\Programs\UserHop\Switch to <user>.lnk` and optionally a desktop shortcut, using `IShellLink`.
  - Windows doesn't allow pinning to the taskbar programmatically, so the user pins it from Start.
  - Each shortcut gets its own AppUserModelID, so pinned shortcuts stay separate on the taskbar.
- **Icon:** the target's account picture, taken from `HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\AccountPicture\Users\<SID>` (sizes 32–448).
  - Decoded with WIC and saved as a multi-size `.ico` (16/24/32/48/256, PNG-compressed), optionally cropped to a circle as Windows shows it.
  - The user can supply a custom icon instead.
- **Optional hotkey:** set the `.lnk` hotkey field (e.g. Ctrl+Alt+1). Windows handles it for Start Menu shortcuts without a background process.

## 7. Distribution

- GitHub Actions builds NativeAOT `win-x64` and `win-arm64` zips with SHA-256 checksums on each tag.
- First run: unzip and run `UserHop.exe install`.
  - It shows one UAC prompt, copies itself to Program Files, and asks for the mode.
  - Task mode is offered when all source users are admins; otherwise service mode.
  - It registers the tasks or the service, then runs `setup` for the current user.
- Building from source: `dotnet publish -c Release -r win-x64` produces the same exe.
- **Later:**
  - A winget manifest.
  - Code signing, to avoid the SmartScreen warning on first run: SignPath Foundation is free for OSS; Azure Trusted Signing is paid.
- **Upgrade:** `install` over an existing install replaces the exe, stopping and restarting the service in service mode. Config and secrets are kept.

## 8. UI

- **Phase 1: CLI plus native Windows dialogs.** These all work with NativeAOT and need no UI framework:
  - Windows credential prompt for passwords.
  - TaskDialog for errors and choices.
- **Later (optional): a setup window.** Pick the mode and targets with their pictures, enter passwords, choose shortcut options. Candidates:
  - **WinUI 3** (Windows App SDK, NativeAOT supported; the most modern look, but adds about 30–50 MB).
  - **WPF with the Fluent theme** (smaller code; needs the .NET Desktop Runtime or a large self-contained build).
  - It would be a separate `UserHop.Setup.exe`, so the hop path stays small.

## 9. Further features (ordered by value)

1. **Hooks:** commands to run before or after a hop, per user, unelevated (e.g. stopping an app that holds a device). Configured in `HKCU`.
2. **`status` / `doctor`:** shows the mode, whether the tasks or the service are present, which users are signed in, whether each stored password still works, and whether the shortcuts point to the installed exe.
3. **Event Log auditing:** source `UserHop`; records who hopped to whom and when, plus failures. Passwords are never logged.
4. **More than two users:** works for any number of hop pairs. With exactly two, a single "Hop" shortcut could toggle to the other user.
5. **Jump list:** one pinned "UserHop" icon whose right-click menu lists all targets.
6. **Target not signed in:** go to the sign-in screen with that user preselected, if Windows offers a way (needs research).

## 10. Risks to verify (spikes)

### Phase 0 results (Windows 10 22H2, one local and one Microsoft account, both admins)

| # | Question | Result |
|---|---|---|
| S1 | Can an admin register a "highest privileges", interactive-token task for **another** user without that user's password, and start it with an argument through the API? | **Yes.** Both tasks registered without passwords and ran elevated in their user's session with the argument passed via `$(Arg0)`. With the DACL `D:P(A;;FA;;;BA)(A;;FA;;;SY)(A;;GRGX;;;<user SID>)`, the user can run their own task from an unelevated process; another user gets `E_ACCESSDENIED` and doesn't even see the task. |
| S2 | Does `LogonUser` accept the local user name plus password for a Microsoft account, offline too? | **Yes, online:** the local user name (`.` or no domain) plus the Microsoft-account password, interactive and network logon types, 7–17 ms. **Offline is untested.** |
| S3 | Do accounts set to Windows Hello only (passwordless) still work? | `DevicePasswordLessBuildVersion` is not set here, so password sign-in stays available. The existing tool already hops to the Microsoft account with its password. `doctor` should read this value and warn when it's 2. |
| S4 | NativeAOT cold start of the launcher | Median start-to-exit of a minimal app: **NativeAOT 13 ms**, JIT 45 ms, ReadyToRun 47 ms. Two process starts per hop in task mode save ~65 ms in total. The current UserHop code publishes as NativeAOT with no warnings: one 1.9 MB exe. |

### Later

| # | Question | Why it matters | When |
|---|---|---|---|
| S2b | `LogonUser` for a Microsoft account while offline | Password validation on a laptop without network | Phase 1 manual test |
| S5 | Does `WTSConnectSession` with a password work from a LocalSystem service, and from a less privileged service account? | Core of service mode | Service-mode phase |
| S6 | Does it work from SYSTEM with an empty password? | Undocumented ("RDP session hijacking"). It would remove stored passwords in service mode, but relies on behavior Microsoft could change and security software may flag. Decide after testing. | Service-mode phase |
| S7 | How do Defender and any work security software react to the task and to the service? | Must not be quarantined | Each mode's phase |

## 11. Phases

0. **Spikes S1–S4.** Done; see results above.
1. **Core and task mode.** Done.
   - Shared core, launcher, task worker, task-mode secret store, `install` / `uninstall` / `password` / `hop`, Event Log.
   - The password prompt for a missing or rejected password came forward from Phase 2: it's the same flow as the first hop.
   - Hook extension point in the launcher: pre-hop and post-hop commands read from `HKCU`, run unelevated. No setup commands for hooks yet.
   - Unit tests for the worker request format, authorization, the task definition and CLI parsing.
   - [Manual test checklist](manual-tests.md). On the development machine, steps 1, 2, 5, 6, 11 and 12 passed, and step 4 passed except the wrong-password case, which wasn't tried.
2. **Setup experience.** Done.
   - `setup [--desktop]`: per-user Start menu shortcuts with round account-picture icons and a distinct AppUserModelID each.
   - `status`, which also covers what `doctor` was meant to do.
   - Stage timings in every "switched" event, plus `hop --timing`. Measured: 15–19 ms of UserHop work in the worker; Windows' own switch takes 1.0–1.1 s.
   - Opt-in `install --add-to-path`.
   - Shortcut hotkeys moved to Phase 5.
3. **Release:** GitHub Actions, zipped builds, README with install steps and the security model, then make the repo public.
4. **Service mode:** spikes S5–S7, the service, pipe protocol, service-mode secret store, and mode switching in `install`.
5. **Extras:** commands to manage hooks, shortcut hotkeys, jump list, toggle shortcut.
6. **Optional GUI** setup window.
