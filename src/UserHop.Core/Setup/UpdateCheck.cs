using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using static UserHop.Native.WinHttpMethods;

namespace UserHop;

internal sealed record UpdateStatus(Version Latest, bool IsNewer, string PageUrl);

// Asks GitHub for the latest release, only when the user asks: UserHop makes no other connection. GitHub
// sees the request's address and UserHop's version, nothing else.
internal static partial class UpdateCheck
{
    public const string ReleasesUrl = "https://github.com/VoronFX/user-hop/releases";
    private const string ApiHost = "api.github.com";
    private const string LatestReleasePath = "/repos/VoronFX/user-hop/releases/latest";
    private const int TimeoutMilliseconds = 8000;
    private const int MaxResponseBytes = 1 << 20;

    public static UpdateStatus Check()
    {
        var latest = ParseLatestVersion(Download())
            ?? throw new UserHopException("GitHub's answer didn't name a release version UserHop understands.");
        return new UpdateStatus(latest, latest > AppVersion.Current.Truncate(), $"{ReleasesUrl}/tag/v{AppVersion.Format(latest)}");
    }

    // The tag of GitHub's latest release, such as "v1.2.3"; drafts and prereleases are never the latest.
    public static Version? ParseLatestVersion(ReadOnlySpan<byte> json)
    {
        try
        {
            var reader = new Utf8JsonReader(json);
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
            {
                return null;
            }

            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                var isTag = reader.ValueTextEquals("tag_name"u8);
                _ = reader.Read();
                if (isTag)
                {
                    return reader.TokenType == JsonTokenType.String && TagPattern().Match(reader.GetString()!) is { Success: true } match
                        ? new Version(int.Parse(match.Groups[1].ValueSpan), int.Parse(match.Groups[2].ValueSpan), int.Parse(match.Groups[3].ValueSpan))
                        : null;
                }

                reader.Skip();
            }
        }
        catch (Exception e) when (e is JsonException or OverflowException or FormatException)
        {
            // Not a release, or a version too large to be one.
        }

        return null;
    }

    private static Version Truncate(this Version version) => new(version.Major, version.Minor, Math.Max(version.Build, 0));

    private static unsafe byte[] Download()
    {
        var session = WinHttpOpen($"UserHop/{AppVersion.Text}", AccessTypeAutomaticProxy, null, null, 0);
        nint connection = 0;
        nint request = 0;
        try
        {
            if (session == 0
                || !WinHttpSetTimeouts(session, TimeoutMilliseconds, TimeoutMilliseconds, TimeoutMilliseconds, TimeoutMilliseconds)
                || (connection = WinHttpConnect(session, ApiHost, 443, 0)) == 0
                || (request = WinHttpOpenRequest(connection, "GET", LatestReleasePath, null, null, 0, FlagSecure)) == 0
                || !WinHttpSendRequest(request, "Accept: application/vnd.github+json\r\n", -1, 0, 0, 0, 0)
                || !WinHttpReceiveResponse(request, 0))
            {
                throw Unreachable(Marshal.GetLastPInvokeError());
            }

            uint status = 0;
            var size = (uint)sizeof(uint);
            if (!WinHttpQueryHeaders(request, QueryStatusCode | QueryFlagNumber, 0, &status, ref size, 0))
            {
                throw Unreachable(Marshal.GetLastPInvokeError());
            }

            if (status != 200)
            {
                throw new UserHopException(status is 403 or 429
                    ? "GitHub is limiting requests from this network. Try again in an hour."
                    : $"GitHub answered with HTTP status {status}.");
            }

            using var body = new MemoryStream();
            var buffer = new byte[16 * 1024];
            fixed (byte* pointer = buffer)
            {
                while (true)
                {
                    if (!WinHttpReadData(request, pointer, (uint)buffer.Length, out var read))
                    {
                        throw Unreachable(Marshal.GetLastPInvokeError());
                    }

                    if (read == 0)
                    {
                        break;
                    }

                    if (body.Length + read > MaxResponseBytes)
                    {
                        throw new UserHopException("GitHub's answer was unexpectedly large.");
                    }

                    body.Write(buffer, 0, (int)read);
                }
            }

            return body.ToArray();
        }
        finally
        {
            foreach (var handle in new[] { request, connection, session })
            {
                if (handle != 0)
                {
                    _ = WinHttpCloseHandle(handle);
                }
            }
        }
    }

    // WinHTTP's errors have no system message text.
    private static UserHopException Unreachable(int error) => new(error switch
    {
        12002 => "Couldn't reach GitHub: the connection timed out.",
        12007 or 12029 => "Couldn't reach GitHub. Check the internet connection.",
        12175 => "Couldn't reach GitHub: the secure connection failed.",
        _ => $"Couldn't reach GitHub (WinHTTP error {error}).",
    });

    [GeneratedRegex(@"^v([0-9]+)\.([0-9]+)\.([0-9]+)\z", RegexOptions.CultureInvariant)]
    private static partial Regex TagPattern();
}
