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
                    Installer.Install(command.Users, Console.Out);
                    break;
                case CliVerb.Uninstall:
                    Installer.Uninstall(Console.Out);
                    break;
                case CliVerb.Setup:
                    Setup.Run(command.OnDesktop, Console.Out);
                    break;
                case CliVerb.Status:
                    return StatusReport.Write(Console.Out) ? 0 : 1;
                case CliVerb.Hop:
                    Launcher.Request(WorkerOperation.Hop, command.Users[0]);
                    break;
                case CliVerb.Password:
                    Launcher.Request(WorkerOperation.SetPassword, command.Users[0]);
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
