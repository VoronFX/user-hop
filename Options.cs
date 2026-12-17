using System.Globalization;

namespace UserSwitcher;

internal sealed record Options(string PasswordFile, string? Password, int? SessionId)
{
    private static readonly string[] s_names = [nameof(PasswordFile), nameof(Password), nameof(SessionId)];

    // Accepts "--Name value" and "--Name=value", with case-insensitive names.
    public static Options Parse(string[] args)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (!arg.StartsWith("--", StringComparison.Ordinal))
            {
                throw new ArgumentException($"Unexpected argument '{arg}'.");
            }

            var separator = arg.IndexOf('=', StringComparison.Ordinal);
            var name = separator < 0 ? arg[2..] : arg[2..separator];
            if (!s_names.Contains(name, StringComparer.OrdinalIgnoreCase))
            {
                throw new ArgumentException($"Unknown option '--{name}'.");
            }

            values[name] = separator >= 0 ? arg[(separator + 1)..]
                : i + 1 < args.Length ? args[++i]
                : throw new ArgumentException($"Missing value for '--{name}'.");
        }

        return new Options(
            values.GetValueOrDefault(nameof(PasswordFile)) ?? throw new ArgumentException($"--{nameof(PasswordFile)} is required."),
            values.GetValueOrDefault(nameof(Password)),
            values.TryGetValue(nameof(SessionId), out var sessionId) ? int.Parse(sessionId, CultureInfo.InvariantCulture) : null);
    }
}
