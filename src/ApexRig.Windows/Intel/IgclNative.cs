using System.Runtime.InteropServices;
using ApexRig.Core.Platform;

namespace ApexRig.Windows.Intel;

/// <summary>
/// IGCL (Intel Graphics Control Library, ControlLib.dll) structs and constants, transcribed from
/// github.com/intel/drivers.gpu.control-library commit 1db55c364b15649427a71a05d950ab9c1eaf9a07 include/igcl_api.h.
/// Sizes and offsets were measured by compiling that header with MSVC x64 and are pinned in IgclLayoutTests.
/// </summary>
internal static unsafe class Igcl
{
    public const int Success = 0;
    public const int DataNotFound = 0x40000014;   // CTL_RESULT_ERROR_DATA_NOT_FOUND: no value stored
    public const uint ImplVersion = (1u << 16) | 1u;   // CTL_MAKE_VERSION(1, 1)
    public static uint Major(uint version) => version >> 16;
    public static uint Minor(uint version) => version & 0xFFFF;

    // ctl_property_value_type_t
    public const int TypeBool = 0, TypeFloat = 1, TypeInt = 2, TypeUInt = 3, TypeEnum = 4, TypeCustom = 5;

    public const uint AdapterIntegrated = 1;          // CTL_ADAPTER_PROPERTIES_FLAG_INTEGRATED
    public const uint Supports3D = 1u << 1;           // CTL_SUPPORTED_FUNCTIONS_FLAG_3D
    public const uint IntelVendor = 0x8086;

    public const int GlobalOrPerApp = 15;             // CTL_3D_FEATURE_GLOBAL_OR_PER_APP
    public const uint PerAppTypePerApp = 1, PerAppTypeGlobal = 2;   // ctl_3d_global_or_per_app_types_t

    /// <summary>ctl_3d_feature_t values of the curated features.</summary>
    public static readonly IReadOnlyDictionary<IntelFeature, int> FeatureId = new Dictionary<IntelFeature, int>
    {
        [IntelFeature.FramePacing] = 0, [IntelFeature.EnduranceGaming] = 1, [IntelFeature.FrameLimit] = 2,
        [IntelFeature.Anisotropic] = 3, [IntelFeature.Cmaa] = 4, [IntelFeature.TextureFilteringQuality] = 5,
        [IntelFeature.AdaptiveTessellation] = 6, [IntelFeature.SharpeningFilter] = 7, [IntelFeature.Msaa] = 8,
        [IntelFeature.GamingFlipModes] = 9, [IntelFeature.VrrWindowedBlt] = 14, [IntelFeature.LowLatency] = 16,
        [IntelFeature.FrameGeneration] = 17, [IntelFeature.PrebuiltShaderDownload] = 18,
    };

    /// <summary>
    /// Each enum feature's values from the header (ctl_3d_*_types_t; flip modes: ctl_gaming_flip_mode_flag_t), used when
    /// the driver reports an empty SupportedTypes mask (the owner's laptop does for anisotropic, CMAA and VRR windowed).
    /// </summary>
    public static readonly IReadOnlyDictionary<IntelFeature, int[]> HeaderChoices = new Dictionary<IntelFeature, int[]>
    {
        [IntelFeature.FramePacing] = [0, 1, 2, 3], [IntelFeature.Anisotropic] = [0, 2, 4, 8, 16], [IntelFeature.Cmaa] = [0, 1, 2],
        [IntelFeature.TextureFilteringQuality] = [0, 1, 2], [IntelFeature.AdaptiveTessellation] = [0, 1],
        [IntelFeature.SharpeningFilter] = [0, 1], [IntelFeature.Msaa] = [0, 1, 2, 4, 8, 16],
        [IntelFeature.GamingFlipModes] = [1, 2, 4, 8, 16, 32, 64], [IntelFeature.VrrWindowedBlt] = [0, 1, 2],
        [IntelFeature.LowLatency] = [0, 1, 2], [IntelFeature.FrameGeneration] = [0, 1, 2, 3],
    };

    public static readonly IReadOnlyDictionary<int, IntelFeature> FeatureById = FeatureId.ToDictionary(kv => kv.Value, kv => kv.Key);

    /// <summary>ctl_init_args_t</summary>
    [StructLayout(LayoutKind.Explicit, Size = 36)]
    public struct InitArgs
    {
        [FieldOffset(0)] public uint Size;
        [FieldOffset(4)] public byte Version;
        [FieldOffset(8)] public uint AppVersion;
        [FieldOffset(12)] public uint Flags;
        [FieldOffset(16)] public uint SupportedVersion;
        [FieldOffset(20)] public fixed byte ApplicationUid[16];
    }

    /// <summary>ctl_property_t (bool / int / uint / enum views of the same 8 bytes).</summary>
    [StructLayout(LayoutKind.Explicit, Size = 8)]
    public struct Property
    {
        [FieldOffset(0)] public byte Enable;      // BoolType.Enable, IntType.Enable, UIntType.Enable
        [FieldOffset(0)] public uint EnumType;    // EnumType.EnableType
        [FieldOffset(4)] public int Value;        // IntType.Value, UIntType.Value
    }

