using System.Runtime.InteropServices;
using System.Text;
using ApexRig.Core.Platform;

namespace ApexRig.Windows.Intel;

/// <summary>
/// Intel 3D settings through IGCL (ControlLib.dll, loaded only from System32). The adapter is the first discrete Intel
/// GPU, else the first integrated one. Features are decided from <c>ctlGetSupported3DCapabilities</c>: one the driver
/// doesn't report is hidden, one ApexRig doesn't know is ignored. IGCL has no call that lists or removes per-app
/// entries, so <see cref="Apps"/> is null and <see cref="CanRemoveApp"/> false.
/// </summary>
public sealed unsafe class IgclSettings : IIntelSettings, IDisposable
{
    /// <summary>What the driver reports for one feature (also how tests describe a fake driver).</summary>
    /// <param name="Conflicts">ctl_3d_feature_t bitmask.</param>
    /// <param name="SupportedTypes">Enum features: bit n set = value n supported (flip modes: flag 1&lt;&lt;n).</param>
    internal sealed record Cap(IntelFeature Feature, int ValueType, bool PerApp, long Conflicts, ulong SupportedTypes,
        int Min, int Max, int Default);

    /// <summary>Whether per-app values need IGCL's global-or-per-app switch on. Set from the laptop probe (Task 2 ledger).</summary>
    internal const bool NeedsSwitch = false;

    private readonly Lock _gate = new();
    private readonly Igcl.Api? _api;
    private readonly nint _lib, _handle, _adapter;
    private readonly IReadOnlyDictionary<IntelFeature, Cap> _caps;
    private readonly bool _hasSwitch;
    private bool _disposed;

    public bool IsAvailable { get; }
    public string? UnavailableReason { get; }
    public string AdapterName { get; } = "";
    public bool IsDiscrete { get; }

    private IgclSettings(string reason)
    {
        UnavailableReason = reason;
        _caps = new Dictionary<IntelFeature, Cap>();
    }

    private IgclSettings(Igcl.Api? api, nint lib, nint handle, nint adapter, string name, bool discrete,
        IReadOnlyList<Cap> caps, bool hasSwitch)
    {
        (_api, _lib, _handle, _adapter, AdapterName, IsDiscrete, _hasSwitch) = (api, lib, handle, adapter, name, discrete, hasSwitch);
        _caps = caps.Where(c => c.ValueType is Igcl.TypeBool or Igcl.TypeInt or Igcl.TypeUInt or Igcl.TypeEnum)
            .GroupBy(c => c.Feature).ToDictionary(g => g.Key, g => g.First());
        IsAvailable = true;
    }

    /// <summary>A driver with these features and no native connection: listing works, reads and writes are refused.</summary>
    internal static IgclSettings ForTest(IReadOnlyList<Cap> caps) => new(null, 0, 0, 0, "Test Intel GPU", false, caps, false);

    /// <returns>null when this IGCL version is usable (same major version as the header ApexRig was built against).</returns>
    internal static string? VersionProblem(uint supported) =>
        Igcl.Major(supported) == Igcl.Major(Igcl.ImplVersion) ? null
            : $"Intel driver settings aren't available: this driver's control library is version {Igcl.Major(supported)}.{Igcl.Minor(supported)}, " +
              $"ApexRig supports {Igcl.Major(Igcl.ImplVersion)}.x.";

    /// <param name="dllPath">Tests only; defaults to System32\ControlLib.dll (never a bare name: DLL planting).</param>
    public static IgclSettings Create(string? dllPath = null)
    {
        var path = dllPath ?? Path.Combine(Environment.SystemDirectory, "ControlLib.dll");
        nint lib = 0, handle = 0;
        Igcl.Api? api = null;
        try
        {
            if (!File.Exists(path) || !NativeLibrary.TryLoad(path, out lib))
                return new("Intel driver settings aren't available: Intel's control library (ControlLib.dll) isn't installed — " +
                           "no Intel GPU, a driver older than 2022, or graphics older than 12th-gen Intel.");
            api = Igcl.Api.Load(lib);
            if (api is null) return Fail(api, lib, handle, "Intel driver settings aren't available: this driver's control library is missing functions ApexRig needs.");

            var init = new Igcl.InitArgs { Size = (uint)sizeof(Igcl.InitArgs), AppVersion = Igcl.ImplVersion };
            var r = api.Init(&init, &handle);
            if (r != Igcl.Success || handle == 0) return Fail(api, lib, handle, $"Intel driver settings aren't available: the control library didn't start (0x{r:X8}).");
            if (VersionProblem(init.SupportedVersion) is { } problem) return Fail(api, lib, handle, problem);

            if (PickAdapter(api, handle) is not var (adapter, name, discrete))
                return Fail(api, lib, handle, "Intel driver settings aren't available: the control library found no Intel graphics adapter.");
            var caps = ReadCaps(api, adapter, out var hasSwitch);
            return new IgclSettings(api, lib, handle, adapter, name, discrete, caps, hasSwitch);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return Fail(api, lib, handle, $"Intel driver settings aren't available: {ex.Message}");
        }

        static IgclSettings Fail(Igcl.Api? api, nint lib, nint handle, string reason)
        {
            if (api is not null && handle != 0) api.Close(handle);
            if (lib != 0) NativeLibrary.Free(lib);
            return new(reason);
        }
    }

