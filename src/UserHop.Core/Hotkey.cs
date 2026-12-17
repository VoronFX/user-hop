using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using UserHop.Native;

namespace UserHop;

// A shortcut hotkey in the format IShellLink.SetHotkey takes: the virtual-key code in the low byte
// and HOTKEYF_* modifier flags in the high byte.
internal readonly record struct Hotkey(ushort Value)
{
    private const int ShiftFlag = 0x01;
    private const int ControlFlag = 0x02;
    private const int AltFlag = 0x04;
    private const int ExtendedFlag = 0x08;

    private int Modifiers => Value >> 8;

    private int VirtualKey => Value & 0xFF;

    // Accepts "Ctrl+Alt+1", "ctrl + shift + F5" and the like: Ctrl or Alt, optionally Shift, then a
    // letter, digit or F1–F24. Windows ignores shortcut hotkeys without Ctrl or Alt.
    public static bool TryParse(string text, [NotNullWhen(true)] out Hotkey? hotkey)
    {
        hotkey = null;
        var parts = text.Split('+', StringSplitOptions.TrimEntries);
        if (parts.Length < 2 || parts.Any(string.IsNullOrEmpty))
        {
            return false;
        }

        var modifiers = 0;
        foreach (var part in parts[..^1])
        {
            var flag = part.ToUpperInvariant() switch
            {
                "CTRL" or "CONTROL" => ControlFlag,
                "ALT" => AltFlag,
                "SHIFT" => ShiftFlag,
                _ => 0,
            };
            if (flag == 0 || (modifiers & flag) != 0)
            {
                return false;
            }

            modifiers |= flag;
        }

        if ((modifiers & (ControlFlag | AltFlag)) == 0 || !TryParseKey(parts[^1], out var virtualKey))
        {
            return false;
        }

        hotkey = new Hotkey((ushort)((modifiers << 8) | virtualKey));
        return true;
    }

    public override string ToString()
    {
        var parts = new List<string>();
        if ((Modifiers & ControlFlag) != 0)
        {
            parts.Add("Ctrl");
        }

        if ((Modifiers & AltFlag) != 0)
        {
            parts.Add("Alt");
        }

        if ((Modifiers & ShiftFlag) != 0)
        {
            parts.Add("Shift");
        }

        parts.Add(VirtualKey switch
        {
            >= 0x70 and <= 0x87 => $"F{VirtualKey - 0x70 + 1}",
            >= '0' and <= '9' or >= 'A' and <= 'Z' => ((char)VirtualKey).ToString(),
            _ => KeyName(),
        });
        return string.Join('+', parts);
    }

    // A key set in the shortcut's Properties can be any key; this names it as the keyboard layout does.
    private unsafe string KeyName()
    {
        var scanCode = NativeMethods.MapVirtualKey((uint)VirtualKey, NativeMethods.MapvkVkToVsc);
        // Home, the arrows and the like share scan codes with the number pad; without the extended
        // bit they'd be named "Num 7" and so on.
        var isExtended = (Modifiers & ExtendedFlag) != 0 || VirtualKey is >= 0x21 and <= 0x2E;
        var keyParameter = (int)(scanCode << 16) | (isExtended ? 1 << 24 : 0);
        var name = stackalloc char[64];
        var length = NativeMethods.GetKeyNameText(keyParameter, name, 64);
        return length > 0 ? new string(name, 0, length) : $"key 0x{VirtualKey:X2}";
    }

    private static bool TryParseKey(string key, out int virtualKey)
    {
        virtualKey = 0;
        if (key.Length == 1 && char.IsAsciiLetterOrDigit(key[0]))
        {
            virtualKey = char.ToUpperInvariant(key[0]);
            return true;
        }

        if (key.Length is 2 or 3
            && key[0] is 'F' or 'f'
            && int.TryParse(key.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var number)
            && number is >= 1 and <= 24
            && key[1] != '0')
        {
            virtualKey = 0x70 + number - 1;
            return true;
        }

        return false;
    }
}
