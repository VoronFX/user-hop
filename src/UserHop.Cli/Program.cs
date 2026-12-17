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
                    var timer = Launcher.Request(WorkerOperation.Hop, command.User!);
                    if (command.Timing)
                    {
                        Console.WriteLine($"Launcher: {timer}. Task start requested at {DateTime.Now:HH:mm:ss.fff}.");
                        Console.WriteLine("The worker's timings are in the Application event log: source UserHop, event 1000.");
                    }

                    break;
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
}