    private static (nint Adapter, string Name, bool Discrete)? PickAdapter(Igcl.Api api, nint handle)
    {
        uint count = 0;
        if (api.EnumerateDevices(handle, &count, null) != Igcl.Success || count == 0) return null;
        var devices = new nint[count];
        fixed (nint* p = devices)
            if (api.EnumerateDevices(handle, &count, p) != Igcl.Success) return null;

        (nint, string, bool)? integrated = null;
        foreach (var d in devices.Take((int)count))
        {
            long luid = 0;
            var props = new Igcl.AdapterProperties
            {
                Size = (uint)sizeof(Igcl.AdapterProperties), Version = 2, DeviceId = (nint)(&luid), DeviceIdSize = sizeof(long),
            };
            if (api.GetDeviceProperties(d, &props) != Igcl.Success) continue;
            if (props.PciVendorId != Igcl.IntelVendor || (props.SupportedFunctions & Igcl.Supports3D) == 0) continue;
            var name = Encoding.ASCII.GetString(props.Name, 100).TrimEnd('\0').Trim();
            if ((props.AdapterFlags & Igcl.AdapterIntegrated) == 0) return (d, name, true);
            integrated ??= (d, name, false);
        }
        return integrated;
    }

    private static List<Cap> ReadCaps(Igcl.Api api, nint adapter, out bool hasSwitch)
    {
        hasSwitch = false;
        var caps = new Igcl.FeatureCaps { Size = (uint)sizeof(Igcl.FeatureCaps) };
        if (api.GetSupported3DCapabilities(adapter, &caps) != Igcl.Success || caps.NumSupportedFeatures == 0) return [];
        var details = new Igcl.FeatureDetails[caps.NumSupportedFeatures];
        var list = new List<Cap>();
        fixed (Igcl.FeatureDetails* p = details)
        {
            caps.FeatureDetails = p;
            if (api.GetSupported3DCapabilities(adapter, &caps) != Igcl.Success) return [];
            for (var i = 0; i < Math.Min(caps.NumSupportedFeatures, (uint)details.Length); i++)
            {
                var d = p[i];
                if (d.FeatureType == Igcl.GlobalOrPerApp) hasSwitch = true;
                if (!Igcl.FeatureById.TryGetValue(d.FeatureType, out var f)) continue;
                var def = d.ValueType switch
                {
                    Igcl.TypeBool => d.Value.DefaultEnable != 0 ? 1 : 0,
                    Igcl.TypeEnum => (int)d.Value.DefaultType,
                    _ => d.Value.DefaultEnable != 0 ? d.Value.Default : 0,
                };
                list.Add(new Cap(f, d.ValueType, d.PerAppSupport != 0, d.ConflictingFeatures, d.Value.SupportedTypes,
                    d.Value.Min, d.Value.Max, def));
            }
        }
        return list;
    }

    public IReadOnlyList<IntelFeatureInfo> Supported() => _caps.Values.OrderBy(c => c.Feature).Select(Info).ToList();

    private static IntelFeatureInfo Info(Cap c)
    {
        var conflicts = Enumerable.Range(0, 63).Where(b => (c.Conflicts & (1L << b)) != 0 && b != Igcl.FeatureId[c.Feature])
            .Select(b => Igcl.FeatureById.TryGetValue(b, out var f) ? f : (IntelFeature?)null).OfType<IntelFeature>().ToList();
        // Flip modes are flag bits, but Intel's own UI picks exactly one mode: shown as a single choice (IsFlags false).
        var flags = c.Feature == IntelFeature.GamingFlipModes;
        return c.ValueType switch
        {
            Igcl.TypeBool => new(c.Feature, c.PerApp, conflicts, 0, 1, [0, 1], false),
            Igcl.TypeEnum => new(c.Feature, c.PerApp, conflicts, 0, 0, c.SupportedTypes != 0
                ? Enumerable.Range(0, 64).Where(b => (c.SupportedTypes & (1UL << b)) != 0).Select(b => flags ? 1 << b : b).ToList()
                : Igcl.HeaderChoices.TryGetValue(c.Feature, out var known) ? known : [], false),
            _ => new(c.Feature, c.PerApp, conflicts, Math.Min(0, c.Min), c.Max, null, false),   // 0 = off
        };
    }

