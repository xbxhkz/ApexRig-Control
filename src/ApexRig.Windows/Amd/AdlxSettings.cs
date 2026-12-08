using System.Runtime.InteropServices;
using ApexRig.Core.Platform;

namespace ApexRig.Windows.Amd;

/// <summary>
/// AMD system-wide 3D settings through ADLX. One GPU: the first discrete AMD GPU, else the first. Every call takes a
/// fresh feature interface and releases it; a failed lookup, a failed call or an older ADLX that lacks a feature makes
/// that feature unsupported, never an exception escaping to the app.
/// </summary>
public sealed unsafe class AdlxSettings : IAmdSettings, IDisposable
{
    private readonly nint _services;
    private readonly nint _gpu;
    private readonly nint _gpuList;
    private readonly nint _library;
    private readonly bool _owned;
    private readonly Lock _gate = new();

    public bool IsAvailable { get; }
    public string? UnavailableReason { get; }
    public string GpuName { get; } = "";

    private AdlxSettings(string reason) => UnavailableReason = reason;

    /// <summary>Over an existing IADLX3DSettingsServices and GPU (tests drive fake vtables through this).</summary>
    internal AdlxSettings(nint services, nint gpu, string gpuName)
    {
        _services = services;
        _gpu = gpu;
        GpuName = gpuName;
        IsAvailable = true;
    }

    private AdlxSettings(nint library, nint services, nint gpuList, nint gpu, string gpuName) : this(services, gpu, gpuName)
    {
        _library = library;
        _gpuList = gpuList;
        _owned = true;
    }

    /// <summary>Loads amdadlx64.dll and initialises ADLX; unavailable (with a reason) when anything is missing.</summary>
    public static AdlxSettings Create()
    {
        try
        {
            if (!NativeLibrary.TryLoad("amdadlx64.dll", out var lib)) return new("amdadlx64.dll not found (no AMD driver, or a driver older than 2023)");
            if (!NativeLibrary.TryGetExport(lib, "ADLXInitialize", out var init) || !NativeLibrary.TryGetExport(lib, "ADLXTerminate", out _))
            {
                NativeLibrary.Free(lib);
                return new("This AMD driver's ADLX has no ADLXInitialize");
            }
            nint system = 0;
            var rc = ((delegate* unmanaged[Cdecl]<ulong, nint*, int>)init)(Adlx.FullVersion, &system);
            if (!Adlx.Succeeded(rc) || system == 0) { Terminate(lib); return new($"ADLX didn't start (code {rc}); the AMD driver may be too old"); }

            if (!Adlx.Succeeded(Adlx.GetObject(system, Adlx.SystemGet3DSettingsServices, out var services)) || services == 0)
            { Terminate(lib); return new("This AMD driver has no 3D settings in ADLX"); }
            if (!Adlx.Succeeded(Adlx.GetObject(system, Adlx.SystemGetGpus, out var list)) || list == 0 || Adlx.Size(list) == 0)
            { Adlx.ReleaseObject(services); Terminate(lib); return new("ADLX found no AMD GPU"); }

            nint chosen = 0, first = 0;
            for (uint i = 0; i < Adlx.Size(list); i++)
            {
                if (!Adlx.Succeeded(Adlx.GetAt(list, Adlx.ListAtGpu, i, out var gpu)) || gpu == 0) continue;
                if (first == 0) first = gpu;
                if (chosen == 0 && Adlx.Succeeded(Adlx.GetInt(gpu, Adlx.GpuType, out var type)) && type == Adlx.GpuTypeDiscrete) chosen = gpu;
                if (gpu != first && gpu != chosen) Adlx.ReleaseObject(gpu);
            }
            if (chosen == 0) chosen = first;
            else if (first != chosen) Adlx.ReleaseObject(first);
            if (chosen == 0) { Adlx.ReleaseObject(list); Adlx.ReleaseObject(services); Terminate(lib); return new("ADLX found no AMD GPU"); }
            Adlx.GetText(chosen, Adlx.GpuName, out var name);
            return new AdlxSettings(lib, services, list, chosen, name?.Trim() ?? "AMD GPU");
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException or SEHException)
        {
            return new($"ADLX couldn't be used: {ex.Message}");
        }
    }

    private static void Terminate(nint lib)
    {
        if (NativeLibrary.TryGetExport(lib, "ADLXTerminate", out var term)) ((delegate* unmanaged[Cdecl]<int>)term)();
        NativeLibrary.Free(lib);
    }

    public bool IsSupported(AmdFeature f)
    {
        if (!IsAvailable) return false;
        lock (_gate) return TryUse(f, _ => true, out _);
    }

