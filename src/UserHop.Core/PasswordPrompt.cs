using System.ComponentModel;
using System.Runtime.InteropServices;
using static UserHop.Native.NativeMethods;

namespace UserHop;

internal static unsafe class PasswordPrompt
{
    private const int MaxUserName = 514;
    private const int MaxDomainName = 338;
    private const int MaxPassword = 512;

    // Shows the standard Windows credential dialog with the user name filled in. Returns null if
    // the user cancels. previousError, when not 0, makes the dialog explain why it asks again.
    public static SecretBuffer? Show(string message, Account account, int previousError)
    {
        var packed = PackUserName(account.QualifiedName);
        fixed (char* caption = "UserHop")
        fixed (char* text = message)
        fixed (byte* inBuffer = packed)
        {
            var info = new CredUiInfo { Size = sizeof(CredUiInfo), MessageText = text, CaptionText = caption };
            uint package = 0;
            var result = CredUIPromptForWindowsCredentials(
                &info, previousError, ref package, inBuffer, (uint)packed.Length, out var outBuffer, out var outSize, null, CredUiWinGeneric);
            if (result == ErrorCancelled)
            {
                return null;
            }

            if (result != 0)
            {
                throw new Win32Exception(result);
            }

            try
            {
                return UnpackPassword(outBuffer, outSize);
            }
            finally
            {
                new Span<byte>((void*)outBuffer, (int)outSize).Clear();
                Marshal.FreeCoTaskMem(outBuffer);
            }
        }
    }

    private static byte[] PackUserName(string userName)
    {
        fixed (char* user = userName)
        fixed (char* emptyPassword = string.Empty)
        {
            var size = 0;
            _ = CredPackAuthenticationBuffer(CredPackGenericCredentials, user, emptyPassword, null, ref size);
            var packed = new byte[size];
            fixed (byte* buffer = packed)
            {
                if (!CredPackAuthenticationBuffer(CredPackGenericCredentials, user, emptyPassword, buffer, ref size))
                {
                    throw new Win32Exception();
                }
            }

            return packed;
        }
    }

    private static SecretBuffer UnpackPassword(nint buffer, uint size)
    {
        var userName = stackalloc char[MaxUserName];
        var domainName = stackalloc char[MaxDomainName];
        var userNameLength = MaxUserName;
        var domainNameLength = MaxDomainName;
        var passwordLength = MaxPassword;
        var password = new SecretBuffer(MaxPassword);
        if (!CredUnPackAuthenticationBuffer(
            0, (void*)buffer, size, userName, ref userNameLength, domainName, ref domainNameLength, password.Pointer, ref passwordLength))
        {
            password.Dispose();
            throw new Win32Exception();
        }

        var end = password.Chars.IndexOf('\0');
        password.Truncate(end < 0 ? password.Length : end);
        return password;
    }
}
