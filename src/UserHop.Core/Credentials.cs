using System.Runtime.InteropServices;
using static UserHop.Native.NativeMethods;

namespace UserHop;

internal static unsafe class Credentials
{
    public const int MaxPasswordLength = 512;

    // Prompts give up after this many rejected passwords, so a stuck prompt can't lock the account out.
    public const int MaxAttempts = 3;

    // Returns 0 if Windows accepts the password, otherwise the Win32 error code.
    public static int Validate(Account account, SecretBuffer password)
    {
        if (!LogonUser(account.Name, account.Domain, password.Pointer, Logon32LogonInteractive, Logon32ProviderDefault, out var token))
        {
            return Marshal.GetLastPInvokeError();
        }

        _ = CloseHandle(token);
        return 0;
    }
}
