using ApexRig.App.Services;
using ApexRig.App.Tweaks;
using ApexRig.Core.Catalog;
using ApexRig.Core.Cpu;
using ApexRig.Core.Platform;
using ApexRig.Core.Tests.Fakes;
using static ApexRig.Core.Tests.Fakes.TweakBuilder;

namespace ApexRig.App.Tests.Tweaks;

public sealed class CheckCardTests : IDisposable
{
    public static readonly CpuReference Reference = new(0x12F, new HashSet<string>(["9950X3D"], StringComparer.OrdinalIgnoreCase));
    public static readonly CpuFacts OwnersPc = new(CpuVendor.Intel, "Intel(R) Core(TM) Ultra 9 275HX", 0x11A, true, null);
    public static readonly CpuFacts I9OldMicrocode = new(CpuVendor.Intel, "14th Gen Intel(R) Core(TM) i9-14900K", 0x129, true, null);
    public static readonly CpuFacts Ryzen9950X3DNoDriver = new(CpuVendor.Amd, "AMD Ryzen 9 9950X3D 16-Core Processor", null, false, false);

    public static readonly IReadOnlyList<CheckDefinition> Checks =
    [
        new(CpuChecks.RaptorLakeVmin, "Instability fix", CpuCategories.Intel, [KnownConditions.CpuRaptorLakeDesktop], Severity.High,
            "Needs the fix", "Fine", "Update the BIOS.", ["https://www.intel.com/x"]),
        new(CpuChecks.AmdVcacheDriver, "V-Cache driver", CpuCategories.Amd, [KnownConditions.CpuAmdDualCcdX3d], Severity.Medium,
            "Driver missing", "Driver present", "Install the chipset driver.", ["https://www.amd.com/x"]),
    ];

    private TestWorld _w = new();
    public void Dispose() => _w.Dispose();

    public static CheckState State(CpuFacts facts, ILiveConditions? conditions = null) =>
        new(new FakeCpuInfo { Facts = facts }, Reference, Checks, conditions ?? (ILiveConditions)new FakeConditions());

    private TweaksViewModel Vm(CpuFacts facts, params TweakBuilder[] tweaks)
    {
        _w.Dispose();
        _w = new TestWorld(tweaks);
        return new TweaksViewModel(_w.State, _w.Set, _w.Settings, State(facts));
    }

    private static TweakBuilder In(string id, string category) => Safe(id).With(t => t with { Category = category });

    [Fact]
    public void Intel_pc_shows_intel_category_only()
    {
        var vm = Vm(OwnersPc, In("intel.a", CpuCategories.Intel), In("amd.a", CpuCategories.Amd), In("other.a", "Power"));
        vm.Categories.ShouldContain(CpuCategories.Intel);
        vm.Categories.ShouldNotContain(CpuCategories.Amd);
        vm.ShowNotApplicable = true;
        vm.VisibleCards.Select(c => c.Definition.Id).ShouldBe(["intel.a", "other.a"], ignoreOrder: true);
    }

    private static TweakBuilder Requiring(string id, string category, string condition) =>
        In(id, category).With(t => t with { AppliesTo = t.AppliesTo with { Requires = [condition] } });

    [Fact]
    public void Cpu_category_with_nothing_for_this_cpu_is_hidden()
    {
        var x3d = Requiring("amd.x3d", CpuCategories.Amd, KnownConditions.CpuAmdDualCcdX3d);
        Vm(Ryzen9950X3DNoDriver with { Name = "AMD Ryzen 7 9800X3D 8-Core Processor" }, x3d).Categories.ShouldNotContain(CpuCategories.Amd);
        Vm(Ryzen9950X3DNoDriver, x3d).Categories.ShouldContain(CpuCategories.Amd);
        var hybrid = Requiring("intel.hybrid", CpuCategories.Intel, KnownConditions.CpuIntelHybrid);
        Vm(OwnersPc with { Name = "Intel(R) Core(TM) i7-9700K CPU", IsHybrid = false }, hybrid).Categories.ShouldNotContain(CpuCategories.Intel);
        Vm(OwnersPc, hybrid).Categories.ShouldContain(CpuCategories.Intel);
    }

