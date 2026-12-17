# Manual tests

Real hops can't run in automated tests: they switch the screen and need real passwords. Run this list before a release, on a machine with two admin accounts, A and B, and a standard account C, all signed in. Check the Application event log (source `UserHop`) after each step.

## Install

1. In an elevated terminal, in the release folder: `userhop install`.
   - Files are in `C:\Program Files\UserHop`; `icacls` shows write access only for Administrators, SYSTEM and TrustedInstaller.
   - Unelevated, `HKLM\SOFTWARE\UserHop` is readable and `HKLM\SOFTWARE\UserHop\Secrets` is not.
   - No task exists in `\UserHop` yet, and `userhop status` shows no hops.
2. Unelevated, `userhop install` refuses and asks for an elevated terminal.
3. `userhop install --add-to-path`: the machine `Path` value is still `REG_EXPAND_SZ`, other entries such as `%SystemRoot%\system32` are unchanged, and `userhop help` works in a newly opened terminal. Running it again doesn't add a second entry.

## Setting up hops

4. As A: `userhop add B`. One UAC prompt creates A's task, which runs as A (`userhop status`: "runs as you"); unelevated, B doesn't see it. The "Switch to B" shortcut has B's round account picture. In the password prompt, a wrong password is rejected with a message; the correct one shows "Password saved". Events: 1004, 1003.
5. As A: `userhop add C` (a one-way hop to a standard account): no UAC prompt this time.
6. As C: `userhop add A`. The UAC prompt asks for an administrator's credentials; after entering A's, a dialog asks "Let C switch users with UserHop?".
   - Answering No creates nothing, and `add` reports that it couldn't set up the task.
   - Answering Yes creates `\UserHop\<C's SID>` running as SYSTEM. The password prompt for A appears on C's screen; the correct password shows "Password saved". `userhop status` as C says "runs as SYSTEM".
   - `userhop add A --as-me` as C refuses: standard accounts always use SYSTEM.
7. As B: `userhop add A`, entering A's password. Then `userhop add A --system`: one UAC prompt, `status` says "runs as SYSTEM", and the next hop asks for A's password again. `userhop add A --as-me` switches back the same way.

## Hops

8. Hop A → B → A with the shortcuts: no prompts. Event 1000 each time, with timings.
9. As C, hop to A with the shortcut: no prompt, the switch is made by SYSTEM. Event 1000 names C as the caller.
10. Change B's password, then hop from A: the prompt says the stored password was rejected; the new one switches. Events: 1004, 1003, 1000. Repeat from a SYSTEM task (C to A after changing A's password): the prompt appears on C's screen.
11. Sign B out, then hop from A to B: the screen goes to the sign-in screen. Event 1001. Repeat from C's SYSTEM task.
12. With the network off, run `userhop password B` as A for a Microsoft-account B: the password is accepted and stored.
13. As A: `userhop remove C`. The shortcut and icon are gone, the stored password is deleted (event 1007), and `userhop status` (elevated) no longer lists C.

## Refusals

14. `userhop to A` as A: "You're already signed in as A."
15. Run A's task with an argument in the wrong format, through the Task Scheduler API: an "unexpected arguments" dialog appears and nothing else happens. Run C's SYSTEM task the same way: no dialog (session 0 has none), and event 1005 records it.
16. From a Remote Desktop session of A, a hop to B moves B's session into the Remote Desktop window, and the PC's screen stays locked. With B signed out, it says to connect as B with Remote Desktop. Optionally, with a standard account D outside Remote Desktop Users, signed in at the PC: note whether a hop to D over Remote Desktop is refused by Windows.

## Hotkeys, hooks and the jump list

17. As A: `userhop hotkey B Ctrl+Alt+H`. Pressing Ctrl+Alt+H switches to B. `userhop hotkey C Ctrl+Alt+H` refuses because the keys are taken; `userhop hotkey B none` removes them. Setting a key in the shortcut's Properties shows up in `userhop status`.
18. `userhop hook prehop "<command writing a file>"` and `userhop hook posthop "<another>" --to B`: on a hop to B both run, without admin rights; on a hop to C only the PreHop one. `status` lists them; `... none` removes them.
19. Pin "UserHop" from Start > UserHop. Its right-click menu lists a "Switch to" task per hop, with each target's picture; with no hops it lists none.

## Setup window

20. On a PC without UserHop, open `UserHop.exe` from the unzipped release: "Install UserHop?" with the PATH checkbox. Install asks for administrator approval, then opens the installed UserHop. "UserHop" is in Start for every account.
21. Opened from the release folder while installed, it offers "Update" and "Open the installed UserHop".
22. As A in the installed UserHop: Add a hop lists the other enabled accounts, without A and existing hops. Pick B, tick the desktop checkbox, Set up, Enter the password: both shortcuts exist and the hop works. A standard account's first hop shows the shield and asks an administrator.
23. The main page switches to B in one click. Change or remove a hop: change the password, add a desktop shortcut, remove the hop. Cancel and Esc go back a page; on the main page they close the window.
24. Uninstall from the window asks for approval, then reports the folder is deleted at the next restart.
25. With the window open in another account, Update from a newer release folder succeeds; `C:\Program Files\UserHop` holds a `*.old` file until the next restart. A copy with a lower version offers only "Open the installed UserHop", and `userhop install` from it refuses.
26. Settings > Apps lists UserHop with its version. Its Uninstall opens the window's uninstall confirmation.

## One-time switches

27. On a PC without UserHop installed, from the unzipped release in a normal terminal: `userhop to B` shows the administrator prompt, then B's password prompt, and switches. Nothing is saved: there's no `HKLM\SOFTWARE\UserHop`. Cancelling either prompt prints "Cancelled.". From standard account C, `userhop to A` works the same way after an administrator approves the prompt.
28. In an administrator terminal: `userhop to B --password <B's password>` switches with no prompts; a wrong password fails with the Windows error. `echo <password> | userhop to B --password -` switches too, and `--password -` without piped input asks without echoing. In a normal terminal `--password` is refused.
29. A shortcut to `UserHop.exe to B` switches without a console window: through the task with a hop set up, otherwise as in 27. `UserHop.exe to A` as A says "You're already signed in as A." without an administrator prompt.
30. With A's hop to B set up, `userhop to B --password ...` in an administrator terminal switches once and leaves A's stored password unchanged.

## Uninstall

31. In an elevated terminal: `userhop uninstall`. All tasks in `\UserHop`, `HKLM\SOFTWARE\UserHop` and the event source are gone, along with the current user's shortcuts. `C:\Program Files\UserHop` is gone, or scheduled for deletion at restart when uninstall ran from it.
