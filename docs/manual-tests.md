# Manual tests

Real hops can't run in automated tests: they switch the screen and need real passwords. Run this list before a release, on a machine with two admin accounts, A and B, both signed in. Check the Application event log (source `UserHop`) after each step.

## Install

1. In an elevated terminal, in the release folder: `userhop install A B`.
   - Files are in `C:\Program Files\UserHop`; `icacls` shows write access only for Administrators, SYSTEM and TrustedInstaller.
   - Task Scheduler shows `\UserHop\<SID>` for both users. Unelevated, each user sees only their own task.
   - Unelevated, `HKLM\SOFTWARE\UserHop` is readable and `HKLM\SOFTWARE\UserHop\Secrets` is not.
2. Unelevated, `userhop install A B` refuses and asks for an elevated terminal.
3. `userhop install A B --add-to-path`: the machine `Path` value is still `REG_EXPAND_SZ`, other entries such as `%SystemRoot%\system32` are unchanged, and `userhop help` works in a newly opened terminal. Running it again doesn't add a second entry.

## Hops

4. As A: `UserHop.exe hop B`. The Windows password prompt shows B's name. A wrong password is rejected with a message; the correct one switches the screen. Events: 1004, 1003, 1000.
5. As B: `UserHop.exe hop A`, entering A's password once. Events: 1003, 1000.
6. Hop back and forth: no prompts. Event 1000 each time.
7. Change B's password, then hop from A: the prompt says the stored password was rejected; the new one switches. Events: 1004, 1003, 1000.
8. Sign B out, then hop from A to B: the screen goes to the sign-in screen. Event 1001.
9. `userhop password B` as A: the prompt appears and "Password saved" confirms it.
10. With the network off, repeat step 9 for a Microsoft account.

## Refusals

11. `userhop hop A` as A: "You're already signed in as A."
12. Run A's task with an argument naming an account that isn't configured, through the Task Scheduler API: an error dialog appears, plus event 1005.
13. From a Remote Desktop session of A, `UserHop.exe hop B` is refused as not at the console.

## Hooks

14. Set `HKCU\Software\UserHop\PreHop` to a command that writes a file and `PostHop` to another. Both run on a hop, without admin rights.

## Uninstall

15. In an elevated terminal: `userhop uninstall`. The tasks, `HKLM\SOFTWARE\UserHop` and the event source are gone. `C:\Program Files\UserHop` is gone, or scheduled for deletion at restart when uninstall ran from it.
