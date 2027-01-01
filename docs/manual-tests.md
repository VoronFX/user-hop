# Manual tests

Run this list before a release, on a machine with two admin accounts, A and B, and a standard account C, all signed in. Check the Application event log (source `UserHop`) after each step.

Most of it is automated, against the published `UserHop.exe` in `artifacts\win-x64\UserHop`:

- `tests/integration/AdminTests.ps1`, run by CI and from any administrator terminal on a PC without UserHop: 1–3, 4 and 14 without the switch, 5 (its targets are standard accounts), 6 without signing in as C (the confirmation answered both ways, and `--run-as me` refused), 15, 16 and 17 from the command line, setting the hotkey in 24, the jump lists' contents in 26, the Install page in 27, 28, 32 with the file kept in use by a UserHop process, the Settings entry's values in 33, 36's console check for the window, 38–40, 44 up to date from the command line and the window, and 49's registration from the command line. Run from the account on screen, it also opens UserHop's windows; CI skips those tests.
- `SwitchingTests.ps1 -Target <B>`, run as administrator as A with B signed in: 4, 8, 10, 11 and 12 (with a SYSTEM task for A instead of C's), 14, 18–21, pressing the hotkey in 24, 25, 29 for an admin (without checking which existing hops are left out), the one-click switch and removing a hop in 30, the piped password in 35, 36 from a terminal, 37, 42 from an administrator terminal, and 45 with a new account, from both task kinds. Hops from both task kinds are checked to show B's desktop, not its lock screen. It asks for B's password once and fills UserHop's prompts with it; the screen switches back and forth for about five minutes.
- `StandardAccountTests.ps1 -Standard <C>`, run as administrator as A with C signed in: 6 after the UAC prompt (the confirmation, C's password prompt on C's own screen, and `status` as C), 9, 11 with C hopping to A, and 22 from C. It needs a VM, since C could read A's password from its prompt there, unless given `-AllowRealPc`.
- `RemoteDesktopTests.ps1 -Target <B> -Outsider <D>`, run as administrator in a Remote Desktop session of A, with B and D signed in at the PC: 22 from both task kinds, and 23.
- `tests/vm/Invoke-VmTests.ps1` runs all four inside a Hyper-V VM, so nothing switches on your own screen. It restores a checkpoint with A on screen and B and C signed in, C outside Remote Desktop Users and serving as D; copies in the release and the tests; and connects to the VM over Remote Desktop when a suite asks. Run it against a Windows 10 VM too, where install adds `UserHopW.exe` on its own; on Windows 11, `-WindowedCopy` makes install add it anyway.
- `-Only <pattern>` runs the tests whose names match, plus the setup tests they build on. After an interrupted run, run a suite with `-Cleanup`. On Windows 11 outside a VM, the suites that type passwords need `-AllowRealPc`: Windows 11 draws the password prompt in its credential broker, which doesn't record which program asked for it.

Still manual: the UAC prompt in 6, 7, 13, a hotkey set in the shortcut's Properties (24), pinning (26), installing from the window (27), the shield for a standard account (29), the rest of 30, 31, the Settings window in 33, 34, the rest of 36 (`UserHop.exe to A` as A), the console flashes in 41, 42 through the administrator prompt and from a standard account, 43, turning automatic sign-in on and off from the window (45, 49), and 46–48 and 50.

## Install

1. In an elevated terminal, with the downloaded file: `.\UserHop-<version>-win-x64.exe install`.
   - Files are in `C:\Program Files\UserHop`; `icacls` shows write access only for Administrators, SYSTEM and TrustedInstaller.
   - Unelevated, `HKLM\SOFTWARE\UserHop` is readable and `HKLM\SOFTWARE\UserHop\Secrets` is not.
   - No task exists in `\UserHop` yet, and `userhop status` shows no hops.
2. Unelevated, `userhop install` refuses and asks for an elevated terminal.
3. `userhop install --add-to-path`: the machine `Path` value is still `REG_EXPAND_SZ`, other entries such as `%SystemRoot%\system32` are unchanged, and `userhop help` works in a newly opened terminal. Running it again doesn't add a second entry.

## Setting up hops

4. As A: `userhop add B`. One UAC prompt creates A's task, which runs as A (`userhop status`: "runs as you"); unelevated, B doesn't see it. The "Switch to B" shortcut has B's round account picture. In the password prompt, a wrong password is rejected with a message; the correct one shows "Password saved". Events: 1004, 1003.
5. As A: `userhop add C` (a one-way hop to a standard account): no UAC prompt this time.
6. As C: `userhop add A`. The UAC prompt asks for an administrator's credentials; after entering A's, a dialog asks "Let C switch users with UserHop?".
   - Answering No creates nothing, shows no error dialog, and `add` says setup was cancelled.
   - Answering Yes creates `\UserHop\<C's SID>` running as SYSTEM. The password prompt for A appears on C's screen; the correct password shows "Password saved". `userhop status` as C says "runs as SYSTEM".
   - `userhop add A --run-as me` as C refuses: standard accounts always use SYSTEM.
7. As B: `userhop add A`, entering A's password. Then `userhop add A --run-as system`: one UAC prompt, `status` says "runs as SYSTEM", and the next hop asks for A's password again. `userhop add A --run-as me` switches back the same way.

## Hops

8. Hop A → B → A with the shortcuts: no prompts. Event 1000 each time, with timings.
9. As C, hop to A with the shortcut: no prompt, the switch is made by SYSTEM. Event 1000 names C as the caller.
10. Change B's password, then hop from A: the prompt says the saved password was rejected; the new one switches. Events: 1004, 1003, 1000.
11. Change A's password, then hop from C (SYSTEM task): C doesn't land on A's desktop with the old password; the prompt says it was rejected and appears on C's screen, and the new one switches. Events: 1004, 1003, 1000.
12. Sign B out, then hop from A to B: the screen goes to the sign-in screen with B selected. Event 1001. Repeat from C's SYSTEM task. Picking A's own tile there returns to A; the sign-in screen after a restart still selects B until someone signs in. With "Interactive logon: Don't display last signed-in" on, B isn't selected.
13. With the network off, run `userhop password B` as A for a Microsoft-account B: the password is accepted and stored.
14. As A, with "Switch to C" pinned to the taskbar: `userhop remove C`. The shortcut, its pin and the icon are gone, the saved password is deleted (event 1007), and `userhop status` (elevated) no longer lists C.
15. Rename B in Computer Management. `userhop status` as A lists the hop under B's new name with its shortcut; the setup window's "Put a shortcut on the desktop" or `userhop hotkey` renames the shortcut file instead of adding a second one. Rename B while B is signed in: a hop from a SYSTEM task still switches to B; from a task running as A, or `userhop to B` as administrator, it goes to the sign-in screen and event 1001 says B was renamed, until B signs out once. `userhop status` without administrator rights shows B as signed out meanwhile.
16. Set up a hop from A to a new account D, then delete D. `userhop status` reports the deleted account; the setup window lists it under "Change or remove a hop" as "Deleted account", and removing it (or `userhop remove <D's SID>`) deletes its shortcut and saved password.

## Refusals

17. In an elevated terminal, `userhop add B`, `userhop remove B` and `userhop hotkey B none` refuse and ask to run without administrator rights. An account with UAC off can still add hops.
18. `userhop to A` as A: "You're already signed in as A."
19. Run A's task with an argument in the wrong format, through the Task Scheduler API: an "unexpected arguments" dialog appears and nothing else happens. Run C's SYSTEM task the same way: no dialog (session 0 has none), and event 1005 records it.
20. Disconnect C's session (switch to A), then as A run C's task from an elevated terminal: `schtasks /run /tn "\UserHop\<C's SID>"`. No dialog appears on A's screen; events 1005 and 1002 record the refusal.
21. As A, with the password prompt of a hop open, click the same shortcut again: no second prompt opens (the task ignores a start while it runs). With "Password saved" or an error dialog open instead, the shortcut switches, and `schtasks /query /tn "\UserHop\<A's SID>"` shows Ready.
22. From a Remote Desktop session of A, a hop to B moves B's session into the Remote Desktop window, showing B's desktop rather than its lock screen, from either task kind; the PC's screen stays locked. With B signed out, it says to connect as B with Remote Desktop.
23. Remote Desktop rights: with an account D outside Remote Desktop Users, signed in at the PC, a hop to D from a Remote Desktop session of A brings D into the connection, from either task kind: Windows doesn't check that group when a session moves.

## Hotkeys, hooks and the jump list

24. As A: `userhop hotkey B Ctrl+Alt+H`. Pressing Ctrl+Alt+H switches to B. `userhop hotkey C Ctrl+Alt+H` refuses because the keys are taken; `userhop hotkey B none` removes them. Setting a key in the shortcut's Properties shows up in `userhop status` run without admin rights.
25. `userhop hook prehop "<command writing a file>"` (with a quoted path containing spaces) and `userhop hook posthop "<another>" --to B`: on a hop to B both run, without admin rights; on a hop to C only the PreHop one. `status` lists them; `... none` removes them.
26. Pin "UserHop" from Start > UserHop. Its right-click menu lists a "Switch to" task per hop, with each target's picture; with no hops it lists none. Pin "Switch to B" too: its right-click menu lists "Switch to" each other hop, a separator and "Open UserHop", which opens the UserHop window; with B the only hop, just "Open UserHop". After `userhop remove C`, neither lists C.

## Setup window

27. On a PC without UserHop, open the downloaded `UserHop-<version>-win-x64.exe`: "Install UserHop?" with the PATH checkbox. Install asks for administrator approval, then opens the installed UserHop. "UserHop" is in Start for every account.
28. The downloaded copy, opened while UserHop is installed, it offers "Reinstall" for the same version, "Update" for a newer one, and "Open the installed UserHop".
29. As A in the installed UserHop: Add a hop lists the other enabled accounts, without A and existing hops. Pick B, tick the desktop checkbox, Set up, Enter the password: both shortcuts exist and the hop works. A standard account's first hop shows the shield and asks an administrator.
30. The main page switches to B in one click; with hops set up, Add a hop is under Manage. Manage > Change or remove a hop: change the password, add a desktop shortcut, remove the hop. Cancel and Esc go back a page; on the main page they close the window.
31. With every account that has hops signed in: Manage > Uninstall UserHop asks for approval, then says UserHop's hops, shortcuts and saved passwords are removed from every account. `C:\Program Files\UserHop` is gone while the window is still open. With one of them signed out, it says that account is cleaned at its next sign-in.
32. With the window open in another account, Update from a newer downloaded copy succeeds; the old program waits in `C:\Windows\Temp` as `UserHop*.old` until the next restart. A copy with a lower version offers only "Open the installed UserHop", and `userhop install` from it refuses.
33. Settings > Apps lists UserHop with its version, publisher and a link to the repo. Its Uninstall opens the window's uninstall confirmation. `winget uninstall --name UserHop` in a normal terminal shows only the administrator prompt: No leaves UserHop installed and winget says uninstalling failed with exit code 3, Yes uninstalls it.

## One-time switches

34. On a PC without UserHop installed, with the downloaded exe saved as `UserHop.exe`, in a normal terminal: `UserHop.exe to B` shows the administrator prompt, then B's password prompt, and switches. Nothing is saved: there's no `HKLM\SOFTWARE\UserHop`. Cancelling either prompt prints "Cancelled.". From standard account C, `userhop to A` works the same way after an administrator approves the prompt.
35. In an administrator terminal: `userhop to B --password <B's password>` switches with no prompts; a wrong password fails with the Windows error. `echo <password> | userhop to B --password -` switches too, and `--password -` without piped input asks without echoing. In a normal terminal `--password` is refused.
36. A shortcut to `UserHop.exe to B` (`UserHopW.exe` on Windows before 11 24H2) switches without a console window: through the task with a hop set up, otherwise as in 34. `UserHop.exe to A` as A says "You're already signed in as A." without an administrator prompt.
37. With A's hop to B set up, `userhop to B --password ...` in an administrator terminal switches once and leaves A's saved password unchanged.

## Uninstall

38. With hops set up by A, B, C and another administrator D, one of them pinned to each account's taskbar, and C and D signed out: in an elevated terminal as A, `userhop uninstall`. It says A and B are cleaned, and C and D when they next sign in. `HKLM\SOFTWARE\UserHop`, the event source and the hop tasks are gone; `C:\Program Files\UserHop` holds only `UserHop.exe`, and `\UserHop` only the task "Uninstall". In A and B, the shortcuts in Start and on the desktop, the pins, the jump lists, `%LocalAppData%\UserHop` and `HKCU\Software\UserHop` are gone.
    - C signs in: within a minute the same is gone there, including the pins, and the program still waits for D.
    - D signs in: the same, and the program, its folder and the task are gone.
    - Repeat, with `userhop uninstall --allow-leftovers` instead: everything is gone at once, except C's pins on Windows 11 and everything of D's. The output names both, and event 1010 says D is an administrator. C then signs in as usual, to the same desktop and settings.
39. Run `userhop uninstall` again: it finishes without errors and removes `C:\Program Files\UserHop` from PATH if it's still there.
40. With every account that has hops signed in, uninstall while UserHop runs in another account (its window open there): the program waits in `C:\Windows\Temp` as `UserHop*.old` until the next restart. The folder is gone, or empty until then if that window was opened from Start, which runs it in that folder. Install again before restarting, then restart: the new install still works.

## Windows 10

41. On Windows 10, install puts `UserHopW.exe` next to `UserHop.exe`. Shortcuts, hotkeys, the jump list and the task run it, and no console window shows. Opening the downloaded exe shows a console window only for a moment, as do its administrator prompts; `UserHop.exe help` in a terminal prints the help.

## Without installing

42. On a PC without UserHop, as admin A in a normal terminal, with the downloaded exe saved as `UserHop.exe`: `UserHop.exe add B` asks for administrator approval, then B's password, and says it's saved. `UserHop.exe to B` then asks only for approval and switches; from an administrator terminal it asks nothing. `UserHop.exe to B --save` saves the password it switched with. `UserHop.exe forget B` deletes the password, and with none left there's no `HKLM\SOFTWARE\UserHop`. From standard account C, `add` and `to --save` are refused after the approval.
43. With a saved password Windows rejects (change B's password), `UserHop.exe to B` asks for the current one, switches and saves it.

## Updates

44. Manage > Check for updates shows a progress bar while it asks GitHub (Cancel goes back), then says UserHop is up to date. With an older build installed (or with a newer release published), it names the newer version, and "Open the download page" opens its release page in the browser. With the network off, it says it couldn't reach GitHub. `userhop update` prints the same. With the window run as administrator, the newer-version page shows the link instead of opening the browser.

## Automatic sign-in

45. As A, Manage > Turn on automatic sign-in: a confirmation, then the administrator prompt; Manage then offers to turn it off, and `userhop status` says it's on. Sign B out and hop from A: the sign-in screen shows briefly, then B's desktop. Event 1009. Repeat from C's SYSTEM task. A hop to an account that never signed in creates its profile.
46. With automatic sign-in on and B signed out, change B's password, then hop from A: the prompt says the saved password was rejected, and the new one signs B in.
47. With automatic sign-in on, nothing else changes: locking and unlocking A, signing in from the sign-in screen, Start > Switch user, and connecting to the PC over Remote Desktop show the usual tiles and no extra one. Over Remote Desktop, a hop to a signed-out account still says to connect as that account. Starting in Safe Mode and signing in works.
48. With `{D42DEC71-630B-4532-A4AF-2C4570016ACC}` in the policy "Exclude credential providers", or with Ctrl+Alt+Del required, a hop to signed-out B ends at B's tile; within a minute, event 1001 says it wasn't signed in automatically. With "Interactive logon: Require Windows Hello for Business or smart card" on, or for a Microsoft-account B with "Only allow Windows Hello sign-in" on, it ends at the tile at once, without asking for a password, and event 1001 names the policy.
49. Manage > Turn off automatic sign-in, or `userhop sign-in off`: a hop to signed-out B ends at B's tile again, and the provider's registry keys are gone. Uninstalling with it on also removes them.
50. Repeat 45 on Windows 10, and on Windows on Arm with the win-arm64 build; there the win-x64 build refuses to turn it on.
