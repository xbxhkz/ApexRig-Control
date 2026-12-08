using System.Runtime.InteropServices;

namespace ApexRig.Windows.Nvidia;

/// <summary>
/// nvapi64.dll entry points, resolved through nvapi_QueryInterface with the ids from NVIDIA's NVAPI SDK (MIT).
/// Every function must resolve, otherwise the feature is reported unavailable.
/// </summary>
internal sealed unsafe class NvApi
{
    public const int Ok = 0;
    public const int EndEnumeration = -7;
    public const int SettingNotFound = -160;
    public const int ProfileNotFound = -163;

    public delegate* unmanaged[Cdecl]<int> Initialize;
    public delegate* unmanaged[Cdecl]<nint*, int> CreateSession;
    public delegate* unmanaged[Cdecl]<nint, int> LoadSettings;
    public delegate* unmanaged[Cdecl]<nint, int> SaveSettings;
    public delegate* unmanaged[Cdecl]<nint, int> DestroySession;
    public delegate* unmanaged[Cdecl]<nint, nint*, int> GetCurrentGlobalProfile;
    public delegate* unmanaged[Cdecl]<nint, nint, DrsProfile*, int> GetProfileInfo;
    public delegate* unmanaged[Cdecl]<nint, uint*, int> GetNumProfiles;
    public delegate* unmanaged[Cdecl]<nint, uint, nint*, int> EnumProfiles;
    public delegate* unmanaged[Cdecl]<nint, char*, nint*, int> FindProfileByName;
    public delegate* unmanaged[Cdecl]<nint, nint, uint, uint*, DrsSetting*, int> EnumSettings;
    public delegate* unmanaged[Cdecl]<nint, nint, uint, DrsSetting*, int> GetSetting;
    public delegate* unmanaged[Cdecl]<nint, nint, DrsSetting*, int> SetSetting;
    public delegate* unmanaged[Cdecl]<nint, nint, uint, int> DeleteProfileSetting;
    public delegate* unmanaged[Cdecl]<uint*, uint*, int> EnumAvailableSettingIds;
    public delegate* unmanaged[Cdecl]<uint, char*, int> GetSettingNameFromId;
    public delegate* unmanaged[Cdecl]<uint, uint*, DrsSettingValues*, int> EnumAvailableSettingValues;
    /// <summary>Optional (only the clean install's fallback reset uses it): null when the driver doesn't export it.</summary>
    public delegate* unmanaged[Cdecl]<nint, int> RestoreAllDefaults;

    private NvApi() { }

