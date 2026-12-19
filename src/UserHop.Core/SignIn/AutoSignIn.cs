namespace UserHop;

// Automatic sign-in: a hop to an account that isn't signed in signs it in at the sign-in screen, through
// UserHopSignIn.dll, a credential provider that LogonUI loads. Install copies the DLL.
internal static class AutoSignIn
{
    public const string ProviderFileName = "UserHopSignIn.dll";
}
