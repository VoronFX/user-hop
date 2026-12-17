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

4. As A: `userhop add B`. One UAC prompt creates A's task; Task Scheduler shows `\UserHop\<A's SID>`, and unelevated, B doesn't see it. The "Switch to B" shortcut has B's round account picture. In the password prompt, a wrong password is rejected with a message; the correct one shows "Password saved". Events: 1004, 1003.
5. As A: `userhop add C` (one-way hop to a standard account): no UAC prompt this time. As C: `userhop add A` refuses with "Only administrator accounts can hop".
6. As B: `userhop add A`, entering A's password.

## Hops

7. Hop A → B → A with the shortcuts: no prompts. Event 1000 each time, with timings.
8. Change B's password, then hop from A: the prompt says the stored password was rejected; the new one switches. Events: 1004, 1003, 1000.
9. Sign B out, then hop from A to B: the screen goes to the sign-in screen. Event 1001.
10. With the network off, run `userhop password B` as A for a Microsoft-account B: the password is accepted and stored.
11. As A: `userhop remove C`. The shortcut and icon are gone, the stored password is deleted (event 1007), and `userhop status` (elevated) no longer lists C.

## Refusals

12. `userhop hop A` as A: "You're already signed in as A."
13. Run A's task with an argument in the wrong format, through the Task Scheduler API: an "unexpected arguments" dialog appears and nothing else happens.
14. From a Remote Desktop session of A, `UserHop.exe hop B` is refused as not at the console.

## Hooks

15. Set `HKCU\Software\UserHop\PreHop` to a command that writes a file and `PostHop` to another. Both run on a hop, without admin rights.

## Uninstall

16. In an elevated terminal: `userhop uninstall`. All tasks in `\UserHop`, `HKLM\SOFTWARE\UserHop` and the event source are gone, along with the current user's shortcuts. `C:\Program Files\UserHop` is gone, or scheduled for deletion at restart when uninstall ran from it.