    /// <returns>null with a reason when nvapi64.dll is missing or any function can't be resolved.</returns>
    public static NvApi? TryLoad(out string? reason)
    {
        reason = null;
        if (!NativeLibrary.TryLoad("nvapi64.dll", out var lib)) { reason = "nvapi64.dll not found (no NVIDIA driver)"; return null; }
        if (!NativeLibrary.TryGetExport(lib, "nvapi_QueryInterface", out var qiPtr)) { reason = "nvapi_QueryInterface missing"; return null; }
        var qi = (delegate* unmanaged[Cdecl]<uint, nint>)qiPtr;
        var missing = new List<string>();
        nint F(uint id, string name)
        {
            var p = qi(id);
            if (p == 0) missing.Add(name);
            return p;
        }

        var api = new NvApi
        {
            Initialize = (delegate* unmanaged[Cdecl]<int>)F(0x0150E828, "Initialize"),
            CreateSession = (delegate* unmanaged[Cdecl]<nint*, int>)F(0x0694D52E, "DRS_CreateSession"),
            LoadSettings = (delegate* unmanaged[Cdecl]<nint, int>)F(0x375DBD6B, "DRS_LoadSettings"),
            SaveSettings = (delegate* unmanaged[Cdecl]<nint, int>)F(0xFCBC7E14, "DRS_SaveSettings"),
            DestroySession = (delegate* unmanaged[Cdecl]<nint, int>)F(0xDAD9CFF8, "DRS_DestroySession"),
            GetCurrentGlobalProfile = (delegate* unmanaged[Cdecl]<nint, nint*, int>)F(0x617BFF9F, "DRS_GetCurrentGlobalProfile"),
            GetProfileInfo = (delegate* unmanaged[Cdecl]<nint, nint, DrsProfile*, int>)F(0x61CD6FD6, "DRS_GetProfileInfo"),
            GetNumProfiles = (delegate* unmanaged[Cdecl]<nint, uint*, int>)F(0x1DAE4FBC, "DRS_GetNumProfiles"),
            EnumProfiles = (delegate* unmanaged[Cdecl]<nint, uint, nint*, int>)F(0xBC371EE0, "DRS_EnumProfiles"),
            FindProfileByName = (delegate* unmanaged[Cdecl]<nint, char*, nint*, int>)F(0x7E4A9A0B, "DRS_FindProfileByName"),
            EnumSettings = (delegate* unmanaged[Cdecl]<nint, nint, uint, uint*, DrsSetting*, int>)F(0xAE3039DA, "DRS_EnumSettings"),
            GetSetting = (delegate* unmanaged[Cdecl]<nint, nint, uint, DrsSetting*, int>)F(0x73BF8338, "DRS_GetSetting"),
            SetSetting = (delegate* unmanaged[Cdecl]<nint, nint, DrsSetting*, int>)F(0x577DD202, "DRS_SetSetting"),
            DeleteProfileSetting = (delegate* unmanaged[Cdecl]<nint, nint, uint, int>)F(0xE4A26362, "DRS_DeleteProfileSetting"),
            EnumAvailableSettingIds = (delegate* unmanaged[Cdecl]<uint*, uint*, int>)F(0xF020614A, "DRS_EnumAvailableSettingIds"),
            GetSettingNameFromId = (delegate* unmanaged[Cdecl]<uint, char*, int>)F(0xD61CBE6E, "DRS_GetSettingNameFromId"),
            EnumAvailableSettingValues = (delegate* unmanaged[Cdecl]<uint, uint*, DrsSettingValues*, int>)F(0x2EC39F90, "DRS_EnumAvailableSettingValues"),
        };
        if (missing.Count > 0) { reason = "this NVIDIA driver lacks: " + string.Join(", ", missing); return null; }
        // NVAPI SDK nvapi_interface.h: { "NvAPI_DRS_RestoreAllDefaults", 0x5927b094 }. Not required for the rest to work.
        api.RestoreAllDefaults = (delegate* unmanaged[Cdecl]<nint, int>)qi(0x5927B094);
        var rc = api.Initialize();
        if (rc != Ok) { reason = $"NvAPI_Initialize failed ({rc})"; return null; }
        return api;
    }
}

/// <summary>NVDRS_PROFILE v1 (4116 bytes).</summary>
[StructLayout(LayoutKind.Sequential, Pack = 8)]
internal unsafe struct DrsProfile
{
    public uint version;
    public fixed char profileName[2048];
    public uint gpuSupport;
    public uint isPredefined;
    public uint numOfApps;
    public uint numOfSettings;

    public static uint Version => (uint)sizeof(DrsProfile) | (1u << 16);
}

/// <summary>NVDRS_SETTING v1 (12320 bytes). Values are unions; DWORD values are the first 4 bytes.</summary>
[StructLayout(LayoutKind.Sequential, Pack = 8)]
internal unsafe struct DrsSetting
{
    public uint version;
    public fixed char settingName[2048];
    public uint settingId;
    public int settingType;
    public int settingLocation;
    public uint isCurrentPredefined;
    public uint isPredefinedValid;
    public fixed byte predefinedValue[4100];
    public fixed byte currentValue[4100];

    public static uint Version => (uint)sizeof(DrsSetting) | (1u << 16);
}

/// <summary>NVDRS_SETTING_VALUES v1: type, default and up to 100 valid values (each a 4100-byte union).</summary>
[StructLayout(LayoutKind.Sequential, Pack = 8)]
internal unsafe struct DrsSettingValues
{
    public const int MaxValues = 100;
    public const int UnionSize = 4100;

    public uint version;
    public uint numSettingValues;
    public int settingType;
    public fixed byte defaultValue[UnionSize];
    public fixed byte settingValues[UnionSize * MaxValues];

    public static uint Version => (uint)sizeof(DrsSettingValues) | (1u << 16);
}
