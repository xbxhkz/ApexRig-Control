using System.Runtime.InteropServices;
using ApexRig.Core.Platform;

namespace ApexRig.Windows.Nvidia;

/// <summary>
/// NVIDIA driver profile settings through NvAPI DRS. Each operation opens its own session (create → load → work →
/// [save] → destroy), so ApexRig never holds the driver's settings store and sees changes other tools make.
/// </summary>
public sealed unsafe class NvidiaDrs : INvidiaDrs, ApexRig.Core.NvidiaDriver.INvidiaDefaults
{
    private readonly NvApi? _api;
    private readonly Lock _gate = new();

    // Loading the driver's settings store costs ~110 ms, so reads share one loaded session for a short while.
    // Writes always use a fresh session and drop the cached one, so a read after a write sees the change.
    // Changes made by other tools (NVIDIA App) show up once the cache expires.
    public static readonly TimeSpan ReadSessionLifetime = TimeSpan.FromSeconds(2);
    private nint _readSession;
    private long _readSessionStarted;

    public NvidiaDrs()
    {
        try { _api = NvApi.TryLoad(out var reason); UnavailableReason = reason; }
        catch (Exception ex) when (ex is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException)
        {
            UnavailableReason = ex.Message;
        }
    }

    public bool IsAvailable => _api is not null;
    public string? UnavailableReason { get; }

    public string GlobalProfileName() => Session(false, (api, s) =>
    {
        nint h;
        Check(api.GetCurrentGlobalProfile(s, &h), "GetCurrentGlobalProfile");
        return Info(api, s, h).Name;
    });

    public IReadOnlyList<NvidiaProfile> Profiles() => Session(false, (api, s) =>
    {
        uint count;
        Check(api.GetNumProfiles(s, &count), "GetNumProfiles");
        var list = new List<NvidiaProfile>((int)count);
        for (uint i = 0; ; i++)
        {
            nint h;
            var rc = api.EnumProfiles(s, i, &h);
            if (rc == NvApi.EndEnumeration) break;
            Check(rc, "EnumProfiles");
            list.Add(Info(api, s, h));
        }
        return (IReadOnlyList<NvidiaProfile>)list;
    });

    public IReadOnlyList<NvidiaSetting> Settings(string profile) => Session(false, (api, s) =>
    {
        if (Find(api, s, profile) is not { } h) return (IReadOnlyList<NvidiaSetting>)[];
        var total = (uint)Info(api, s, h).SettingCount;
        var result = new List<NvidiaSetting>();
        if (total == 0) return result;
        var buf = (DrsSetting*)NativeMemory.AllocZeroed(total, (nuint)sizeof(DrsSetting));
        try
        {
            // The profile's numOfSettings can exceed what EnumSettings returns (it counts predefined entries the
            // enumeration skips); asking again for "the rest" returns repeats. A short read is the end of the list.
            var seen = new HashSet<uint>();
            uint start = 0;
            while (start < total)
            {
                var requested = total - start;
                var count = requested;
                for (var i = 0; i < count; i++) buf[i].version = DrsSetting.Version;
                var rc = api.EnumSettings(s, h, start, &count, buf);
                if (rc == NvApi.EndEnumeration || count == 0) break;
                Check(rc, "EnumSettings");
                for (var i = 0; i < count; i++)
                    if (seen.Add(buf[i].settingId)) result.Add(ToSetting(buf + i));
                if (count < requested) break;
                start += count;
            }
        }
        finally { NativeMemory.Free(buf); }
        return result;
    });

    public IReadOnlyList<NvidiaAvailableSetting> AvailableSettings() => Session(false, (api, _) =>
    {
        var ids = new uint[8192];
        uint count = (uint)ids.Length;
        fixed (uint* p = ids) Check(api.EnumAvailableSettingIds(p, &count), "EnumAvailableSettingIds");
        count = Math.Min(count, (uint)ids.Length);
        var name = stackalloc char[2048];
        var list = new List<NvidiaAvailableSetting>((int)count);
        var values = (DrsSettingValues*)NativeMemory.AllocZeroed((nuint)sizeof(DrsSettingValues));
        try
        {
            for (var i = 0; i < count; i++)
            {
                new Span<char>(name, 2048).Clear();
                if (api.GetSettingNameFromId(ids[i], name) != NvApi.Ok) continue;
                var (type, valid) = TypeAndValues(api, ids[i], values);
                list.Add(new NvidiaAvailableSetting(ids[i], new string(name).TrimEnd('\0'), valid, type));
            }
        }
        finally { NativeMemory.Free(values); }
        return (IReadOnlyList<NvidiaAvailableSetting>)list;
    });

    public (uint? Value, bool IsSet)? Read(string profile, uint id) => Session(false, (api, s) =>
    {
        if (Find(api, s, profile) is not { } h) return ((uint? Value, bool IsSet)?)null;
        var setting = new DrsSetting { version = DrsSetting.Version };
        var rc = api.GetSetting(s, h, id, &setting);
        if (rc == NvApi.SettingNotFound) return (null, false);
        Check(rc, "GetSetting");
        var own = setting.settingLocation == 0;   // NVDRS_CURRENT_PROFILE_LOCATION (user-set or NVIDIA predefined)
        return (own && setting.settingType == 0 ? *(uint*)setting.currentValue : null, own && setting.isCurrentPredefined == 0);
    });

    public void Write(string profile, uint id, uint value) => Session(true, (api, s) =>
    {
        var h = Find(api, s, profile) ?? throw new InvalidOperationException($"NVIDIA profile '{profile}' doesn't exist");
        var setting = new DrsSetting { version = DrsSetting.Version, settingId = id, settingType = 0 };
        *(uint*)setting.currentValue = value;
        Check(api.SetSetting(s, h, &setting), "SetSetting");
        return 0;
    });

