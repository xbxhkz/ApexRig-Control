using System.Runtime.InteropServices;
using System.Text.Json;
using ApexRig.Core.Platform;

namespace ApexRig.Windows.Amd;

/// <summary>The ADL application-profile calls <see cref="AdlProfiles"/> needs; a seam so its logic is testable.</summary>
internal interface IAdlCalls : IDisposable
{
    /// <returns>The settings the driver applies to <paramref name="exe"/>, or null when none or unreadable.</returns>
    Dictionary<string, (int Type, string Value)>? Search(string exe);
    bool Create(string name, IReadOnlyList<(string Name, int Type, string Value)> props);
    bool Remove(string name);
    bool Assign(string exe, string profile);
    bool Unassign(string exe);
    void Reload();
}

/// <summary>
/// ADL application profiles, limited to the ones ApexRig created. ADL can't list user profiles, can't say which
/// profile an app uses, and can't change one property of a profile, so ApexRig keeps each profile's properties in a
/// JSON store and re-creates the profile on every change. A new profile starts from the settings the driver already
/// applies to the game (its predefined profile, if any), so creating one changes nothing by itself.
/// </summary>
public sealed class AdlProfiles : IAmdProfiles, IDisposable
{
    private sealed record Entry(string Profile, string Exe, Dictionary<string, Prop> Properties);
    private sealed record Prop(int Type, string Value);

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private readonly IAdlCalls? _calls;
    private readonly string _storePath;
    private readonly Lock _gate = new();
    private readonly List<Entry> _entries;

    /// <param name="storePath">Where ApexRig's profiles are kept, e.g. <c>%ProgramData%\ApexRig\amd-profiles.json</c>.</param>
    public static AdlProfiles Create(string storePath)
    {
        var calls = AdlCalls.TryCreate(out var reason);
        return new AdlProfiles(calls, reason, storePath);
    }

    internal AdlProfiles(IAdlCalls? calls, string? unavailableReason, string storePath)
    {
        _calls = calls;
        UnavailableReason = calls is null ? unavailableReason ?? "AMD's ADL library isn't available." : null;
        _storePath = storePath;
        _entries = Load(storePath);
    }

    public bool IsAvailable => _calls is not null;
    public string? UnavailableReason { get; }

    public IReadOnlyList<AmdAppProfile> Profiles()
    {
        if (_calls is null) return [];
        lock (_gate) return [.. _entries.Select(e => new AmdAppProfile(e.Profile, [e.Exe], false))];
    }

    public AmdAppProfile? ProfileFor(string exe)
    {
        if (_calls is null) return null;
        var n = AmdExe.Normalize(exe);
        lock (_gate)
            return _entries.FirstOrDefault(e => e.Exe == n) is { } e ? new AmdAppProfile(e.Profile, [e.Exe], false) : null;
    }

    public string? ReadProperty(string profile, string property)
    {
        if (_calls is null) return null;
        lock (_gate) return Find(profile)?.Properties.GetValueOrDefault(property)?.Value;
    }

    public void WriteProperty(string profile, string property, string value) => Change(profile, props =>
        props[property] = new Prop(props.GetValueOrDefault(property)?.Type ?? Adl.TypeString, value));

    public void RemoveProperty(string profile, string property) => Change(profile, props => props.Remove(property));

    public void CreateProfile(string profile, string exe)
    {
        var calls = Calls();
        var n = AmdExe.Normalize(exe);
        lock (_gate)
        {
            if (Find(profile) is not null || _entries.Any(e => e.Exe == n))
                throw new InvalidOperationException($"ApexRig already has a profile for {n}.");
            var props = (calls.Search(n) ?? []).ToDictionary(p => p.Key, p => new Prop(p.Value.Type, p.Value.Value), StringComparer.Ordinal);
            var entry = new Entry(profile, n, props);
            if (!calls.Create(profile, Records(props)))
                throw new InvalidOperationException($"The AMD driver refused to create the profile \"{profile}\".");
            if (!calls.Assign(n, profile))
            {
                calls.Remove(profile);
                throw new InvalidOperationException($"The AMD driver refused to assign {n} to \"{profile}\".");
            }
            calls.Reload();
            _entries.Add(entry);
            Save();
        }
    }

