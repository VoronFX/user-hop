using System.Security.Cryptography;

namespace UserHop;

// The commands a person runs: in a terminal, which shows their output, or from a shortcut or script,
// where errors appear in a dialog and only status and help show their output.
internal static class Commands
{

    public static int Run(CliCommand command, TextWriter output)
    {
        switch (command.Verb)
        {
            case CliVerb.Install:
                Installer.Install(command.AddToPath, AppFiles.InstallSource, output);
                return 0;
            case CliVerb.Uninstall:
                Installer.Uninstall(output);
                return 0;
            case CliVerb.Add:
                Hops.Add(command.User!, command.OnDesktop, command.TaskKind, command.Hotkey, output);
                return 0;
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
            case CliVerb.Password:
                _ = Launcher.Request(WorkerOperation.SetPassword, Account.Resolve(command.User!).Sid);
                output.WriteLine("A password prompt opens on this screen.");
                return 0;
            default:
                output.WriteLine($"UserHop {AppVersion.Text}");
                output.WriteLine(CliCommand.Usage);
                return 0;
        }
    }

    // Through the caller's task when they have a hop; otherwise, or with --password, once without saving.
    private static int SwitchTo(CliCommand command, TextWriter output)
    {
        var target = Account.Resolve(command.User!);
        if (command.Password is null && HopConfig.Load() is not null && HopRecords.Contains(target.Sid))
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
                // The hop's task is gone, for example after a reinstall: switch once instead.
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

            result = OneTimeHop.Run(target, password, timer);
            if (command.Timing)
            {
                output.WriteLine($"One-time switch: {timer}.");
            }
        }
        else if (command.Password is not null)
        {
            throw new UserHopException(
                "--password works only in a terminal opened as administrator. Without it, UserHop asks for administrator rights and then the password.");
        }
        else
        {
            result = OneTimeHop.RunElevated(target, AppFiles.WindowlessPath);
        }

        output.WriteLine(result switch
        {
            OneTimeResult.SignInScreen => $"{target.Name} isn't signed in; showing the sign-in screen.",
            OneTimeResult.Cancelled => "Cancelled.",
            OneTimeResult.Failed => "Couldn't switch; the reason was shown in a dialog.",
            _ => $"Switched to {target.Name} once; nothing was saved.",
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