    /// <summary>ctl_property_info_t</summary>
    [StructLayout(LayoutKind.Explicit, Size = 24)]
    public struct PropertyInfo
    {
        [FieldOffset(0)] public byte DefaultEnable;     // BoolType.DefaultState, IntType.DefaultEnable
        [FieldOffset(0)] public ulong SupportedTypes;   // EnumType.SupportedTypes
        [FieldOffset(8)] public uint DefaultType;       // EnumType.DefaultType
        [FieldOffset(4)] public int Min;                // IntType.RangeInfo.min_possible_value
        [FieldOffset(8)] public int Max;
        [FieldOffset(12)] public int Step;
        [FieldOffset(16)] public int Default;
    }

    /// <summary>ctl_3d_feature_details_t</summary>
    [StructLayout(LayoutKind.Explicit, Size = 72)]
    public struct FeatureDetails
    {
        [FieldOffset(0)] public int FeatureType;
        [FieldOffset(4)] public int ValueType;
        [FieldOffset(8)] public PropertyInfo Value;
        [FieldOffset(32)] public int CustomValueSize;
        [FieldOffset(40)] public nint CustomValue;
        [FieldOffset(48)] public byte PerAppSupport;
        [FieldOffset(56)] public long ConflictingFeatures;
        [FieldOffset(64)] public short FeatureMiscSupport;
    }

    /// <summary>ctl_3d_feature_caps_t</summary>
    [StructLayout(LayoutKind.Explicit, Size = 24)]
    public struct FeatureCaps
    {
        [FieldOffset(0)] public uint Size;
        [FieldOffset(4)] public byte Version;
        [FieldOffset(8)] public uint NumSupportedFeatures;
        [FieldOffset(16)] public FeatureDetails* FeatureDetails;
    }

    /// <summary>ctl_3d_feature_getset_t</summary>
    [StructLayout(LayoutKind.Explicit, Size = 56)]
    public struct FeatureGetSet
    {
        [FieldOffset(0)] public uint Size;
        [FieldOffset(4)] public byte Version;
        [FieldOffset(8)] public int FeatureType;
        [FieldOffset(16)] public nint ApplicationName;
        [FieldOffset(24)] public sbyte ApplicationNameLength;
        [FieldOffset(25)] public byte Set;
        [FieldOffset(28)] public int ValueType;
        [FieldOffset(32)] public Property Value;
        [FieldOffset(40)] public int CustomValueSize;
        [FieldOffset(48)] public nint CustomValue;
    }

    /// <summary>ctl_device_adapter_properties_t (only the fields ApexRig reads are named).</summary>
    [StructLayout(LayoutKind.Explicit, Size = 320)]
    public struct AdapterProperties
    {
        [FieldOffset(0)] public uint Size;
        [FieldOffset(4)] public byte Version;
        [FieldOffset(8)] public nint DeviceId;
        [FieldOffset(16)] public uint DeviceIdSize;
        [FieldOffset(24)] public uint SupportedFunctions;
        [FieldOffset(64)] public uint PciVendorId;
        [FieldOffset(68)] public uint PciDeviceId;
        [FieldOffset(88)] public fixed byte Name[100];
        [FieldOffset(188)] public uint AdapterFlags;
    }

    /// <summary>The exports ApexRig calls (CTL_APICALL is the default x64 convention).</summary>
    public sealed class Api
    {
        public required delegate* unmanaged<InitArgs*, nint*, int> Init;
        public required delegate* unmanaged<nint, int> Close;
        public required delegate* unmanaged<nint, uint*, nint*, int> EnumerateDevices;
        public required delegate* unmanaged<nint, AdapterProperties*, int> GetDeviceProperties;
        public required delegate* unmanaged<nint, FeatureCaps*, int> GetSupported3DCapabilities;
        public required delegate* unmanaged<nint, FeatureGetSet*, int> GetSet3DFeature;

        /// <returns>null when an export is missing.</returns>
        public static Api? Load(nint lib)
        {
            nint Get(string name) => NativeLibrary.TryGetExport(lib, name, out var p) ? p : 0;
            nint init = Get("ctlInit"), close = Get("ctlClose"), en = Get("ctlEnumerateDevices"), props = Get("ctlGetDeviceProperties"),
                caps = Get("ctlGetSupported3DCapabilities"), getset = Get("ctlGetSet3DFeature");
            if (init == 0 || close == 0 || en == 0 || props == 0 || caps == 0 || getset == 0) return null;
            return new Api
            {
                Init = (delegate* unmanaged<InitArgs*, nint*, int>)init,
                Close = (delegate* unmanaged<nint, int>)close,
                EnumerateDevices = (delegate* unmanaged<nint, uint*, nint*, int>)en,
                GetDeviceProperties = (delegate* unmanaged<nint, AdapterProperties*, int>)props,
                GetSupported3DCapabilities = (delegate* unmanaged<nint, FeatureCaps*, int>)caps,
                GetSet3DFeature = (delegate* unmanaged<nint, FeatureGetSet*, int>)getset,
            };
        }
    }
}
