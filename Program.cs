using Microsoft.Extensions.Configuration;
using UserSwitcher;

try
{
    var arguments = new ConfigurationBuilder().AddCommandLine(args).Build().Get<Arguments>();
    if (arguments?.PasswordFile is null)
    {
        throw new ArgumentException($"--{nameof(Arguments.PasswordFile)} is required.");
    }

    if (arguments.Password is not null)
    {
        PasswordStore.Write(arguments.PasswordFile, arguments.Password);
    }
    else
    {
        SwitchTo(arguments.PasswordFile, arguments.SessionId);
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

internal sealed class Arguments
{
    public int? SessionId { get; set; }
    public string? PasswordFile { get; set; }
    public string? Password { get; set; }
}
