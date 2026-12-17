using System.Security.Cryptography;

namespace UserHop;

// The helper side: "UserHop.exe ui", started by the worker in the caller's session to show a password
// prompt or a message.
internal static class SessionHelper
{
    public const string Verb = "ui";

    public static int Run()
    {
        var frame = new byte[HelperFrames.MaxRequestLength + 1];
        var length = 0;
        using (var input = Console.OpenStandardInput())
        {
            int read;
            while (length < frame.Length && (read = input.Read(frame, length, frame.Length - length)) > 0)
            {
                length += read;
            }
        }

        if (!HelperFrames.TryDecode(frame.AsSpan(0, length), out var request))
        {
            return 2;
        }

        switch (request)
        {
            case PasswordRequest prompt:
                using (var password = PasswordPrompt.Show(prompt.Message, prompt.UserName, prompt.PreviousError))
                {
                    var response = HelperFrames.EncodePassword(password);
                    try
                    {
                        using var output = Console.OpenStandardOutput();
                        output.Write(response);
                    }
                    finally
                    {
                        CryptographicOperations.ZeroMemory(response);
                    }
                }

                break;

            case MessageRequest { IsError: true } error:
                Dialogs.Error(error.Instruction, error.Content);
                break;

            case MessageRequest message:
                Dialogs.Information(message.Instruction, message.Content);
                break;
        }

        return 0;
    }
}
