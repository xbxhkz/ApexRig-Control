using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using ApexRig.Core.Platform;
using ApexRig.Windows.Amd;

namespace ApexRig.Integration;

/// <summary>ADLX values pinned against the SDK headers (ADLX commit 32b5a740, SDK/Include).</summary>
public sealed class AdlxLayoutTests
{
    [Fact]
    public void Constants_match_headers()
    {
        Adlx.Ok.ShouldBe(0);
        Adlx.NotSupported.ShouldBe(12);
        Adlx.FullVersion.ShouldBe((2UL << 48) | (0UL << 32) | (0UL << 16) | 125UL);
        Unsafe.SizeOf<Adlx.IntRange>().ShouldBe(12);
        Adlx.GpuTypeDiscrete.ShouldBe(2);
        Adlx.Succeeded(1).ShouldBeTrue();   // ADLX_ALREADY_ENABLED
        Adlx.Succeeded(3).ShouldBeFalse();  // ADLX_FAIL
    }

    [Fact]
    public void Service_slots_match_headers()
    {
        Adlx.Map[AmdFeature.AntiLag].ServiceSlot.ShouldBe(3);
        Adlx.Map[AmdFeature.Tessellation].ServiceSlot.ShouldBe(13);
        Adlx.ResetShaderCacheSlot.ShouldBe(15);
        Adlx.Map[AmdFeature.Chill].Fields.Select(f => (f.Name, f.Get, f.Set, f.Range)).ShouldBe(
            [("enabled", 4, 8, -1), ("minFps", 6, 9, 5), ("maxFps", 7, 10, 5)]);
        Adlx.Map[AmdFeature.AntiAliasing].Fields.Select(f => (f.Name, f.Get, f.Set)).ShouldBe(
            [("mode", 4, 7), ("method", 6, 9), ("level", 5, 8)]);
        foreach (var f in Enum.GetValues<AmdFeature>())
            Adlx.Map[f].Fields.Select(x => x.Name).ShouldBe(AmdFeatures.Fields(f));
    }
}

public sealed unsafe class AdlxSettingsTests : IDisposable
{
    // A fake IADLX3DSettingsServices: GetAntiLag returns a fake Anti-Lag object (supported, enabled); every other
    // Get<Feature> returns ADLX_NOT_SUPPORTED.
    private readonly List<nint> _allocs = [];

    public void Dispose() { foreach (var p in _allocs) NativeMemory.Free((void*)p); }

    private nint Object(params nint[] slots)
    {
        var vtbl = (nint*)NativeMemory.Alloc((nuint)(slots.Length * sizeof(nint)));
        for (var i = 0; i < slots.Length; i++) vtbl[i] = slots[i];
        var obj = (nint*)NativeMemory.Alloc((nuint)sizeof(nint));
        *obj = (nint)vtbl;
        _allocs.Add((nint)vtbl);
        _allocs.Add((nint)obj);
        return (nint)obj;
    }

    private static nint _antiLag;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])] private static int Ret0(nint self) => 0;
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])] private static int True(nint self, byte* v) { *v = 1; return 0; }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])] private static int NotSupported(nint self, nint gpu, nint* p) { *p = 0; return 12; }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])] private static int GetAntiLag(nint self, nint gpu, nint* p) { *p = _antiLag; return 0; }

    [Fact]
    public void Failed_feature_lookup_is_unsupported()
    {
        delegate* unmanaged[Stdcall]<nint, int> ret0 = &Ret0;
        delegate* unmanaged[Stdcall]<nint, byte*, int> tru = &True;
        delegate* unmanaged[Stdcall]<nint, nint, nint*, int> ns = &NotSupported;
        delegate* unmanaged[Stdcall]<nint, nint, nint*, int> getAntiLag = &GetAntiLag;

        // IADLX3DAntiLag: Acquire, Release, QueryInterface, IsSupported, IsEnabled, SetEnabled
        _antiLag = Object((nint)ret0, (nint)ret0, 0, (nint)tru, (nint)tru, 0);
        var services = Object([(nint)ret0, (nint)ret0, 0, (nint)getAntiLag, .. Enumerable.Repeat((nint)ns, 13)]);

        var s = new AdlxSettings(services, gpu: 1, gpuName: "Fake Radeon");
        s.IsAvailable.ShouldBeTrue();
        s.IsSupported(AmdFeature.Chill).ShouldBeFalse();
        s.IsSupported(AmdFeature.AntiLag).ShouldBeTrue();
        s.Read(AmdFeature.AntiLag).Values["enabled"].ShouldBe(1);
        Should.Throw<InvalidOperationException>(() => s.Read(AmdFeature.Chill));
    }

    [Fact]
    public void No_amd_gpu_is_unavailable_not_crash()
    {
        if (OperatingSystem.IsWindows() && NativeLibrary.TryLoad("amdadlx64.dll", out var h)) { NativeLibrary.Free(h); Assert.Skip("This PC has AMD's ADLX."); }
        using var s = AdlxSettings.Create();
        s.IsAvailable.ShouldBeFalse();
        s.UnavailableReason.ShouldNotBeNullOrWhiteSpace();
        s.IsSupported(AmdFeature.AntiLag).ShouldBeFalse();
    }

    [Fact]
    public void Reads_every_supported_feature()
    {
        using var s = AdlxSettings.Create();
        if (!s.IsAvailable) Assert.Skip("No AMD GPU with ADLX on this PC: " + s.UnavailableReason);
        foreach (var f in Enum.GetValues<AmdFeature>().Where(s.IsSupported))
            s.Read(f).Values.Keys.ShouldBe(AmdFeatures.Fields(f), ignoreOrder: true);
    }
}
