using System.Security.Cryptography;
using System.Security.Principal;

namespace UserHop;

// The commands a person runs: in a terminal, which shows their output, or from a shortcut or script,
// where errors appear in a dialog and only status and help show their output.
internal static class Commands
{
    public const string SavePasswordVerb = "save-password";
    public const string ForgetPasswordVerb = "forget-password";

    // Not "uninstall --quiet" again: where UAC is off, the prompt starts programs without administrator rights, and
    // each would start the next.
    public const string UninstallQuietlyVerb = "uninstall-quietly";

    public static int Run(CliCommand command, TextWriter output)
    {
        switch (command.Verb)
        {
            case CliVerb.Install:
                Installer.Install(command.AddToPath, AppFiles.InstallSource, output);
                return 0;
            case CliVerb.Uninstall when command.Quiet && !Account.IsCurrentProcessElevated:
                // Out of the install folder, if it was started there: Windows couldn't delete it otherwise.
                Environment.CurrentDirectory = Environment.SystemDirectory;
                return Elevation.Run(AppFiles.WindowlessPath, command.AllowLeftovers ? $"{UninstallQuietlyVerb} {AccountCleanup.AllowLeftoversOption}" : UninstallQuietlyVerb) ?? Elevation.CancelledExitCode;
            case CliVerb.Uninstall:
                _ = Installer.Uninstall(command.Quiet ? TextWriter.Null : output, wait: !command.AllowLeftovers);
                return 0;
            case CliVerb.Add when HopConfig.Load() is null:
                if (command.OnDesktop || command.TaskKind is not null || command.Hotkey is not null)
                {
                    throw new UserHopException("--desktop, --hotkey and --run-as need UserHop installed. Without it, 'userhop add' only saves the password.");
                }

                return SavePassword(Account.Resolve(command.User!), output);
            case CliVerb.Add:
                Hops.Add(command.User!, command.OnDesktop, command.TaskKind, command.Hotkey, output);
                return 0;
            case CliVerb.Remove when HopConfig.Load() is null:
                return ForgetPassword(command.User!, output);
            case CliVerb.Remove:
                Hops.Remove(command.User!, output);
                return 0;
            case CliVerb.Status:
                return StatusReport.Write(output) ? 0 : 1;
            case CliVerb.Hop:
                return SwitchTo(command, output);
            case CliVerb.Hook:
                Hops.SetHook(command.HookKind!.Value, command.Command, command.User, output);
                return 0;
            case CliVerb.Hotkey:
                Hops.SetHotkey(command.User!, command.Hotkey, output);
                return 0;
            case CliVerb.Password when HopConfig.Load() is null:
                return SavePassword(Account.Resolve(command.User!), output);
            case CliVerb.Password:
                _ = Launcher.Request(WorkerOperation.SetPassword, Account.Resolve(command.User!).Sid);
                output.WriteLine("A password prompt opens on this screen.");
                return 0;
            case CliVerb.Update:
                var update = UpdateCheck.Check();
                output.WriteLine(update.IsNewer
                    ? $"UserHop {AppVersion.Format(update.Latest)} is out; you have {AppVersion.Text}. Download it from {update.PageUrl}, open it and choose Update. Hops, shortcuts and saved passwords are kept."
                    : $"UserHop {AppVersion.Text} is the latest version.");
                return 0;
            case CliVerb.SignIn when command.TurnOn:
                AutoSignIn.TurnOn(HopConfig.LoadInstalled(), output);
                return 0;
            case CliVerb.SignIn:
                AutoSignIn.TurnOff(output);
                return 0;
            default:
                output.WriteLine($"UserHop {AppVersion.Text}");
                output.WriteLine(CliCommand.Usage);
                return 0;
        }
    }

    public static int UninstallQuietly(bool wait)
    {
        _ = Installer.Uninstall(TextWriter.Null, wait);
        return 0;
    }

    // Run elevated by SavePassword; shows the outcome itself, like the hop task does when installed.
    public static int SavePasswordElevated(Account target)
    {
        if (!SavedPasswords.PromptAndSave(SavedPasswords.RequireOwner(), target))
        {
            return Elevation.CancelledExitCode;
        }

        Dialogs.Information("Password saved", $"Switching to {target} as administrator won't ask for the password.");
        return 0;
    }

    public static int ForgetPasswordElevated(SecurityIdentifier target)
    {
        _ = SavedPasswords.Forget(SavedPasswords.RequireOwner(), target, Account.TryFromSid(target)?.QualifiedName ?? target.Value);
        return 0;
    }

    private static int SavePassword(Account target, TextWriter output)
    {
        if (Account.IsCurrentProcessElevated)
        {
            if (!SavedPasswords.PromptAndSave(SavedPasswords.RequireOwner(), target))
            {
                output.WriteLine("Cancelled.");
                return Elevation.CancelledExitCode;
            }
        }
        else
        {
            switch (Elevation.Run(AppFiles.WindowlessPath, $"{SavePasswordVerb} {target.Sid.Value}"))
            {
                case null:
                    output.WriteLine("Cancelled.");
                    return Elevation.CancelledExitCode;
                case not 0:
                    output.WriteLine("Couldn't save the password; the reason was shown in a dialog.");
                    return 1;
            }
        }

        output.WriteLine($"Saved the password of {target.Name}. 'userhop to {target.Name}' run as administrator now switches without asking for it.");
        return 0;
    }

