using System.ComponentModel;
using System.Security.Principal;
using static UserHop.Native.NativeMethods;

namespace UserHop;

internal sealed record Account(SecurityIdentifier Sid, string Domain, string Name)
{
    private const int MoreData = 234;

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

    // Elevated through a UAC prompt, so the same account also runs unelevated programs, which mustn't
    // be able to steer this process. False for an account that always runs elevated (UAC off).
    public static bool IsCurrentProcessUacElevated
    {
        get
        {
            using var identity = WindowsIdentity.GetCurrent();
            return GetTokenInformation(identity.Token, TokenElevationType, out var type, sizeof(int), out _) && type == TokenElevationTypeFull;
        }
    }

    public static bool IsCurrentProcessSystem
    {
        get
        {
            using var identity = WindowsIdentity.GetCurrent();
            return identity.User == WellKnownSids.LocalSystem;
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
            SecurityIdentifier sid;
            try
            {
                sid = new SecurityIdentifier(nameOrSid);
            }
            catch (ArgumentException e)
            {
                throw new UserHopException($"'{nameOrSid}' isn't a valid SID.", e);
            }

            return FromSid(sid);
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
        var status = NetLocalGroupGetMembers(null, groupName, 0, out var buffer, -1, out var count, out _, 0);
        if (status != 0)
        {
            throw new Win32Exception(status);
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
            _ = NetApiBufferFree(buffer);
        }
    }

    // False only for a disabled local account; nothing here knows about others.
    public static bool MayBeEnabled(Account account) =>
        !string.Equals(account.Domain, Environment.MachineName, StringComparison.OrdinalIgnoreCase) || ListLocal().Any(local => local.Sid == account.Sid);

    // Enabled local accounts, the ones a hop can go to.
    public static unsafe IReadOnlyList<Account> ListLocal()
    {
        var accounts = new List<Account>();
        uint resume = 0;
        int status;
        do
        {
            status = NetUserEnum(null, 1, FilterNormalAccount, out var buffer, -1, out var count, out _, ref resume);
            if (status is not (0 or MoreData))
            {
                throw new Win32Exception(status);
            }

            try
            {
                var users = (UserInfo1*)buffer;
                for (var i = 0; i < count; i++)
                {
                    if ((users[i].Flags & UfAccountDisable) == 0
                        && TryResolve($@"{Environment.MachineName}\{new string(users[i].Name)}") is { } account)
                    {
                        accounts.Add(account);
                    }
                }
            }
            finally
            {
                _ = NetApiBufferFree(buffer);
            }
        }
        while (status == MoreData);

        return [.. accounts.OrderBy(account => account.Name, StringComparer.OrdinalIgnoreCase)];
    }

    public override string ToString() => Name;

    private static Account? TryResolve(string name)
    {
        try
        {
            return Resolve(name);
        }
        catch (UserHopException)
        {
            return null;
        }
    }
}
