using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using static UserHop.Native.NativeMethods;

namespace UserHop.Native;

internal static class ComObjects
{
    private static readonly StrategyBasedComWrappers s_comWrappers = new();

    public static T Create<T>(Guid classId, Guid interfaceId)
        where T : class
    {
        Marshal.ThrowExceptionForHR(CoCreateInstance(classId, 0, ClsctxInprocServer, interfaceId, out var instance));
        try
        {
            return (T)s_comWrappers.GetOrCreateObjectForComInstance(instance, CreateObjectFlags.UniqueInstance);
        }
        finally
        {
            _ = Marshal.Release(instance);
        }
    }
}
