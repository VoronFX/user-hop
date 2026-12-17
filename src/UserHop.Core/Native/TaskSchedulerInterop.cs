using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace UserHop.Native;

// Vtable layouts follow taskschd.h. Methods UserHop never calls are declared only to keep the
// slots in order and have placeholder signatures; calling them would corrupt the stack.

internal static class TaskSchedulerIds
{
    public static readonly Guid TaskSchedulerClass = new("0f87369f-a4e5-4cfc-bd3e-73e6154572dd");
    public static readonly Guid TaskService = new("2faba4c7-4da9-4013-9697-20cc3fd40f85");
}

[GeneratedComInterface]
[Guid("00020400-0000-0000-c000-000000000046")]
internal partial interface IDispatchSlots
{
    void GetTypeInfoCount();
    void GetTypeInfo();
    void GetIDsOfNames();
    void Invoke();
}

[GeneratedComInterface]
[Guid("2faba4c7-4da9-4013-9697-20cc3fd40f85")]
internal partial interface ITaskService : IDispatchSlots
{
    ITaskFolder GetFolder([MarshalAs(UnmanagedType.BStr)] string path);

    void GetRunningTasks();

    void NewTask();

    void Connect(Variant serverName, Variant user, Variant domain, Variant password);
}

[GeneratedComInterface]
[Guid("8cfac062-a080-4c15-9a88-aa7c2af80dfc")]
internal partial interface ITaskFolder : IDispatchSlots
{
    void GetName();

    void GetPath();

    ITaskFolder GetFolder([MarshalAs(UnmanagedType.BStr)] string path);

    void GetFolders();

    ITaskFolder CreateFolder([MarshalAs(UnmanagedType.BStr)] string subFolderName, Variant sddl);

    void DeleteFolder([MarshalAs(UnmanagedType.BStr)] string subFolderName, int flags);

    IRegisteredTask GetTask([MarshalAs(UnmanagedType.BStr)] string path);

    IRegisteredTaskCollection GetTasks(int flags);

    void DeleteTask([MarshalAs(UnmanagedType.BStr)] string name, int flags);

    IRegisteredTask RegisterTask(
        [MarshalAs(UnmanagedType.BStr)] string path,
        [MarshalAs(UnmanagedType.BStr)] string xmlText,
        int flags,
        Variant userId,
        Variant password,
        int logonType,
        Variant sddl);
}

[GeneratedComInterface]
[Guid("9c86f320-dee3-4dd1-b972-a303f26b061e")]
internal partial interface IRegisteredTask : IDispatchSlots
{
    [return: MarshalAs(UnmanagedType.BStr)]
    string GetName();

    void GetPath();

    void GetState();

    void GetEnabled();

    void PutEnabled();

    nint Run(Variant parameters);

    void RunEx();

    void GetInstances();

    void GetLastRunTime();

    void GetLastTaskResult();

    void GetNumberOfMissedRuns();

    void GetNextRunTime();

    void GetDefinition();

    [return: MarshalAs(UnmanagedType.BStr)]
    string GetXml();
}

[GeneratedComInterface]
[Guid("86627eb4-42a7-41e4-a4d9-ac33a72f2d52")]
internal partial interface IRegisteredTaskCollection : IDispatchSlots
{
    int GetCount();

    IRegisteredTask GetItem(Variant index);
}

// The 64-bit VARIANT layout; UserHop ships only for x64 and ARM64.
[StructLayout(LayoutKind.Explicit, Size = 24)]
internal struct Variant
{
    private const ushort VtI4 = 3;
    private const ushort VtBstr = 8;

    [FieldOffset(0)]
    private ushort _type;

    [FieldOffset(8)]
    private nint _value;

    // The caller keeps ownership of the BSTR and frees it after the call.
    public static Variant FromBstr(nint bstr) => new() { _type = VtBstr, _value = bstr };

    public static Variant FromInt32(int value) => new() { _type = VtI4, _value = value };
}
