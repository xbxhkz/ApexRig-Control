using System.Runtime.InteropServices;
using ApexRig.Core.Platform;

namespace ApexRig.Windows.Amd;

/// <summary>
/// ADLX (amdadlx64.dll) called through its C vtables. Slot numbers, enum values and struct layouts are transcribed
/// from the ADLX SDK headers (github.com/GPUOpen-LibrariesAndSDKs/ADLX, commit 32b5a740d42295c5dfe9026b9f52683da0f3af91,
/// SDK/Include/ISystem.h, I3DSettings.h, ADLXDefines.h, ADLXStructures.h, ADLXVersion.h) and pinned in AdlxLayoutTests.
/// Interfaces derived from IADLXInterface have Acquire (0), Release (1), QueryInterface (2) first; IADLXSystem doesn't.
/// </summary>
internal static unsafe class Adlx
{
    public const int Ok = 0;
    public const int NotSupported = 12;
    public const ulong FullVersion = (2UL << 48) | (0UL << 32) | (0UL << 16) | 125UL;   // ADLX 2.0.0.125
    public const int GpuTypeDiscrete = 2;

    // IADLXSystem
    public const int SystemGetGpus = 1, SystemGet3DSettingsServices = 7;
    // IADLXGPUList
    public const int ListSize = 3, ListAtGpu = 11;
    // IADLXGPU
    public const int GpuType = 5, GpuName = 7;
    // IADLXInterface
    public const int Release = 1;
    // Every IADLX3D<Feature>: IsSupported is slot 3.
    public const int IsSupported = 3;
    public const int ResetShaderCacheSlot = 15, ResetShaderCacheCall = 4;

    /// <summary>ADLX_SUCCEEDED: OK, ALREADY_ENABLED or ALREADY_INITIALIZED.</summary>
    public static bool Succeeded(int r) => r is 0 or 1 or 2;

    [StructLayout(LayoutKind.Sequential)]
    public struct IntRange { public int Min, Max, Step; }

    public enum Kind { Bool, Int, Enum }

    /// <param name="Range">Slot of the getter for an ADLX_IntRange, or -1.</param>
    public sealed record Field(string Name, Kind Kind, int Get, int Set, int Range = -1, int[]? Choices = null);

    /// <param name="ServiceSlot">IADLX3DSettingsServices slot of Get&lt;Feature&gt;(gpu, out feature).</param>
    public sealed record Feature(int ServiceSlot, IReadOnlyList<Field> Fields);

    /// <summary>Fields are in <see cref="AmdFeatures.Fields"/> order.</summary>
    public static readonly IReadOnlyDictionary<AmdFeature, Feature> Map = new Dictionary<AmdFeature, Feature>
    {
        [AmdFeature.AntiLag] = new(3, [new("enabled", Kind.Bool, 4, 5)]),
        [AmdFeature.Chill] = new(4, [new("enabled", Kind.Bool, 4, 8), new("minFps", Kind.Int, 6, 9, 5), new("maxFps", Kind.Int, 7, 10, 5)]),
        [AmdFeature.Boost] = new(5, [new("enabled", Kind.Bool, 4, 7), new("resolution", Kind.Int, 6, 8, 5)]),
        [AmdFeature.ImageSharpening] = new(6, [new("enabled", Kind.Bool, 4, 7), new("sharpness", Kind.Int, 6, 8, 5)]),
        [AmdFeature.EnhancedSync] = new(7, [new("enabled", Kind.Bool, 4, 5)]),
        [AmdFeature.WaitForVerticalRefresh] = new(8, [new("mode", Kind.Enum, 5, 6, Choices: [0, 1, 2, 3])]),
        [AmdFeature.FrameRateTargetControl] = new(9, [new("enabled", Kind.Bool, 4, 7), new("fps", Kind.Int, 6, 8, 5)]),
        [AmdFeature.AntiAliasing] = new(10, [new("mode", Kind.Enum, 4, 7, Choices: [0, 1, 2]),
            new("method", Kind.Enum, 6, 9, Choices: [0, 1, 2]), new("level", Kind.Enum, 5, 8, Choices: [2, 3, 4, 5, 8, 9])]),
        [AmdFeature.MorphologicalAA] = new(11, [new("enabled", Kind.Bool, 4, 5)]),
        [AmdFeature.AnisotropicFiltering] = new(12, [new("enabled", Kind.Bool, 4, 6), new("level", Kind.Enum, 5, 7, Choices: [2, 4, 8, 16])]),
        [AmdFeature.Tessellation] = new(13, [new("mode", Kind.Enum, 4, 6, Choices: [0, 1, 2]),
            new("level", Kind.Enum, 5, 7, Choices: [1, 2, 4, 6, 8, 16, 32, 64])]),
    };

    private static nint Slot(nint obj, int i) => (*(nint**)obj)[i];

    public static int GetObject(nint obj, int slot, out nint result)
    {
        nint r = 0;
        var rc = ((delegate* unmanaged[Stdcall]<nint, nint*, int>)Slot(obj, slot))(obj, &r);
        result = r;
        return rc;
    }

    public static int GetForGpu(nint obj, int slot, nint gpu, out nint result)
    {
        nint r = 0;
        var rc = ((delegate* unmanaged[Stdcall]<nint, nint, nint*, int>)Slot(obj, slot))(obj, gpu, &r);
        result = r;
        return rc;
    }

    public static int GetAt(nint list, int slot, uint index, out nint result)
    {
        nint r = 0;
        var rc = ((delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)Slot(list, slot))(list, index, &r);
        result = r;
        return rc;
    }

    public static uint Size(nint list) => ((delegate* unmanaged[Stdcall]<nint, uint>)Slot(list, ListSize))(list);

    public static int GetBool(nint obj, int slot, out bool value)
    {
        byte b = 0;
        var rc = ((delegate* unmanaged[Stdcall]<nint, byte*, int>)Slot(obj, slot))(obj, &b);
        value = b != 0;
        return rc;
    }

    /// <summary>adlx_int and ADLX enums are both 4-byte ints.</summary>
    public static int GetInt(nint obj, int slot, out int value)
    {
        int v = 0;
        var rc = ((delegate* unmanaged[Stdcall]<nint, int*, int>)Slot(obj, slot))(obj, &v);
        value = v;
        return rc;
    }

    public static int GetRange(nint obj, int slot, out IntRange range)
    {
        IntRange r = default;
        var rc = ((delegate* unmanaged[Stdcall]<nint, IntRange*, int>)Slot(obj, slot))(obj, &r);
        range = r;
        return rc;
    }

    public static int GetText(nint obj, int slot, out string? text)
    {
        byte* p = null;
        var rc = ((delegate* unmanaged[Stdcall]<nint, byte**, int>)Slot(obj, slot))(obj, &p);
        text = p is null ? null : Marshal.PtrToStringUTF8((nint)p);
        return rc;
    }

    public static int SetBool(nint obj, int slot, bool value) =>
        ((delegate* unmanaged[Stdcall]<nint, byte, int>)Slot(obj, slot))(obj, value ? (byte)1 : (byte)0);

    public static int SetInt(nint obj, int slot, int value) =>
        ((delegate* unmanaged[Stdcall]<nint, int, int>)Slot(obj, slot))(obj, value);

    public static int Call(nint obj, int slot) => ((delegate* unmanaged[Stdcall]<nint, int>)Slot(obj, slot))(obj);

    public static void ReleaseObject(nint obj)
    {
        if (obj != 0) ((delegate* unmanaged[Stdcall]<nint, int>)Slot(obj, Release))(obj);   // adlx_long = 32-bit long on Windows
    }
}
