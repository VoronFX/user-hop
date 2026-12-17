


using Microsoft.Extensions.Configuration;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using UserSwitcher;

byte[] s_additionalEntropy = { 4, 1, 2, 8, 4 };

var configuration = new ConfigurationBuilder().AddCommandLine(args).Build();
var arguments = configuration.Get<Arguments>();

if (arguments.Password != null && arguments.PasswordFile != null)
{
    var passwordBytes = Encoding.UTF8.GetBytes(arguments.Password);
    var encodedBytes = ProtectedData.Protect(passwordBytes, s_additionalEntropy, DataProtectionScope.CurrentUser);
    var base64 = Convert.ToBase64String(encodedBytes);
    await File.WriteAllTextAsync(arguments.PasswordFile, base64);
    //Console.WriteLine($" --{nameof(Arguments.SessionId)}={arguments.SessionId} --{nameof(Arguments.EncryptedPassword)}=\"{base64}\"");
}
else if (arguments.PasswordFile != null)
{
    var base64 = await File.ReadAllTextAsync(arguments.PasswordFile);
    var base64EncodedBytes = Convert.FromBase64String(base64);
    var passwordBytes = ProtectedData.Unprotect(base64EncodedBytes, s_additionalEntropy, DataProtectionScope.CurrentUser);
    var password = Encoding.UTF8.GetString(passwordBytes);

    var sessionId = arguments.SessionId;
    
    if (!sessionId.HasValue)
    {
        var name = Path.GetFileNameWithoutExtension(arguments.PasswordFile);
        sessionId = UserSessions.GetUserSessions()
            .Cast<UserSessions.WTS_SESSION_INFO?>()
            .FirstOrDefault(x => x?.GetSessionName() == name)?.SessionId;
    }

    async Task<bool> SwitchUser(bool debug)
    {
        var tsconArguments = $"/{(debug ? "k" : "c")} \"tscon {sessionId} /dest:console /password:{password}\"";

        if (!sessionId.HasValue)
        {
            tsconArguments = $"/{(debug ? "k" : "c")} \"tsdiscon\"";
        }

        Debug.WriteLine(tsconArguments);

        if (debug)
        {
            Console.WriteLine(tsconArguments);
            if (!Console.IsInputRedirected)
            {
                Console.ReadKey();
            }
        }
        
        var proc = new Process();
        proc.StartInfo.WindowStyle = debug ? ProcessWindowStyle.Hidden : ProcessWindowStyle.Normal;
        proc.StartInfo.FileName = "cmd.exe";
        proc.StartInfo.Arguments = tsconArguments;
        proc.StartInfo.UseShellExecute = !debug;
        proc.StartInfo.Verb = "runas";
        //proc.StartInfo.RedirectStandardOutput = debug;
        //proc.StartInfo.RedirectStandardError = debug;
        proc.Start();
        //if (debug)
        //{
        //    proc.StandardOutput
        //        .ReadToEndAsync()
        //        .ContinueWith(async x =>
        //        {
        //            Debug.WriteLine(await x);
        //            return Console.Out.WriteLineAsync(await x);
        //        });
        //    proc.StandardError
        //        .ReadToEndAsync()
        //        .ContinueWith(async x =>
        //        {
        //            Debug.WriteLine(await x);
        //            return Console.Error.WriteLineAsync(await x);
        //        });
        //}
        await proc.WaitForExitAsync();
        return proc.ExitCode == 0;
    }

    if (!await SwitchUser(arguments.Debug))
    {
        await SwitchUser(true);
    }
}
else
{
    Console.Error.WriteLine($"No {nameof(Arguments.Password)} or {nameof(Arguments.PasswordFile)} were provided");
}

if (arguments.Debug)
{
    Console.ReadKey();
}

class Arguments
{
    public bool Debug { get; set; }
    public int? SessionId { get; set; }
    public string? PasswordFile { get; set; }
    public string? Password { get; set; }
}
