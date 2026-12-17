using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using UserHop.Native;
using static UserHop.Native.NativeMethods;

namespace UserHop;

internal sealed class TaskScheduler
{
    private const int TaskCreateOrUpdate = 6;
    private const int TaskLogonInteractiveToken = 3;
    private const int HResultFileNotFound = unchecked((int)0x80070002);
    private const int HResultPathNotFound = unchecked((int)0x80070003);

    private static readonly StrategyBasedComWrappers s_comWrappers = new();

    private readonly ITaskService _service;

    private TaskScheduler(ITaskService service) => _service = service;

    public static TaskScheduler Connect()
    {
        Marshal.ThrowExceptionForHR(CoCreateInstance(
            TaskSchedulerIds.TaskSchedulerClass, 0, ClsctxInprocServer, TaskSchedulerIds.TaskService, out var instance));
        try
        {
            var service = (ITaskService)s_comWrappers.GetOrCreateObjectForComInstance(instance, CreateObjectFlags.UniqueInstance);
            service.Connect(default, default, default, default);
            return new TaskScheduler(service);
        }
        finally
        {
            _ = Marshal.Release(instance);
        }
    }

    public static bool IsNotFound(Exception exception) =>
        exception.HResult is HResultFileNotFound or HResultPathNotFound;

    public void Run(string folderPath, string taskName, string argument)
    {
        var task = _service.GetFolder(folderPath).GetTask(taskName);
        WithBstr(argument, parameter =>
        {
            var runningTask = task.Run(parameter);
            if (runningTask != 0)
            {
                _ = Marshal.Release(runningTask);
            }
        });
    }

    public void Register(string folderName, string taskName, string xml, Account user, string sddl)
    {
        var folder = GetOrCreateFolder(folderName);
        WithBstr(user.QualifiedName, userId =>
            WithBstr(sddl, security =>
                _ = folder.RegisterTask(taskName, xml, TaskCreateOrUpdate, userId, default, TaskLogonInteractiveToken, security)));
    }

    public void DeleteTask(string folderPath, string taskName)
    {
        try
        {
            _service.GetFolder(folderPath).DeleteTask(taskName, 0);
        }
        catch (Exception e) when (IsNotFound(e))
        {
        }
    }

    public void DeleteFolder(string folderName)
    {
        try
        {
            _service.GetFolder(@"\").DeleteFolder(folderName, 0);
        }
        catch (Exception e) when (IsNotFound(e))
        {
        }
    }

    private static void WithBstr(string value, Action<Variant> action)
    {
        var bstr = Marshal.StringToBSTR(value);
        try
        {
            action(Variant.FromBstr(bstr));
        }
        finally
        {
            Marshal.FreeBSTR(bstr);
        }
    }

    private ITaskFolder GetOrCreateFolder(string folderName)
    {
        try
        {
            return _service.GetFolder(@"\" + folderName);
        }
        catch (Exception e) when (IsNotFound(e))
        {
            return _service.GetFolder(@"\").CreateFolder(folderName, default);
        }
    }
}
