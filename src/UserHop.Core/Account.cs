using System.Security.Principal;
using UserHop.Native;

namespace UserHop;

internal sealed record Account(SecurityIdentifier Sid, string Domain, string Name)
{
    private static readonly SecurityIdentifier s_administrators = new(WellKnownSidType.BuiltinAdministratorsSid, null);

    public static Account Current
    {
        get
        {
            using var identity = WindowsIdentity.GetCurrent();
            return FromSid(identity.User!);
        }
    }

    public static bool IsCurrentProcessElevated
    {
        get
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
    }

    public string QualifiedName => $@"{Domain}\{Name}";

    public static Account FromSid(SecurityIdentifier sid)
    {
        try
        {
            var qualified = ((NTAccount)sid.Translate(typeof(NTAccount))).Value;
            var separator = qualified.IndexOf('\\', StringComparison.Ordinal);
            return new Account(sid, qualified[..separator], qualified[(separator + 1)..]);
        }
        catch (IdentityNotMappedException)
        {
            throw new UserHopException($"No account has the SID {sid}.");
        }
    }

    // Null for an account that no longer exists.
    public static Account? TryFromSid(SecurityIdentifier sid)
    {
        try
        {
            return FromSid(sid);
        }
        catch (UserHopException)
        {
            return null;
        }
    }

    public static Account Resolve(string nameOrSid)
    {
        if (nameOrSid.StartsWith("S-1-", StringComparison.OrdinalIgnoreCase))
        {
            return FromSid(new SecurityIdentifier(nameOrSid));
        }

        try
        {
            return FromSid((SecurityIdentifier)new NTAccount(nameOrSid).Translate(typeof(SecurityIdentifier)));
        }
        catch (IdentityNotMappedException)
        {
            throw new UserHopException($"There's no account named '{nameOrSid}' on this computer.");
        }
    }

    // Direct members only: task mode needs the account itself to get a full admin token.
    public static unsafe HashSet<SecurityIdentifier> GetLocalAdministrators()
    {
        var groupName = ((NTAccount)s_administrators.Translate(typeof(NTAccount))).Value.Split('\\')[^1];
        var status = NativeMethods.NetLocalGroupGetMembers(null, groupName, 0, out var buffer, -1, out var count, out _, 0);
        if (status != 0)
        {
            throw new System.ComponentModel.Win32Exception(status);
        }

        try
        {
            var members = new HashSet<SecurityIdentifier>();
            var sids = (nint*)buffer;
            for (var i = 0; i < count; i++)
            {
                members.Add(new SecurityIdentifier(sids[i]));
            }

            return members;
        }
        finally
        {
            _ = NativeMethods.NetApiBufferFree(buffer);
        }
    }

    public override string ToString() => Name;
}
