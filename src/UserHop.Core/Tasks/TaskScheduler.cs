using System.Runtime.InteropServices;
using UserHop.Native;

namespace UserHop;

internal sealed class TaskScheduler
{
    private const int TaskCreateOrUpdate = 6;
    private const int TaskLogonInteractiveToken = 3;
    private const int TaskLogonServiceAccount = 5;
    private const int TaskStateQueued = 2;
    private const int TaskStateRunning = 4;
    private const int HResultFileNotFound = unchecked((int)0x80070002);
    private const int HResultPathNotFound = unchecked((int)0x80070003);

    private readonly ITaskService _service;

    private TaskScheduler(ITaskService service) => _service = service;

    public static TaskScheduler Connect()
    {
        var service = ComObjects.Create<ITaskService>(TaskSchedulerIds.TaskSchedulerClass, TaskSchedulerIds.TaskService);
        service.Connect(default, default, default, default);
        return new TaskScheduler(service);
    }

    public static bool IsNotFound(Exception exception) =>
        exception.HResult is HResultFileNotFound or HResultPathNotFound;

    // Returns null if the task doesn't exist or the caller may not read it.
    public string? GetTaskXml(string folderPath, string taskName)
    {
        try
        {
            return _service.GetFolder(folderPath).GetTask(taskName).GetXml();
        }
        catch (Exception e) when (IsNotFound(e) || e is UnauthorizedAccessException)
        {
            return null;
        }
    }

    public IReadOnlyList<string> ListTaskNames(string folderPath)
    {
        const int TaskEnumHidden = 1;
        IRegisteredTaskCollection tasks;
        try
        {
            tasks = _service.GetFolder(folderPath).GetTasks(TaskEnumHidden);
        }
        catch (Exception e) when (IsNotFound(e))
        {
            return [];
        }

        // The collection is 1-based.
        return [.. Enumerable.Range(1, tasks.GetCount()).Select(index => tasks.GetItem(Variant.FromInt32(index)).GetName())];
    }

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

    public bool IsRunning(string folderPath, string taskName)
    {
        try
        {
            return _service.GetFolder(folderPath).GetTask(taskName).GetState() is TaskStateQueued or TaskStateRunning;
        }
        catch (Exception e) when (IsNotFound(e))
        {
            return false;
        }
    }

    public void RegisterForUser(string folderName, string taskName, string xml, Account user, string sddl) =>
        Register(folderName, taskName, xml, user.QualifiedName, TaskLogonInteractiveToken, sddl);

    public void RegisterAsSystem(string folderName, string taskName, string xml, string sddl) =>
        Register(folderName, taskName, xml, "SYSTEM", TaskLogonServiceAccount, sddl);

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

    private void Register(string folderName, string taskName, string xml, string userId, int logonType, string sddl)
    {
        var folder = GetOrCreateFolder(folderName);
        WithBstr(userId, user =>
            WithBstr(sddl, security =>
                _ = folder.RegisterTask(taskName, xml, TaskCreateOrUpdate, user, default, logonType, security)));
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
