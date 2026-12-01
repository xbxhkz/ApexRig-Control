using ApexRig.Core.Catalog;

namespace ApexRig.Core.Platform;

/// <summary>RegHive.User resolves to HKEY_USERS\&lt;interactive SID&gt; inside the implementation.</summary>
public interface IRegistryAccess
{
    /// <returns>null when the value or its key is absent.</returns>
    RegistryValue? Read(RegHive hive, string path, string name);

    /// <summary>Creates the key if missing.</summary>
    void Write(RegHive hive, string path, string name, RegistryValue value);

    /// <summary>No-op when absent.</summary>
    void Delete(RegHive hive, string path, string name);
}

public interface IServiceAccess
{
    /// <returns>null when the service does not exist.</returns>
    ServiceStart? GetStartType(string name);
    void SetStartType(string name, ServiceStart start);
    void Stop(string name);

    /// <summary>Starts the service; no-op when it is already running.</summary>
    void Start(string name);
}

public interface IScheduledTaskAccess
{
    /// <returns>null when the task does not exist.</returns>
    bool? IsEnabled(string taskPath);
    void SetEnabled(string taskPath, bool enabled);
}

public interface IShellControl
{
    void RestartExplorer();
}