    [Fact]
    public void Cpu_category_with_only_a_check_shows() =>
        Vm(I9OldMicrocode with { IsHybrid = false }, Requiring("intel.hybrid", CpuCategories.Intel, KnownConditions.CpuIntelHybrid))
            .Categories.ShouldContain(CpuCategories.Intel);

    [Fact]
    public void Unknown_vendor_hides_both_categories()
    {
        var vm = Vm(CpuFacts.Unknown, In("intel.a", CpuCategories.Intel), In("amd.a", CpuCategories.Amd), In("other.a", "Power"));
        vm.Categories.ShouldNotContain(CpuCategories.Intel);
        vm.Categories.ShouldNotContain(CpuCategories.Amd);
        vm.ShowNotApplicable = true;
        vm.VisibleCards.Select(c => c.Definition.Id).ShouldBe(["other.a"]);
    }

    [Fact]
    public void Owner_pc_hides_vmin_check() => Vm(OwnersPc, In("intel.a", CpuCategories.Intel)).VisibleChecks.ShouldBeEmpty();

    [Fact]
    public void Checks_follow_category_and_search()
    {
        var vm = Vm(I9OldMicrocode, In("intel.a", CpuCategories.Intel), In("other.a", "Power"));
        vm.VisibleChecks.Select(c => c.Id).ShouldBe([CpuChecks.RaptorLakeVmin]);   // "All categories"
        vm.SelectedCategory = "Power";
        vm.VisibleChecks.ShouldBeEmpty();
        vm.SelectedCategory = CpuCategories.Intel;
        vm.VisibleChecks.Count.ShouldBe(1);
        vm.Search = "wifi";
        vm.VisibleChecks.ShouldBeEmpty();
        vm.Search = "instability";
        vm.VisibleChecks.Count.ShouldBe(1);
        vm.PendingOnly = true;
        vm.VisibleChecks.ShouldBeEmpty();
    }

    [Fact]
    public void Problems_sort_first()
    {
        var state = State(I9OldMicrocode);
        var cards = state.Visible.Select(v => new CheckCardViewModel(v.Definition, v.Result)).ToList();
        var ok = new CheckCardViewModel(Checks[0], new CheckResult(Checks[0].Id, CheckOutcome.Ok));
        var unknown = new CheckCardViewModel(Checks[0], new CheckResult(Checks[0].Id, CheckOutcome.Unknown, "why"));
        CheckCardViewModel.Order([unknown, ok, cards[0]]).Select(c => c.Outcome)
            .ShouldBe([CheckOutcome.Problem, CheckOutcome.Ok, CheckOutcome.Unknown]);
    }

    [Fact]
    public void Card_text_follows_the_outcome()
    {
        var d = Checks[0];
        new CheckCardViewModel(d, new CheckResult(d.Id, CheckOutcome.Problem)).Text.ShouldBe("Needs the fix");
        new CheckCardViewModel(d, new CheckResult(d.Id, CheckOutcome.Ok)).Text.ShouldBe("Fine");
        new CheckCardViewModel(d, new CheckResult(d.Id, CheckOutcome.Problem)).IsProblem.ShouldBeTrue();
    }

    [Fact]
    public void Unknown_text_never_says_ok()
    {
        var d = Checks[0];
        var c = new CheckCardViewModel(d, new CheckResult(d.Id, CheckOutcome.Unknown, "Windows didn't report the microcode."));
        c.Text.ShouldBe("Couldn't check: Windows didn't report the microcode.");
        c.IsProblem.ShouldBeFalse();
    }

    [Fact]
    public void Amd_check_on_dual_ccd_x3d()
    {
        var state = State(Ryzen9950X3DNoDriver);
        state.Vendor.ShouldBe(CpuVendor.Amd);
        state.Visible.Single().Result.Outcome.ShouldBe(CheckOutcome.Problem);
    }
}
