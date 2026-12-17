using UserHop;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        ProcessHardening.Apply();
        try
        {
            var command = CliCommand.Parse(args);
            switch (command.Verb)
            {
                case CliVerb.Install:
                    Installer.Install(command.AddToPath, Console.Out);
                    break;
                case CliVerb.Uninstall:
                    Installer.Uninstall(Console.Out);
                    break;
                case CliVerb.Add:
                    Hops.Add(command.User!, command.OnDesktop, command.TaskKind, command.Hotkey, Console.Out);
                    break;
                case CliVerb.Remove:
                    Hops.Remove(command.User!, Console.Out);
                    break;
                case CliVerb.Status:
                    return StatusReport.Write(Console.Out) ? 0 : 1;
                case CliVerb.Hop:
                    return SwitchTo(command);
                case CliVerb.Hook:
                    Hops.SetHook(command.HookKind!.Value, command.Command, command.User, Console.Out);
                    break;
                case CliVerb.Hotkey:
                    Hops.SetHotkey(command.User!, command.Hotkey, Console.Out);
                    break;
                case CliVerb.Password:
                    _ = Launcher.Request(WorkerOperation.SetPassword, Account.Resolve(command.User!).Sid);
                    Console.WriteLine("A password prompt opens on this screen.");
                    break;
                default:
                    Console.WriteLine($"UserHop {AppVersion.Text}");
                    Console.WriteLine(CliCommand.Usage);
                    break;
            }

            return 0;
        }
        catch (UserHopException e)
        {
            Console.Error.WriteLine(e.Message);
            return 1;
        }
    }

    // Through the caller's task when they have one; otherwise, or with --password, once without saving.
    private static int SwitchTo(CliCommand command)
    {
        var target = Account.Resolve(command.User!);
        if (command.Password is null && Hops.IsSetUp(target))
        {
            var launcher = Launcher.Request(WorkerOperation.Hop, target.Sid);
            if (command.Timing)
            {
                Console.WriteLine($"Launcher: {launcher}. Task start requested at {DateTime.Now:HH:mm:ss.fff}.");
                Console.WriteLine("The worker's timings are in the Application event log: source UserHop, event 1000.");
            }

            return 0;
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
                Console.WriteLine($"One-time switch: {timer}.");
            }
        }
        else if (command.Password is not null)
        {
            throw new UserHopException(
                "--password works only in a terminal opened as administrator. Without it, UserHop asks for administrator rights and then the password.");
        }
        else
        {
            result = OneTimeHop.RunElevated(target);
        }

        Console.WriteLine(result switch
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

    // "--password -": the first line of piped input, or typed without echo. Read char by char into the
    // wipeable buffer rather than as a string.
    private static SecretBuffer ReadPassword(Account target)
    {
        const int MaxLength = 512;
        var secret = new SecretBuffer(MaxLength);
        var length = 0;
        try
        {
            if (Console.IsInputRedirected)
            {
                int next;
                while ((next = Console.In.Read()) is not (-1 or '\n'))
                {
                    Append((char)next);
                }

                if (length > 0 && secret.Chars[length - 1] == '\r')
                {
                    length--;
                }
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
                throw new UserHopException($"The password is longer than {MaxLength} characters.");
            }

            secret.Chars[length++] = c;
        }
    }
}