    public IReadOnlyList<AmdFieldRange> Ranges(AmdFeature f)
    {
        if (!IsAvailable) return [];
        lock (_gate)
            return TryUse(f, obj => Adlx.Map[f].Fields.Select(field =>
            {
                if (field.Kind == Adlx.Kind.Bool) return new AmdFieldRange(field.Name, 0, 1, 1, [0, 1]);
                if (field.Choices is { } c) return new AmdFieldRange(field.Name, c.Min(), c.Max(), 1, c);
                return Adlx.Succeeded(Adlx.GetRange(obj, field.Range, out var r))
                    ? new AmdFieldRange(field.Name, r.Min, r.Max, Math.Max(1, r.Step), null)
                    : new AmdFieldRange(field.Name, 0, 0, 1, null);
            }).ToList(), out var ranges) ? ranges : [];
    }

    public AmdFeatureState Read(AmdFeature f)
    {
        lock (_gate)
            return TryUse(f, obj =>
            {
                var values = new Dictionary<string, int>(StringComparer.Ordinal);
                foreach (var field in Adlx.Map[f].Fields)
                {
                    int rc, v;
                    if (field.Kind == Adlx.Kind.Bool) { rc = Adlx.GetBool(obj, field.Get, out var b); v = b ? 1 : 0; }
                    else rc = Adlx.GetInt(obj, field.Get, out v);
                    if (!Adlx.Succeeded(rc)) throw new InvalidOperationException($"The AMD driver couldn't read {f} {field.Name} (code {rc}).");
                    values[field.Name] = v;
                }
                return new AmdFeatureState(f, values);
            }, out var state) ? state : throw Unsupported(f);
    }

    /// <summary>Writes the other fields first and "enabled" last (some drivers reject range changes while a feature is off).</summary>
    public void Write(AmdFeatureState s)
    {
        lock (_gate)
            if (!TryUse(s.Feature, obj =>
                {
                    foreach (var field in Adlx.Map[s.Feature].Fields.OrderBy(x => x.Name == "enabled"))
                    {
                        if (!s.Values.TryGetValue(field.Name, out var v)) continue;
                        var rc = field.Kind == Adlx.Kind.Bool ? Adlx.SetBool(obj, field.Set, v != 0) : Adlx.SetInt(obj, field.Set, v);
                        if (!Adlx.Succeeded(rc)) throw new InvalidOperationException($"The AMD driver refused {s.Feature} {field.Name} = {v} (code {rc}).");
                    }
                    return true;
                }, out _)) throw Unsupported(s.Feature);
    }

    public void ResetShaderCache()
    {
        if (!IsAvailable) throw new InvalidOperationException(UnavailableReason);
        lock (_gate)
        {
            if (!Adlx.Succeeded(Adlx.GetForGpu(_services, Adlx.ResetShaderCacheSlot, _gpu, out var obj)) || obj == 0)
                throw new InvalidOperationException("This AMD driver can't reset the shader cache.");
            try
            {
                if (!Adlx.Succeeded(Adlx.GetBool(obj, Adlx.IsSupported, out var ok)) || !ok)
                    throw new InvalidOperationException("This AMD GPU can't reset the shader cache.");
                var rc = Adlx.Call(obj, Adlx.ResetShaderCacheCall);
                if (!Adlx.Succeeded(rc)) throw new InvalidOperationException($"The AMD driver couldn't reset the shader cache (code {rc}).");
            }
            finally { Adlx.ReleaseObject(obj); }
        }
    }

    /// <returns>false when the feature's interface can't be had or reports the feature unsupported.</returns>
    private bool TryUse<T>(AmdFeature f, Func<nint, T> use, out T result)
    {
        result = default!;
        if (!Adlx.Succeeded(Adlx.GetForGpu(_services, Adlx.Map[f].ServiceSlot, _gpu, out var obj)) || obj == 0) return false;
        try
        {
            if (!Adlx.Succeeded(Adlx.GetBool(obj, Adlx.IsSupported, out var supported)) || !supported) return false;
            result = use(obj);
            return true;
        }
        finally { Adlx.ReleaseObject(obj); }
    }

    private static InvalidOperationException Unsupported(AmdFeature f) => new($"{f} isn't supported by this AMD GPU or driver.");

    public void Dispose()
    {
        if (!_owned) return;
        Adlx.ReleaseObject(_gpu);
        Adlx.ReleaseObject(_gpuList);
        Adlx.ReleaseObject(_services);
        Terminate(_library);
    }
}
