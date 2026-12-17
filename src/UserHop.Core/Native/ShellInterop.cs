using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace UserHop.Native;

// Vtable layouts follow shobjidl_core.h, objidl.h and propsys.h. Methods UserHop never calls are
// declared only to keep the slots in order and have placeholder signatures.

internal static class ShellIds
{
    public static readonly Guid ShellLinkClass = new("00021401-0000-0000-c000-000000000046");
    public static readonly Guid ShellLink = new("000214f9-0000-0000-c000-000000000046");
}

[GeneratedComInterface(StringMarshalling = StringMarshalling.Utf16)]
[Guid("000214f9-0000-0000-c000-000000000046")]
internal partial interface IShellLinkW
{
    void GetPath();

    void GetIDList();

    void SetIDList();

    void GetDescription();

    void SetDescription(string description);

    void GetWorkingDirectory();

    void SetWorkingDirectory(string directory);

    void GetArguments();

    void SetArguments(string arguments);

    void GetHotkey();

    void SetHotkey(ushort hotkey);

    void GetShowCmd();

    void SetShowCmd(int showCommand);

    void GetIconLocation();

    void SetIconLocation(string iconPath, int iconIndex);

    void SetRelativePath();

    void Resolve();

    void SetPath(string file);
}

[GeneratedComInterface]
[Guid("0000010c-0000-0000-c000-000000000046")]
internal partial interface IPersist
{
    void GetClassID();
}

[GeneratedComInterface(StringMarshalling = StringMarshalling.Utf16)]
[Guid("0000010b-0000-0000-c000-000000000046")]
internal partial interface IPersistFile : IPersist
{
    void IsDirty();

    void Load();

    void Save(string fileName, [MarshalAs(UnmanagedType.Bool)] bool remember);
}

[GeneratedComInterface]
[Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99")]
internal partial interface IPropertyStore
{
    void GetCount();

    void GetAt();

    void GetValue();

    void SetValue(in PropertyKey key, in PropVariant value);

    void Commit();
}

[StructLayout(LayoutKind.Sequential)]
internal readonly record struct PropertyKey(Guid FormatId, uint PropertyId)
{
    public static readonly PropertyKey AppUserModelId = new(new Guid("9f4c2855-9f79-4b39-a8d0-e1d42de1d5f3"), 5);
}

// The 64-bit PROPVARIANT layout; UserHop ships only for x64 and ARM64.
[StructLayout(LayoutKind.Explicit, Size = 24)]
internal struct PropVariant
{
    private const ushort VtLpwstr = 31;

    [FieldOffset(0)]
    private ushort _type;

    [FieldOffset(8)]
    private nint _value;

    // The caller keeps ownership of the string memory.
    public static PropVariant FromString(nint utf16String) => new() { _type = VtLpwstr, _value = utf16String };
}
