using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace UserHop.Native;

// Vtable layouts follow shobjidl_core.h, objidl.h and propsys.h. Methods UserHop never calls are
// declared only to keep the slots in order and have placeholder signatures.

internal static class ShellIds
{
    public static readonly Guid ShellLinkClass = new("00021401-0000-0000-c000-000000000046");
    public static readonly Guid ShellLink = new("000214f9-0000-0000-c000-000000000046");
    public static readonly Guid DestinationListClass = new("77f10cf0-3db5-4966-b520-b7c54fd35ed6");
    public static readonly Guid CustomDestinationList = new("6332debf-87b5-4670-90c0-5e57b408a49e");
    public static readonly Guid EnumerableObjectCollectionClass = new("2d3468c1-36a7-43b6-ac24-d3f02fd9607a");
    public static readonly Guid ObjectCollection = new("5632b1a4-e38a-400a-928a-d4cd63230295");
    public static readonly Guid ObjectArray = new("92ca9dcd-5622-4bba-a805-5e9f541bd8c9");
    public static readonly Guid ShellItem = new("43826d1e-e718-42ee-bc55-a1e261c37bfe");
    public static readonly Guid StartMenuPinClass = new("a2a9545d-a0c2-42b4-9708-a0b2badd77c8");
    public static readonly Guid StartMenuPinnedList = new("4cd19ada-25a5-4a32-b3b7-347bee5be36b");
}

internal static partial class ShellMethods
{
    [LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16)]
    public static partial int SHCreateItemFromParsingName(string path, nint bindContext, in Guid interfaceId, out nint item);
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

    void GetHotkey(out ushort hotkey);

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

    void Load(string fileName, uint mode);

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
    public static readonly PropertyKey IsDestListSeparator = new(new Guid("9f4c2855-9f79-4b39-a8d0-e1d42de1d5f3"), 6);
    public static readonly PropertyKey Title = new(new Guid("f29f85e0-4ff9-1068-ab91-08002b27b3d9"), 2);
}

[GeneratedComInterface(StringMarshalling = StringMarshalling.Utf16)]
[Guid("6332debf-87b5-4670-90c0-5e57b408a49e")]
internal partial interface ICustomDestinationList
{
    void SetAppID(string appId);

    void BeginList(out uint minSlots, in Guid riid, out nint removedDestinations);

    void AppendCategory();

    void AppendKnownCategory();

    void AddUserTasks(IObjectArray tasks);

    void CommitList();

    void GetRemovedDestinations();

    void DeleteList(string appId);

    void AbortList();
}

[GeneratedComInterface]
[Guid("92ca9dcd-5622-4bba-a805-5e9f541bd8c9")]
internal partial interface IObjectArray
{
    void GetCount();

    void GetAt();
}

[GeneratedComInterface]
[Guid("5632b1a4-e38a-400a-928a-d4cd63230295")]
internal partial interface IObjectCollection : IObjectArray
{
    void AddObject(IShellLinkW item);
}

// Also unpins from the taskbar, despite its name.
[GeneratedComInterface]
[Guid("4cd19ada-25a5-4a32-b3b7-347bee5be36b")]
internal partial interface IStartMenuPinnedList
{
    [PreserveSig]
    int RemoveFromList(nint item);
}

// The 64-bit PROPVARIANT layout; UserHop ships only for x64 and ARM64.
[StructLayout(LayoutKind.Explicit, Size = 24)]
internal struct PropVariant
{
    private const ushort VtBool = 11;
    private const ushort VtLpwstr = 31;

    [FieldOffset(0)]
    private ushort _type;

    [FieldOffset(8)]
    private nint _value;

    // VARIANT_TRUE is -1 in the first two bytes of the value.
    public static PropVariant True => new() { _type = VtBool, _value = -1 };

    // The caller keeps ownership of the string memory.
    public static PropVariant FromString(nint utf16String) => new() { _type = VtLpwstr, _value = utf16String };
}