    private static int ForgetPassword(string targetNameOrSid, TextWriter output)
    {
        // By SID too, so a deleted account's password can be deleted.
        var account = SidText.TryParse(targetNameOrSid, out var parsed) ? Account.TryFromSid(parsed) : Account.Resolve(targetNameOrSid);
        var sid = account?.Sid ?? parsed!;
        var name = account?.Name ?? sid.Value;
        if (Account.IsCurrentProcessElevated)
        {
            output.WriteLine(SavedPasswords.Forget(SavedPasswords.RequireOwner(), sid, account?.QualifiedName ?? sid.Value)
                ? $"Deleted the saved password of {name}."
                : $"There was no saved password of {name}.");
            return 0;
        }

        switch (Elevation.Run(AppFiles.WindowlessPath, $"{ForgetPasswordVerb} {sid.Value}"))
        {
            case null:
                output.WriteLine("Cancelled.");
                return Elevation.CancelledExitCode;
            case not 0:
                output.WriteLine("Couldn't delete the password; the reason was shown in a dialog.");
                return 1;
            default:
                output.WriteLine($"Deleted the saved password of {name}, if there was one.");
                return 0;
        }
    }

    // Through the caller's task when they have a hop; otherwise, or with --password or --save, as
    // administrator, with the saved password or one asked for now.
    private static int SwitchTo(CliCommand command, TextWriter output)
    {
        var target = Account.Resolve(command.User!);
        if (command.Password is null && !command.Save && Hops.IsSetUp(target))
        {
            try
            {
                var launcher = Launcher.Request(WorkerOperation.Hop, target.Sid);
                if (command.Timing)
                {
                    output.WriteLine($"Launcher: {launcher}. Task start requested at {DateTime.Now:HH:mm:ss.fff}.");
                    output.WriteLine("The worker's timings are in the Application event log: source UserHop, event 1000.");
                }

                return 0;
            }
            catch (UserHopException e) when (e.InnerException is { } inner && TaskScheduler.IsNotFound(inner))
            {
                // The task was deleted after the check above: switch as administrator instead.
            }
        }

        OneTimeResult result;
        if (Account.IsCurrentProcessElevated)
        {
            var timer = new StageTimer();
            using var password = command.Password switch
            {
                null => null,
                "-" => ReadPassword(target),
                var text => ToSecret(text),
            };
            if (password is { Length: 0 })
            {
                throw new UserHopException("The password is empty; UserHop never switches with an empty password.");
            }

            result = OneTimeHop.Run(target, password, command.Save, timer);
            if (command.Timing)
            {
                output.WriteLine($"Switch as administrator: {timer}.");
            }
        }
        else if (command.Password is not null)
        {
            throw new UserHopException(
                "--password works only in a terminal opened as administrator. Without it, UserHop asks for administrator rights and then the password.");
        }
        else
        {
            result = OneTimeHop.RunElevated(target, command.Save, AppFiles.WindowlessPath);
        }

        output.WriteLine(result switch
        {
            OneTimeResult.SignInScreen => $"{target.Name} isn't signed in; showing the sign-in screen.",
            OneTimeResult.SignedIn => $"Signed {target.Name} in.",
            OneTimeResult.Cancelled => "Cancelled.",
            OneTimeResult.Failed => "Couldn't switch; the reason was shown in a dialog.",
            _ => command.Save ? $"Switched to {target.Name} and saved the password." : $"Switched to {target.Name}.",
        });
        return OneTimeHop.ToExitCode(result);
    }

    private static SecretBuffer ToSecret(string text)
    {
        var secret = new SecretBuffer(text.Length);
        text.CopyTo(secret.Chars);
        return secret;
    }

    // "--password -": the first line of piped input, or typed without echo. Read into wipeable buffers
    // rather than as a string.
    private static SecretBuffer ReadPassword(Account target)
    {
        const int MaxLength = Credentials.MaxPasswordLength;
        var secret = new SecretBuffer(MaxLength);
        var length = 0;
        try
        {
            if (Console.IsInputRedirected)
            {
                length = ReadPipedLine(secret.Chars);
            }
            else
            {
                Console.Error.Write($"Password of {target}: ");
                for (var key = Console.ReadKey(intercept: true); key.Key != ConsoleKey.Enter; key = Console.ReadKey(intercept: true))
                {
                    if (key.Key == ConsoleKey.Backspace)
                    {
                        length = Math.Max(0, length - 1);
                    }
                    else if (!char.IsControl(key.KeyChar))
                    {
                        Append(key.KeyChar);
                    }
                }

                Console.Error.WriteLine();
            }

            secret.Truncate(length);
            return secret;
        }
        catch
        {
            secret.Dispose();
            throw;
        }

        void Append(char c)
        {
            if (length == MaxLength)
            {
                throw TooLong(MaxLength);
            }

            secret.Chars[length++] = c;
        }
    }

    // Raw bytes, one at a time, into a pinned buffer that's wiped after decoding: Console.In would keep
    // copies in its reader's buffers. Decoded like Console.In would, with the console's input encoding.
    private static int ReadPipedLine(Span<char> destination)
    {
        var encoding = Console.InputEncoding;
        var bytes = GC.AllocateArray<byte>(encoding.GetMaxByteCount(destination.Length), pinned: true);
        try
        {
            var count = 0;
            using (var input = Console.OpenStandardInput())
            {
                while (true)
                {
                    if (count == bytes.Length)
                    {
                        throw TooLong(destination.Length);
                    }

                    if (input.Read(bytes.AsSpan(count, 1)) == 0 || bytes[count] == '\n')
                    {
                        break;
                    }

                    count++;
                }
            }

            if (count > 0 && bytes[count - 1] == '\r')
            {
                count--;
            }

            var line = bytes.AsSpan(0, count);
            return encoding.GetCharCount(line) <= destination.Length ? encoding.GetChars(line, destination) : throw TooLong(destination.Length);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    private static UserHopException TooLong(int maxLength) => new($"The password is longer than {maxLength} characters.");
}
