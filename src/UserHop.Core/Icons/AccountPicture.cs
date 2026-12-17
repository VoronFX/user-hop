using System.Security.Principal;
using Microsoft.Win32;

namespace UserHop;

internal static class AccountPicture
{
    private const string KeyPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\AccountPicture\Users\";
    private const int LargestIconSize = 256;

    // Returns null for accounts that use the default picture. Prefers the smallest picture that
    // still covers the largest icon size: sharp enough and quick to decode.
    public static string? FindFile(SecurityIdentifier user)
    {
        using var key = Registry.LocalMachine.OpenSubKey(KeyPath + user.Value);
        if (key is null)
        {
            return null;
        }

        var pictures = key.GetValueNames()
            .Where(name => name.StartsWith("Image", StringComparison.Ordinal))
            .Select(name => (Size: int.TryParse(name.AsSpan(5), out var size) ? size : 0, Path: key.GetValue(name) as string))
            .Where(picture => picture.Size > 0 && picture.Path is not null && File.Exists(picture.Path))
            .OrderBy(picture => picture.Size)
            .ToList();

        return pictures.FirstOrDefault(picture => picture.Size >= LargestIconSize).Path ?? pictures.LastOrDefault().Path;
    }
}
