# Privacy policy

This policy covers UserHop, the Windows program published at <https://github.com/VoronFX/user-hop>.

UserHop keeps its data on your PC. Its developer receives none of it: there's no telemetry, no advertising, no analytics and no UserHop account or server.

## What UserHop stores on your PC

| Data | Why | Where |
| --- | --- | --- |
| Passwords of the Windows accounts you switch to, if you save them | To switch without asking each time | `HKLM\SOFTWARE\UserHop\Secrets`, encrypted with Windows DPAPI and readable only by administrators and SYSTEM |
| The accounts you set up hops to (their Windows security identifiers), your shortcuts' names and any hook commands you set | To list and run your hops | `HKCU\Software\UserHop` |
| Shortcuts and taskbar menus with those accounts' names, and copies of their account pictures as icons | To start a hop | Your Start menu, desktop and taskbar, and `%LocalAppData%\UserHop\Icons` |
| A scheduled task named after your account's security identifier | To switch without an administrator prompt | Windows Task Scheduler |
| A log of hops, saved and deleted passwords, and errors, with account names and times, never passwords | To let the PC's administrator see who switched to which account, and find problems | The Windows Application event log, source "UserHop" |

When a hop leads to the sign-in screen, UserHop also sets that account as the one Windows selects there.

## How passwords are used

UserHop uses a password only to check it with Windows and to switch to, or sign in, the account it belongs to. It saves a password only when you set up a hop or ask it to save one, and only after Windows accepts it. Automatic sign-in, off unless an administrator turns it on, passes the saved password to Windows' sign-in screen on the same PC.

Windows may contact your organization's domain or Microsoft to check a password, as it does when you sign in yourself. UserHop doesn't send passwords over the network.

## What UserHop sends

UserHop connects to the internet only when you ask it to check for updates. It then asks GitHub (`api.github.com`) for the latest version number. GitHub receives your IP address and UserHop's version, and handles them under the [GitHub Privacy Statement](https://docs.github.com/site-policy/privacy-policies/github-privacy-statement). Nothing else is sent.

Hook commands are your own; what they send is up to them.

## Deleting your data

- **One account:** remove the hop in UserHop or run `userhop remove <user>`. This deletes its saved password, shortcuts and icon.
- **Everything:** uninstall UserHop. This deletes every account's saved passwords and hop tasks at once, and the hops, shortcuts and icons of accounts that are signed in. Those of other accounts are deleted when they next sign in. Until then, for at most 30 days, UserHop's program and one scheduled task stay on the PC. Disabled accounts keep their hops, shortcuts and icons, and so can accounts that aren't signed in if you uninstall with `userhop uninstall --allow-leftovers`, which doesn't wait and names them. Versions before 0.3.0 left these in other accounts, and after `userhop uninstall` or `winget uninstall` also in your own; uninstalling 0.3.0 or later removes those too.
- **Log entries** stay in the Windows event log until Windows overwrites them or an administrator clears the log.

## Changes and questions

Changes to this policy are published in this file, and its [history](https://github.com/VoronFX/user-hop/commits/main/PRIVACY.md) shows them. For questions, open an [issue](https://github.com/VoronFX/user-hop/issues). Report security problems privately, as described in [SECURITY.md](SECURITY.md).
