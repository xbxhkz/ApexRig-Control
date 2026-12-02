using System.Collections.ObjectModel;
using ApexRig.App.Services;
using ApexRig.Core.Catalog;
using ApexRig.Core.Dynamic;
using ApexRig.Core.Engine;
using ApexRig.Core.Platform;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ApexRig.App.Interrupts;

/// <param name="ConfiguredMsi">"On", "Off", "Driver default" (no override), or "Unsupported device id".</param>
public sealed record DeviceRow(PciDevice Device, MsiClassRef Class, string ConfiguredMsi, InterruptPriority Priority,
    string SupportText, bool IdSupported)
{
    public bool IsCritical => Class.Tier == Tier.Critical;
    public string TierText => Class.Tier.ToString();
    public string BenefitText => $"{Class.Benefit} benefit";
    public string? Location => Device.LocationInfo;
    public static IReadOnlyList<InterruptPriority> PriorityOptions { get; } = Enum.GetValues<InterruptPriority>();

    /// <summary>A Wpf.Ui SymbolRegular name for the device class.</summary>
    public string Icon => Class.Key switch
    {
        "gpu" => "Desktop24",
        "network" => "Globe24",
        "audio" => "Speaker224",
        "usb-xhci" => "UsbStick24",
        "nvme" or "ahci" or "storage-other" => "HardDrive24",
        _ => "Board24",
    };
}

/// <summary>
/// Interrupts page: every present PCI device with its MSI capability and current configuration. Changes are staged as
/// dynamic tweaks (Advanced mode only) so they get preview, restore point, journal and revert like everything else.
/// </summary>
public sealed partial class InterruptsViewModel : ObservableObject
{
    private static readonly string[] GroupOrder = ["gpu", "network", "audio", "usb-xhci", "nvme", "ahci", "storage-other", "other"];

    private readonly CatalogState _state;
    private readonly IDeviceInventory _devices;
    private readonly IRegistryAccess _registry;
    private readonly MsiTweakSource _source;
    private readonly ChangeSet _pending;
    private readonly IReadOnlyList<MsiClassRef> _reference;

    public InterruptsViewModel(CatalogState state, IDeviceInventory devices, IRegistryAccess registry, MsiTweakSource source,
        ChangeSet pending, SettingsStore settings, IReadOnlyList<MsiClassRef> reference)
    {
        _state = state;
        _devices = devices;
        _registry = registry;
        _source = source;
        _pending = pending;
        _reference = reference;
        CanEdit = settings.Current.AdvancedMode;
        settings.Changed += (_, s) => CanEdit = s.AdvancedMode;
        state.Refreshed += (_, _) => OnRefreshed();
        LoadDevices();
    }

    public ObservableCollection<DeviceRow> Devices { get; } = [];
    [ObservableProperty] public partial bool CanEdit { get; private set; }
    [ObservableProperty] public partial string? Warning { get; private set; }

    partial void OnCanEditChanged(bool value)
    {
        StageMsiOnCommand.NotifyCanExecuteChanged();
        StageMsiOffCommand.NotifyCanExecuteChanged();
        StagePriorityCommand.NotifyCanExecuteChanged();
    }

    private bool CanStage(DeviceRow? row) => CanEdit && row is { IdSupported: true };
    private bool CanStagePriority((DeviceRow Row, InterruptPriority Priority) arg) => CanStage(arg.Row);

    [RelayCommand(CanExecute = nameof(CanStage))]
    private void StageMsiOn(DeviceRow? row) => StageMode(row, MsiMode.On);

    [RelayCommand(CanExecute = nameof(CanStage))]
    private void StageMsiOff(DeviceRow? row) => StageMode(row, MsiMode.Off);

    [RelayCommand(CanExecute = nameof(CanStagePriority))]
    private void StagePriority((DeviceRow Row, InterruptPriority Priority) arg)
    {
        if (!CanStagePriority(arg)) return;
        Warning = null;
        _source.RequestPriority(arg.Row.Device.InstanceId, arg.Priority);
        _state.Refresh();
        Stage(MsiTweakSource.PriorityId(arg.Row.Device.InstanceId), arg.Row.Device.Name);
    }

    [RelayCommand]
    private void Refresh() => _state.Refresh();   // OnRefreshed reloads the devices

    private void StageMode(DeviceRow? row, MsiMode mode)
    {
        if (!CanStage(row)) return;
        Warning = null;
        _source.RequestMode(row!.Device.InstanceId, mode);
        _state.Refresh();
        Stage(MsiTweakSource.ModeId(row.Device.InstanceId), row.Device.Name);
    }

    private void Stage(string id, string deviceName)
    {
        if (_state.Catalog.Find(id) is null)
        {
            Warning = $"{deviceName} is no longer present, so nothing was staged.";
            _pending.Remove(id);
            return;
        }
        if (_state.Status.TryGetValue(id, out var s) && s.State == TweakState.Applied)
        {
            Warning = $"{deviceName} is already configured that way.";
            _pending.Remove(id);
            return;
        }
        _pending.Set(id, ChangeKind.Apply);
    }

    private void OnRefreshed()
    {
        // A device that was removed takes its generated tweaks with it; staged applies for them can't run.
        var vanished = _pending.Items.Keys
            .Where(id => id.StartsWith("msi.", StringComparison.Ordinal) && _state.Catalog.Find(id) is null)
            .ToList();
        foreach (var id in vanished) _pending.Remove(id);
        LoadDevices();
    }

    private void LoadDevices()
    {
        IReadOnlyList<PciDevice> present;
        try { present = _devices.PresentPciDevices(); }
        catch (Exception ex)
        {
            Warning = $"Couldn't list PCI devices: {ex.Message}";
            Devices.Clear();
            return;
        }

        var rows = present.Select(ToRow)
            .OrderBy(r => Array.IndexOf(GroupOrder, r.Class.Key) is var i and >= 0 ? i : GroupOrder.Length)
            .ThenBy(r => r.Device.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        Devices.Clear();
        foreach (var r in rows) Devices.Add(r);
    }

    private DeviceRow ToRow(PciDevice d)
    {
        var cls = MsiReference.Classify(d, _reference);
        if (!MsiTweakSource.IsSafeInstanceId(d.InstanceId))
            return new DeviceRow(d, cls, "Unsupported device id", InterruptPriority.Undefined, SupportText(d), false);

        var configured = _registry.Read(RegHive.Machine, MsiTweakSource.MsiPath(d.InstanceId), MsiTweakSource.MsiValueName) switch
        {
            { Data: uint v } => v != 0 ? "On" : "Off",
            null => "Driver default",
            _ => "Unrecognised value",
        };
        var priority = _registry.Read(RegHive.Machine, MsiTweakSource.AffinityPath(d.InstanceId), MsiTweakSource.PriorityValueName) is { Data: uint p }
            && Enum.IsDefined((InterruptPriority)p) ? (InterruptPriority)p : InterruptPriority.Undefined;
        return new DeviceRow(d, cls, configured, priority, SupportText(d), true);
    }

    public static string SupportText(PciDevice d)
    {
        var kind = (d.Support & InterruptSupport.MsiX) != 0 ? "MSI-X"
            : (d.Support & InterruptSupport.Msi) != 0 ? "MSI"
            : (d.Support & InterruptSupport.LineBased) != 0 ? null
            : "";
        if (kind is null) return "Line-based only";
        if (kind.Length == 0) return "Not reported";
        return d.MaxMessages is { } n ? $"{kind}, up to {n} message{(n == 1 ? "" : "s")}" : kind;
    }
}