    public void DeleteProfile(string profile)
    {
        var calls = Calls();
        lock (_gate)
        {
            var entry = Find(profile) ?? throw new InvalidOperationException($"No ApexRig profile \"{profile}\".");
            calls.Unassign(entry.Exe);
            calls.Remove(profile);
            calls.Reload();
            _entries.Remove(entry);
            Save();
        }
    }

    public void Dispose() => _calls?.Dispose();

    private IAdlCalls Calls() => _calls ?? throw new InvalidOperationException(UnavailableReason);

    private Entry? Find(string profile) => _entries.FirstOrDefault(e => e.Profile == profile);

    /// <summary>Remove, create with the changed properties, re-assign. A refused create puts the old profile back.</summary>
    private void Change(string profile, Action<Dictionary<string, Prop>> edit)
    {
        var calls = Calls();
        lock (_gate)
        {
            var entry = Find(profile) ?? throw new InvalidOperationException($"No ApexRig profile \"{profile}\".");
            var props = new Dictionary<string, Prop>(entry.Properties, StringComparer.Ordinal);
            edit(props);
            calls.Remove(profile);
            if (!calls.Create(profile, Records(props)))
            {
                calls.Create(profile, Records(entry.Properties));
                calls.Assign(entry.Exe, profile);
                calls.Reload();
                throw new InvalidOperationException($"The AMD driver refused to change the profile \"{profile}\".");
            }
            calls.Assign(entry.Exe, profile);
            calls.Reload();
            _entries[_entries.IndexOf(entry)] = entry with { Properties = props };
            Save();
        }
    }

    private static List<(string, int, string)> Records(Dictionary<string, Prop> props) =>
        [.. props.Select(p => (p.Key, p.Value.Type, p.Value.Value))];

    private static List<Entry> Load(string path)
    {
        try
        {
            if (!File.Exists(path)) return [];
            var list = JsonSerializer.Deserialize<List<Entry>>(File.ReadAllText(path), Json) ?? [];
            return [.. list.Where(e => e is { Profile.Length: > 0, Exe.Length: > 0, Properties: not null })
                .Select(e => e with { Properties = new Dictionary<string, Prop>(e.Properties, StringComparer.Ordinal) })];
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { return []; }
    }

    private void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_storePath))!);
        var tmp = _storePath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(_entries, Json));
        File.Move(tmp, _storePath, overwrite: true);
    }
}

/// <summary>The real ADL calls through atiadlxx.dll. One context, used under <see cref="AdlProfiles"/>' lock.</summary>
internal sealed unsafe class AdlCalls : IAdlCalls
{
    private const string Area = "D3D";
    private readonly nint _lib, _ctx;
    private readonly delegate* unmanaged<nint, int> _destroy, _reload;
    private readonly delegate* unmanaged<nint, char*, char*, char*, char*, nint*, int> _search;
    private readonly delegate* unmanaged<nint, char*, char*, int, Adl.PropertyRecordCreate*, int> _create;
    private readonly delegate* unmanaged<nint, char*, char*, int> _remove;
    private readonly delegate* unmanaged<nint, char*, char*, char*, char*, char*, char*, int> _assign;
    private readonly delegate* unmanaged<nint, char*, char*, char*, char*, int> _unassign;

    private AdlCalls(nint lib, nint ctx, nint[] f)
    {
        (_lib, _ctx) = (lib, ctx);
        _destroy = (delegate* unmanaged<nint, int>)f[0];
        _reload = (delegate* unmanaged<nint, int>)f[1];
        _search = (delegate* unmanaged<nint, char*, char*, char*, char*, nint*, int>)f[2];
        _create = (delegate* unmanaged<nint, char*, char*, int, Adl.PropertyRecordCreate*, int>)f[3];
        _remove = (delegate* unmanaged<nint, char*, char*, int>)f[4];
        _assign = (delegate* unmanaged<nint, char*, char*, char*, char*, char*, char*, int>)f[5];
        _unassign = (delegate* unmanaged<nint, char*, char*, char*, char*, int>)f[6];
    }

