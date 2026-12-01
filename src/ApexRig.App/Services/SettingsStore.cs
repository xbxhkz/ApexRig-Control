using ApexRig.Core.Storage;

namespace ApexRig.App.Services;

/// <summary>Holds the current settings and persists every change immediately.</summary>
public sealed class SettingsStore(string path)
{
    public AppSettings Current { get; private set; } = AppSettings.Load(path);

    public event EventHandler<AppSettings>? Changed;

    public void Update(Func<AppSettings, AppSettings> change)
    {
        var next = change(Current);
        if (next == Current) return;
        Current = next;
        next.Save(path);
        Changed?.Invoke(this, next);
    }
}
