using ApexRig.Core.Catalog;
using ApexRig.Core.Cpu;

namespace ApexRig.Catalog.Tests;

public class CpuTweaksContentTests
{
    private static readonly TweakCatalog Catalog = CatalogLoader.LoadEmbedded();

    [Fact]
    public void Intel_hybrid_tweak_is_advanced_disputed_and_hybrid_only()
    {
        var t = Catalog.Find("intel.hybrid.prefer-performance-cores").ShouldNotBeNull();
        t.Category.ShouldBe(CpuCategories.Intel);
        t.Tier.ShouldBe(Tier.Advanced);
        t.Evidence.ShouldBe(Evidence.Disputed);
        t.AppliesTo.Requires.ShouldBe([KnownConditions.CpuIntelHybrid]);
        t.Actions.Count.ShouldBe(2);
    }

    [Fact]
    public void Cpu_category_tweaks_require_their_vendor()
    {
        foreach (var t in Catalog.Tweaks.Where(t => t.Category == CpuCategories.Intel))
            t.AppliesTo.Requires.ShouldContain(r => r == KnownConditions.CpuIntel || r == KnownConditions.CpuIntelHybrid || r == KnownConditions.CpuRaptorLakeDesktop, t.Id);
        foreach (var t in Catalog.Tweaks.Where(t => t.Category == CpuCategories.Amd))
            t.AppliesTo.Requires.ShouldContain(r => r == KnownConditions.CpuAmd || r == KnownConditions.CpuAmdDualCcdX3d, t.Id);
    }

    [Fact]
    public void X3d_warning_on_game_detection_tweaks()
    {
        var w = Catalog.Find("perf.game-mode.disable")!.Warnings.Single(w => w.When == KnownConditions.CpuAmdDualCcdX3d);
        w.Severity.ShouldBe(Severity.Medium);
        w.Message.ShouldContain("Game Mode");
        // Capture and Xbox Live sign-in don't decide which CCD a game runs on: no warning there.
        Catalog.Find("perf.game-dvr.disable")!.Warnings.ShouldNotContain(w => w.When == KnownConditions.CpuAmdDualCcdX3d);
        Catalog.Find("services.xbox.disable")!.Warnings.ShouldNotContain(w => w.When == KnownConditions.CpuAmdDualCcdX3d);
    }
}
