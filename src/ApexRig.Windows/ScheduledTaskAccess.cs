using ApexRig.Core.Platform;

namespace ApexRig.Windows;

/// <summary>Task Scheduler 2.0 through late-bound COM ("Schedule.Service").</summary>
public sealed class ScheduledTaskAccess : IScheduledTaskAccess
{
    private const int HResultFileNotFound = unchecked((int)0x80070002);
    private const int HResultPathNotFound = unchecked((int)0x80070003);

    public bool? IsEnabled(string taskPath)
    {
        var task = Find(taskPath);
        return task is null ? null : (bool)task.Enabled;
    }

    public void SetEnabled(string taskPath, bool enabled)
    {
        var task = Find(taskPath) ?? throw new Core.Engine.TargetMissingException(taskPath);
        task.Enabled = enabled;
    }

    private static dynamic? Find(string taskPath)
    {
        var split = taskPath.LastIndexOf('\\');
        var folder = split <= 0 ? @"\" : taskPath[..split];
        var name = taskPath[(split + 1)..];
        dynamic service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", throwOnError: true)!)!;
        service.Connect();
        try { return service.GetFolder(folder).GetTask(name); }
        // The dynamic COM binder maps these HRESULTs to FileNotFound/DirectoryNotFound rather than COMException.
        catch (Exception ex) when (ex.HResult is HResultFileNotFound or HResultPathNotFound) { return null; }
    }
}
