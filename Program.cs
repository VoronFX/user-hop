using UserSwitcher;

try
{
    var options = Options.Parse(args);
    if (options.Password is not null)
    {
        PasswordStore.Write(options.PasswordFile, options.Password);
    }
    else
    {
        SwitchTo(options.PasswordFile, options.SessionId);
    }

    return 0;
}
catch (Exception e)
{
    NativeMethods.MessageBox(0, e.Message, "User Switcher", NativeMethods.MbIconError);
    return 1;
}

static void SwitchTo(string passwordFile, int? sessionId)
{
    var password = PasswordStore.Read(passwordFile);
    sessionId ??= Sessions.FindByUserName(Path.GetFileNameWithoutExtension(passwordFile));

    if (sessionId is { } id)
    {
        Sessions.ConnectToConsole(id, password);
    }
    else
    {
        // The target user isn't signed in, so leave the console at the sign-in screen for them.
        Sessions.DisconnectCurrent();
    }
}