    public void Unset(string profile, uint id) => Session(true, (api, s) =>
    {
        var h = Find(api, s, profile) ?? throw new InvalidOperationException($"NVIDIA profile '{profile}' doesn't exist");
        var rc = api.DeleteProfileSetting(s, h, id);
        if (rc != NvApi.SettingNotFound) Check(rc, "DeleteProfileSetting");   // already not set = nothing to do
        return 0;
    });

    /// <summary>
    /// Every profile back to NVIDIA's defaults (the clean install's reset when setup.exe won't take <c>-clean</c>):
    /// fresh session → load → restore → save → destroy.
    /// </summary>
    public bool RestoreAllDefaults()
    {
        if (_api is not { } api || api.RestoreAllDefaults == null) return false;
        try
        {
            return Session(true, (a, s) =>
            {
                Check(a.RestoreAllDefaults(s), "RestoreAllDefaults");
                return true;
            });
        }
        catch (InvalidOperationException) { return false; }
    }

    /// <summary>The driver's type for a setting; a failed lookup is treated as not editable (Binary), never as a number.</summary>
    private static (NvidiaSettingType, IReadOnlyList<uint>) TypeAndValues(NvApi api, uint id, DrsSettingValues* v)
    {
        new Span<byte>(v, sizeof(DrsSettingValues)).Clear();
        v->version = DrsSettingValues.Version;
        uint max = DrsSettingValues.MaxValues;
        if (api.EnumAvailableSettingValues(id, &max, v) != NvApi.Ok) return (NvidiaSettingType.Binary, []);
        var type = v->settingType switch { 0 => NvidiaSettingType.Dword, 1 => NvidiaSettingType.Binary, _ => NvidiaSettingType.String };
        if (type != NvidiaSettingType.Dword) return (type, []);
        var n = Math.Min(v->numSettingValues, (uint)DrsSettingValues.MaxValues);
        var valid = new List<uint>((int)n);
        for (var k = 0; k < n; k++) valid.Add(*(uint*)(v->settingValues + k * DrsSettingValues.UnionSize));
        return (type, valid);
    }

    private T Session<T>(bool save, Func<NvApi, nint, T> work)
    {
        var api = _api ?? throw new InvalidOperationException($"NVIDIA driver settings are not available: {UnavailableReason}");
        lock (_gate)
        {
            if (!save)
            {
                var s = ReadSession(api);
                try { return work(api, s); }
                catch { DropReadSession(api); throw; }   // never reuse a session after a failure
            }

            DropReadSession(api);
            nint w;
            Check(api.CreateSession(&w), "CreateSession");
            try
            {
                Check(api.LoadSettings(w), "LoadSettings");
                var result = work(api, w);
                Check(api.SaveSettings(w), "SaveSettings");
                return result;
            }
            finally { api.DestroySession(w); }
        }
    }

    private nint ReadSession(NvApi api)
    {
        if (_readSession != 0 && System.Diagnostics.Stopwatch.GetElapsedTime(_readSessionStarted) < ReadSessionLifetime)
            return _readSession;
        DropReadSession(api);
        nint s;
        Check(api.CreateSession(&s), "CreateSession");
        var rc = api.LoadSettings(s);
        if (rc != NvApi.Ok) { api.DestroySession(s); Check(rc, "LoadSettings"); }
        _readSession = s;
        _readSessionStarted = System.Diagnostics.Stopwatch.GetTimestamp();
        return s;
    }

    private void DropReadSession(NvApi api)
    {
        if (_readSession == 0) return;
        api.DestroySession(_readSession);
        _readSession = 0;
    }

    private static nint? Find(NvApi api, nint s, string profile)
    {
        if (profile.Length is 0 or > 2047) return null;
        var name = stackalloc char[2048];
        new Span<char>(name, 2048).Clear();
        profile.AsSpan().CopyTo(new Span<char>(name, 2047));
        nint h;
        var rc = api.FindProfileByName(s, name, &h);
        if (rc == NvApi.ProfileNotFound) return null;
        Check(rc, "FindProfileByName");
        return h;
    }

    private static NvidiaProfile Info(NvApi api, nint s, nint h)
    {
        var p = new DrsProfile { version = DrsProfile.Version };
        Check(api.GetProfileInfo(s, h, &p), "GetProfileInfo");
        return new NvidiaProfile(new string(p.profileName).TrimEnd('\0'), p.isPredefined != 0, (int)p.numOfApps, (int)p.numOfSettings);
    }

    private static NvidiaSetting ToSetting(DrsSetting* st)
    {
        var type = st->settingType switch { 0 => NvidiaSettingType.Dword, 1 => NvidiaSettingType.Binary, _ => NvidiaSettingType.String };
        var dword = type == NvidiaSettingType.Dword;
        var name = new string(st->settingName).TrimEnd('\0');
        return new NvidiaSetting(st->settingId, name.Length > 0 ? name : null, type,
            dword ? *(uint*)st->currentValue : null,
            dword && st->isPredefinedValid != 0 ? *(uint*)st->predefinedValue : null,
            IsSet: st->settingLocation == 0 && st->isCurrentPredefined == 0,   // NVIDIA's predefined values aren't user changes
            st->settingLocation switch { 0 => NvidiaValueSource.Profile, 1 or 2 => NvidiaValueSource.Global, _ => NvidiaValueSource.Default });
    }

    private static void Check(int rc, string what)
    {
        if (rc != NvApi.Ok) throw new InvalidOperationException($"NVIDIA driver call {what} failed ({rc}).");
    }
}
