# Security

UserHop saves Windows passwords and runs tasks with administrator or SYSTEM rights, so reports of security problems are welcome.

## Reporting a vulnerability

Report it privately: on this repository's **Security** tab, choose **Report a vulnerability**. Please don't open a public issue for it. Include the UserHop version, the Windows version and the steps that show the problem.

Fixes ship in a new release, with credit in its notes unless you'd rather not be named.

## Supported versions

Only the latest release gets security fixes.

## What counts

Anything that lets a person or program get more than the [Security](README.md#security) section of the README allows, for example:

- reading a saved password, or switching accounts, without knowing the account's password;
- getting administrator or SYSTEM rights through UserHop;
- making UserHop run code that isn't its own from its installation.

That section also lists what UserHop allows by design, such as bringing an account outside Remote Desktop Users into a Remote Desktop session.