    private Cap CapFor(IntelFeature f) =>
        _caps.TryGetValue(f, out var c) ? c : throw new InvalidOperationException($"This Intel driver doesn't support {f}.");

    /// <summary>
    /// A value never stored reads as CTL_RESULT_ERROR_DATA_NOT_FOUND: globally that's the feature's default (off for
    /// number features); for a game it means the game follows the global value.
    /// </summary>
    public int Read(IntelFeature f, string? app)
    {
        var c = CapFor(f);
        if (!TryCall(Igcl.FeatureId[f], c.ValueType, app, set: false, default, out var g))
            return app is null ? c.Default : Read(f, null);
        return c.ValueType switch
        {
            Igcl.TypeBool => g.Value.Enable != 0 ? 1 : 0,
            Igcl.TypeEnum => (int)g.Value.EnumType,
            _ => g.Value.Enable != 0 ? g.Value.Value : 0,
        };
    }

    public void Write(IntelFeature f, string? app, int value)
    {
        var c = CapFor(f);
        var v = c.ValueType switch
        {
            Igcl.TypeBool => new Igcl.Property { Enable = (byte)(value != 0 ? 1 : 0) },
            Igcl.TypeEnum => new Igcl.Property { EnumType = (uint)value },
            _ => new Igcl.Property { Enable = (byte)(value != 0 ? 1 : 0), Value = value },
        };
        Call(Igcl.FeatureId[f], c.ValueType, app, set: true, v);
    }

    private Igcl.FeatureGetSet Call(int feature, int valueType, string? app, bool set, Igcl.Property value)
    {
        if (!TryCall(feature, valueType, app, set, value, out var g))
            throw new InvalidOperationException($"Intel's driver has no value for this setting{(app is null ? "" : $" for {app}")}.");
        return g;
    }

    /// <returns>false when the driver has no stored value (CTL_RESULT_ERROR_DATA_NOT_FOUND); other failures throw.</returns>
    private bool TryCall(int feature, int valueType, string? app, bool set, Igcl.Property value, out Igcl.FeatureGetSet result)
    {
        if (_api is null) throw new InvalidOperationException("Intel driver settings aren't connected.");
        var name = app ?? "";
        if (name.Length > IntelExe.MaxLength || name.Any(ch => ch > 0x7E || ch < 0x20))
            throw new InvalidOperationException($"{name} can't be passed to Intel's settings (plain ASCII names only).");
        var bytes = Encoding.ASCII.GetBytes(name + "\0");
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            fixed (byte* n = bytes)
            {
                var g = new Igcl.FeatureGetSet
                {
                    Size = (uint)sizeof(Igcl.FeatureGetSet), FeatureType = feature, ApplicationName = (nint)n,
                    ApplicationNameLength = (sbyte)name.Length, Set = (byte)(set ? 1 : 0), ValueType = valueType, Value = value,
                };
                var r = _api.GetSet3DFeature(_adapter, &g);
                result = g;
                if (r == Igcl.DataNotFound && !set) return false;
                if (r != Igcl.Success)
                    throw new InvalidOperationException(
                        $"Intel's driver refused to {(set ? "change" : "read")} this setting{(app is null ? "" : $" for {app}")} (0x{r:X8}).");
                return true;
            }
        }
    }

    public bool HasEntry(string app) => true;          // IGCL can't tell; never remove what can't be seen
    public IReadOnlyList<string>? Apps() => null;      // IGCL has no call that lists per-app entries
    public bool CanRemoveApp => false;                 // …nor one that removes them
    public void RemoveApp(string app) => throw new InvalidOperationException("Intel's control library can't remove an application's settings.");

    public bool PerAppNeedsSwitch => NeedsSwitch && _hasSwitch;

    public bool PerAppSwitchOn =>
        _hasSwitch && TryCall(Igcl.GlobalOrPerApp, Igcl.TypeEnum, null, false, default, out var g) && g.Value.EnumType == Igcl.PerAppTypePerApp;

    /// <summary>The switch's stored ctl_3d_global_or_per_app_types_t value; null when none is stored.</summary>
    internal int? PerAppSwitchValue =>
        _hasSwitch && TryCall(Igcl.GlobalOrPerApp, Igcl.TypeEnum, null, false, default, out var g) ? (int)g.Value.EnumType : null;

    public void SetPerAppSwitch(bool on)
    {
        if (!_hasSwitch) throw new InvalidOperationException("This Intel driver has no per-game settings switch.");
        Call(Igcl.GlobalOrPerApp, Igcl.TypeEnum, null, true,
            new Igcl.Property { EnumType = on ? Igcl.PerAppTypePerApp : Igcl.PerAppTypeGlobal });
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            if (_api is not null && _handle != 0) _api.Close(_handle);
            if (_lib != 0) NativeLibrary.Free(_lib);
        }
    }
}
