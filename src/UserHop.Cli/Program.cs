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
                    _ = Launcher.Request(WorkerOperation.SetPassword, command.User!);
                    Console.WriteLine("A password prompt opens on this screen.");
                    break;
                default:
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
        if (command.Password is null && HopConfig.Load() is not null && HopTask.GetKind(Account.Current) is not null)
        {
            var launcher = Launcher.Request(WorkerOperation.Hop, command.User!);
            if (command.Timing)
            {
                Console.WriteLine($"Launcher: {launcher}. Task start requested at {DateTime.Now:HH:mm:ss.fff}.");
                Console.WriteLine("The worker's timings are in the Application event log: source UserHop, event 1000.");
            }

            return 0;
        }

        var target = Account.Resolve(command.User!);
        OneTimeResult result;
        if (Account.IsCurrentProcessElevated)
        {
            var timer = new StageTimer();
            using var password = ToSecret(command.Password);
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
            _ => $"Switched to {target.Name} once; nothing was saved.",
        });
        return OneTimeHop.ToExitCode(result);
    }

    private static SecretBuffer? ToSecret(string? text)
    {
        if (text is null)
        {
            return null;
        }

        var secret = new SecretBuffer(text.Length);
        text.CopyTo(secret.Chars);
        return secret;
    }
}
