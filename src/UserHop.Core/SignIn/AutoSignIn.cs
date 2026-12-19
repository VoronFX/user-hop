using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace UserHop;

// Automatic sign-in: a hop to an account that isn't signed in signs it in at the sign-in screen, through
// UserHopSignIn.dll, a credential provider that LogonUI loads. Install copies the DLL; an administrator turns
// automatic sign-in on for the PC, which registers it with Windows, and off, which unregisters it.
internal static class AutoSignIn
{
    public const string ProviderFileName = "UserHopSignIn.dll";

    // Also in SignIn.cpp. Admins can exclude the provider by this ID with the "Exclude credential providers" policy.
    public const string ProviderId = "{D42DEC71-630B-4532-A4AF-2C4570016ACC}";

    private const string ProviderKeyPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Authentication\Credential Providers\" + ProviderId;
    private const string ClassKeyPath = @"SOFTWARE\Classes\CLSID\" + ProviderId;
    private const string Description = "UserHop automatic sign-in";

    public static bool IsOn
    {
        get
        {
            using var key = Registry.LocalMachine.OpenSubKey(ProviderKeyPath);
            return key is not null;
        }
    }

    // The provider takes credentials only from the installed program, not from a copy elsewhere.
    public static bool IsOnForThisProgram =>
        IsOn && HopConfig.Load() is { } config && Installer.SamePath(Path.GetDirectoryName(Environment.ProcessPath)!, config.InstallDirectory);

    public static void TurnOn(HopConfig config, TextWriter output)
    {
        RequireElevation();

        // LogonUI loads only a DLL built for the processor Windows runs on, not one it emulates.
        if (RuntimeInformation.OSArchitecture != RuntimeInformation.ProcessArchitecture)
        {
            throw new UserHopException(
                $"This is UserHop's {BuildName(RuntimeInformation.ProcessArchitecture)} build, but Windows here runs on {BuildName(RuntimeInformation.OSArchitecture)}, so its sign-in screen can't load it. Install the {BuildName(RuntimeInformation.OSArchitecture)} build first.");
        }

        var path = config.SignInProviderPath;
        if (!File.Exists(path))
        {
            throw new UserHopException($"{path} is missing. Install UserHop again, then turn on automatic sign-in.");
        }

        using (var server = Registry.LocalMachine.CreateSubKey(ClassKeyPath + @"\InprocServer32"))
        {
            server.SetValue("", path);
            server.SetValue("ThreadingModel", "Apartment");
        }

        using (var type = Registry.LocalMachine.CreateSubKey(ClassKeyPath))
        {
            type.SetValue("", Description);
        }

        using (var provider = Registry.LocalMachine.CreateSubKey(ProviderKeyPath))
        {
            provider.SetValue("", Description);
        }

        output.WriteLine("Automatic sign-in is on: a hop to an account that isn't signed in signs it in.");
    }

    public static void TurnOff(TextWriter output)
    {
        RequireElevation();
        Unregister();
        output.WriteLine("Automatic sign-in is off: a hop to an account that isn't signed in shows its tile on the sign-in screen.");
    }

    // From the console: sends it to the sign-in screen, where UserHopSignIn.dll signs the target in with the
    // password, which Windows has accepted. The reason completes "<target> ...". Returns whether they signed in.
    public static bool SignIn(Account caller, Account target, uint callerSession, string reason, SecretBuffer password, StageTimer timer)
    {
        var fits = SignInRequest.Fits(target, password.Length);
        using var offer = fits ? SignInOffer.TryOpen() : null;
        Sessions.ShowSignInScreen(callerSession, target, reason);
        timer.Mark("sign-in screen");
        var outcome = offer?.Send(target, password, callerSession);
        timer.Mark("sign-in");
        var why = outcome switch
        {
            SignInOutcome.SignedIn => null,
            SignInOutcome.NotSignedIn => "the sign-in screen took their password, but they weren't signed in",
            SignInOutcome.NotTaken => "the sign-in screen didn't take their password; a policy may exclude UserHop's sign-in or require Ctrl+Alt+Del first",
            SignInOutcome.AlreadySignedIn => "they signed in meanwhile",
            SignInOutcome.Refused => "a program other than the sign-in screen asked for it",
            null when !fits => "their name or password is too long for it",
            _ => "another automatic sign-in was in progress",
        };
        if (why is null)
        {
            AuditLog.Information(AuditEvent.SignedIn, $"{caller.QualifiedName} signed {target.QualifiedName} in automatically. Timings: {timer}.");
            return true;
        }

        AuditLog.Warning(
            AuditEvent.HoppedToSignInScreen, $"{caller.QualifiedName} went to the sign-in screen because {target.QualifiedName} {reason}, and wasn't signed in automatically: {why}.");
        return false;
    }

    public static void Unregister()
    {
        Registry.LocalMachine.DeleteSubKeyTree(ProviderKeyPath, throwOnMissingSubKey: false);
        Registry.LocalMachine.DeleteSubKeyTree(ClassKeyPath, throwOnMissingSubKey: false);
    }

    private static void RequireElevation()
    {
        if (!Account.IsCurrentProcessElevated)
        {
            throw new UserHopException("Turning automatic sign-in on or off changes the sign-in screen for everyone. Run it from a terminal opened with 'Run as administrator'.");
        }
    }

    private static string BuildName(Architecture architecture) => architecture == Architecture.Arm64 ? "win-arm64" : "win-x64";
}
