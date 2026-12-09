using ApexRig.Core.Platform;
using System.Runtime.CompilerServices;
using ApexRig.Windows.Intel;

namespace ApexRig.Integration;

/// <summary>Sizes and offsets measured by compiling igcl_api.h (commit 1db55c36) with MSVC x64 as C++.</summary>
public sealed class IgclLayoutTests
{
    [Fact]
    public void Struct_sizes_match_the_header()
    {
        Unsafe.SizeOf<Igcl.InitArgs>().ShouldBe(36);
        Unsafe.SizeOf<Igcl.Property>().ShouldBe(8);
        Unsafe.SizeOf<Igcl.PropertyInfo>().ShouldBe(24);
        Unsafe.SizeOf<Igcl.FeatureDetails>().ShouldBe(72);
        Unsafe.SizeOf<Igcl.FeatureCaps>().ShouldBe(24);
        Unsafe.SizeOf<Igcl.FeatureGetSet>().ShouldBe(56);
        Unsafe.SizeOf<Igcl.AdapterProperties>().ShouldBe(320);
    }

    [Fact]
    public unsafe void Field_offsets_match_the_header()
    {
        Igcl.FeatureGetSet g = default;
        var b = (byte*)&g;
        ((byte*)&g.FeatureType - b).ShouldBe(8);
        ((byte*)&g.ApplicationName - b).ShouldBe(16);
        ((byte*)&g.ApplicationNameLength - b).ShouldBe(24);
        ((byte*)&g.Set - b).ShouldBe(25);
        ((byte*)&g.ValueType - b).ShouldBe(28);
        ((byte*)&g.Value - b).ShouldBe(32);
        ((byte*)&g.CustomValue - b).ShouldBe(48);

        Igcl.FeatureDetails d = default;
        var db = (byte*)&d;
        ((byte*)&d.Value - db).ShouldBe(8);
        ((byte*)&d.PerAppSupport - db).ShouldBe(48);
        ((byte*)&d.ConflictingFeatures - db).ShouldBe(56);

        Igcl.AdapterProperties p = default;
        var pb = (byte*)&p;
        ((byte*)&p.DeviceId - pb).ShouldBe(8);
        ((byte*)&p.PciDeviceId - pb).ShouldBe(68);
        (p.Name - pb).ShouldBe(88);
        ((byte*)&p.AdapterFlags - pb).ShouldBe(188);

        Igcl.InitArgs i = default;
        ((byte*)&i.SupportedVersion - (byte*)&i).ShouldBe(16);
    }

    [Fact]
    public void Versions_and_feature_ids()
    {
        Igcl.ImplVersion.ShouldBe(0x10001u);
        Igcl.Major(0x10001u).ShouldBe(1u);
        Igcl.FeatureId[IntelFeature.FrameLimit].ShouldBe(2);
        Igcl.FeatureId[IntelFeature.VrrWindowedBlt].ShouldBe(14);
        Igcl.FeatureId[IntelFeature.LowLatency].ShouldBe(16);
        Igcl.FeatureId[IntelFeature.PrebuiltShaderDownload].ShouldBe(18);
        Igcl.GlobalOrPerApp.ShouldBe(15);
    }
}
