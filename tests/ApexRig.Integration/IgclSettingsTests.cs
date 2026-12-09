using ApexRig.Core.Platform;
using ApexRig.Windows.Intel;

namespace ApexRig.Integration;

[Collection(IntelDriver.Name)]
public sealed class IgclSettingsTests
{
    [Fact]
    public void No_igcl_is_unavailable_not_crash()
    {
        using var s = IgclSettings.Create(Path.Combine(Path.GetTempPath(), "no-such-dir", "ControlLib.dll"));
        s.IsAvailable.ShouldBeFalse();
        s.UnavailableReason.ShouldNotBeNullOrWhiteSpace();
        s.Supported().ShouldBeEmpty();
        Should.Throw<InvalidOperationException>(() => s.Read(IntelFeature.FrameLimit, null));
    }

    [Fact]
    public void Wrong_major_version_is_unavailable() =>
        IgclSettings.VersionProblem(0x20003u).ShouldBe(
            "Intel driver settings aren't available: this driver's control library is version 2.3, ApexRig supports 1.x.");

    [Fact]
    public void Same_major_newer_minor_is_fine() => IgclSettings.VersionProblem(0x10007u).ShouldBeNull();

    [Fact]
    public void Missing_feature_is_hidden()
    {
        // Review Focus 1: the driver reports only frame limit; everything else is unsupported, nothing throws on listing.
        var caps = new[] { new IgclSettings.Cap(IntelFeature.FrameLimit, Igcl.TypeInt, true, 0, 0, 0, 300, 0) };
        using var s = IgclSettings.ForTest(caps);
        s.Supported().Select(i => i.Feature).ShouldBe([IntelFeature.FrameLimit]);
        Should.Throw<InvalidOperationException>(() => s.Read(IntelFeature.Anisotropic, null));
    }

    [Fact]
    public void Enum_choices_come_from_the_supported_bitmask()
    {
        var caps = new[]
        {
            new IgclSettings.Cap(IntelFeature.Anisotropic, Igcl.TypeEnum, true, 0, 0b1_0101, 0, 0, 0),
            new IgclSettings.Cap(IntelFeature.GamingFlipModes, Igcl.TypeEnum, true, 0, 0b1011, 0, 0, 0),
            new IgclSettings.Cap(IntelFeature.PrebuiltShaderDownload, Igcl.TypeBool, false, 0, 0, 0, 0, 0),
            new IgclSettings.Cap(IntelFeature.EnduranceGaming, Igcl.TypeInt, true, 1L << 2, 0, 30, 120, 0),
            new IgclSettings.Cap(IntelFeature.Cmaa, Igcl.TypeEnum, true, 0, 0, 0, 0, 0),          // driver reports no mask
            new IgclSettings.Cap(IntelFeature.Msaa, Igcl.TypeEnum, true, 0, 0, 0, 0, 0),
        };
        using var s = IgclSettings.ForTest(caps);
        var info = s.Supported().ToDictionary(i => i.Feature);
        info[IntelFeature.Anisotropic].Choices.ShouldBe([0, 2, 4]);
        info[IntelFeature.GamingFlipModes].IsFlags.ShouldBeFalse();   // one mode at a time, as in Intel's own UI
        info[IntelFeature.GamingFlipModes].Choices.ShouldBe([1, 2, 8]);
        info[IntelFeature.PrebuiltShaderDownload].Choices.ShouldBe([0, 1]);
        info[IntelFeature.PrebuiltShaderDownload].PerApp.ShouldBeFalse();
        info[IntelFeature.EnduranceGaming].Min.ShouldBe(0);      // 0 = off
        info[IntelFeature.EnduranceGaming].Max.ShouldBe(120);
        info[IntelFeature.EnduranceGaming].Conflicts.ShouldBe([IntelFeature.FrameLimit]);
        info[IntelFeature.Cmaa].Choices.ShouldBe([0, 1, 2]);                      // header's ctl_3d_cmaa_types_t
        info[IntelFeature.Msaa].Choices.ShouldBe([0, 1, 2, 4, 8, 16]);
    }

    [Fact]
    public void Reads_every_supported_feature()
    {
        Gate.Intel();
        using var s = IgclSettings.Create();
        s.IsAvailable.ShouldBeTrue(s.UnavailableReason);
        s.Supported().ShouldNotBeEmpty();
        foreach (var f in s.Supported()) Should.NotThrow(() => s.Read(f.Feature, null), f.Feature.ToString());
    }

    [Fact]
    public void Global_write_round_trips()
    {
        Gate.IntelWrite();
        using var s = IgclSettings.Create();
        var before = s.Read(IntelFeature.FrameLimit, null);
        var target = before == 141 ? 142 : 141;
        try
        {
            s.Write(IntelFeature.FrameLimit, null, target);
            s.Read(IntelFeature.FrameLimit, null).ShouldBe(target);
        }
        finally { s.Write(IntelFeature.FrameLimit, null, before); }
        s.Read(IntelFeature.FrameLimit, null).ShouldBe(before);
    }
}