    private static readonly string[] Exports =
    [
        "ADL2_Main_Control_Destroy",
        "ADL2_ApplicationProfiles_System_Reload",
        "ADL2_ApplicationProfiles_ProfileOfAnApplicationX2_Search",
        "ADL2_ApplicationProfiles_Profile_Create",
        "ADL2_ApplicationProfiles_Profile_Remove",
        "ADL2_ApplicationProfiles_ProfileApplicationX2_Assign",
        "ADL2_ApplicationProfiles_RemoveApplication",
    ];

    public static AdlCalls? TryCreate(out string? reason)
    {
        reason = null;
        if (!NativeLibrary.TryLoad("atiadlxx.dll", out var lib))
        {
            reason = "AMD's display library (atiadlxx.dll) isn't installed.";
            return null;
        }
        var f = new nint[Exports.Length];
        for (var i = 0; i < Exports.Length; i++)
            if (!NativeLibrary.TryGetExport(lib, Exports[i], out f[i]))
            {
                NativeLibrary.Free(lib);
                reason = $"This AMD driver doesn't provide {Exports[i]}.";
                return null;
            }
        if (!NativeLibrary.TryGetExport(lib, "ADL2_Main_Control_Create", out var createCtx))
        {
            NativeLibrary.Free(lib);
            reason = "This AMD driver doesn't provide ADL2_Main_Control_Create.";
            return null;
        }
        nint ctx;
        var rc = ((delegate* unmanaged<delegate* unmanaged[Stdcall]<int, nint>, int, nint*, int>)createCtx)(&Adl.Alloc, 1, &ctx);
        if (rc != Adl.Ok || ctx == 0)
        {
            NativeLibrary.Free(lib);
            reason = $"AMD's display library didn't start (ADL error {rc}).";
            return null;
        }
        return new AdlCalls(lib, ctx, f);
    }

    public Dictionary<string, (int Type, string Value)>? Search(string exe)
    {
        nint profile = 0;
        int rc;
        fixed (char* file = exe, empty = "", area = Area)
            rc = _search(_ctx, file, empty, empty, area, &profile);
        try
        {
            if (rc != Adl.Ok || profile == 0) return null;   // the driver applies no profile to this game
            // A profile exists but can't be read: starting from an empty one would drop the game's driver settings.
            return Adl.Copy(profile) is { } bytes && Adl.ParseProfile(bytes) is { } parsed ? parsed
                : throw new InvalidOperationException("The AMD driver's profile for this game couldn't be read, so ApexRig won't replace it.");
        }
        finally { Adl.Free(profile); }
    }

    public bool Create(string name, IReadOnlyList<(string Name, int Type, string Value)> props)
    {
        var strings = new List<nint>(props.Count * 2);
        try
        {
            var records = new Adl.PropertyRecordCreate[props.Count];
            for (var i = 0; i < props.Count; i++)
            {
                var n = Marshal.StringToHGlobalUni(props[i].Name);
                strings.Add(n);
                var v = Marshal.StringToHGlobalUni(props[i].Value);
                strings.Add(v);
                records[i] = new Adl.PropertyRecordCreate { Name = n, Type = props[i].Type, Value = v };
            }
            fixed (char* area = Area, profile = name)
            fixed (Adl.PropertyRecordCreate* r = records)
                return _create(_ctx, area, profile, records.Length, r) == Adl.Ok;
        }
        finally { strings.ForEach(Marshal.FreeHGlobal); }
    }

    public bool Remove(string name)
    {
        fixed (char* area = Area, profile = name) return _remove(_ctx, area, profile) == Adl.Ok;
    }

    public bool Assign(string exe, string profile)
    {
        fixed (char* file = exe, empty = "", area = Area, p = profile)
            return _assign(_ctx, file, empty, empty, file, area, p) == Adl.Ok;
    }

    public bool Unassign(string exe)
    {
        fixed (char* file = exe, empty = "", area = Area) return _unassign(_ctx, file, empty, empty, area) == Adl.Ok;
    }

    public void Reload() => _reload(_ctx);

    private bool _disposed;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _destroy(_ctx);
        NativeLibrary.Free(_lib);
    }
}
