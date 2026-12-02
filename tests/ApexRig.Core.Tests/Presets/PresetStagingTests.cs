using ApexRig.Core.Catalog;
using ApexRig.Core.Engine;
using ApexRig.Core.Presets;
using ApexRig.Core.Tests.Fakes;
using static ApexRig.Core.Tests.Fakes.TweakBuilder;

namespace ApexRig.Core.Tests.Presets;

public class PresetStagingTests
{
    private static readonly TweakCatalog Cat = TweakBuilder.Catalog(
        Safe("a.a"), Advanced("b.b").Restart(RestartKind.Reboot), Safe("c.c"), Safe("d.d"));

    private static readonly PresetDefinition Preset = new("preset.x", "X", "d", "Star24", ["a.a", "b.b", "c.c", "d.d"], true);

    private static Dictionary<string, TweakStatus> Status(params (string id, TweakState s)[] states) =>
        Cat.Tweaks.ToDictionary(t => t.Id, t =>
        {
            var s = states.Any(x => x.id == t.Id) ? states.First(x => x.id == t.Id).s : TweakState.NotApplied;
            return new TweakStatus(t.Id, s, s == TweakState.NotApplicable ? NotApplicableReason.TargetMissing : NotApplicableReason.None, []);
        });

    [Fact]
    public void Stage_includes_only_not_applied_applicable_tweaks()
    {
        var set = PresetStaging.Stage(Preset, Cat, Status(("a.a", TweakState.Applied), ("c.c", TweakState.NotApplicable), ("d.d", TweakState.Partial)));
        set.Items.Keys.OrderBy(k => k).ShouldBe(["b.b", "d.d"]);
    }

    [Fact]
    public void Stage_kinds_are_all_Apply() =>
        PresetStaging.Stage(Preset, Cat, Status()).Items.Values.ShouldAllBe(k => k == ChangeKind.Apply);

    [Fact]
    public void Stage_skips_ids_missing_from_catalog()
    {
        var p = Preset with { TweakIds = ["a.a", "gone.gone", "c.c"] };
        PresetStaging.Stage(p, Cat, Status()).Items.Keys.OrderBy(k => k).ShouldBe(["a.a", "c.c"]);
    }

    [Fact]
    public void Progress_counts_applied_and_not_applicable()
    {
        var pr = PresetStaging.Progress(Preset, Cat, Status(("a.a", TweakState.Applied), ("c.c", TweakState.NotApplicable)));
        pr.Total.ShouldBe(4);
        pr.Applied.ShouldBe(1);
        pr.NotApplicable.ShouldBe(1);
        pr.IsFullyApplied.ShouldBeFalse();
    }

    [Fact]
    public void Fully_applied_ignores_not_applicable()
    {
        var pr = PresetStaging.Progress(Preset, Cat, Status(("a.a", TweakState.Applied), ("b.b", TweakState.Applied),
            ("c.c", TweakState.NotApplicable), ("d.d", TweakState.Applied)));
        pr.IsFullyApplied.ShouldBeTrue();
    }

    [Fact]
    public void Progress_highest_tier_and_restart()
    {
        var pr = PresetStaging.Progress(Preset, Cat, Status());
        pr.HighestTier.ShouldBe(Tier.Advanced);
        pr.Restart.ShouldBe(RestartKind.Reboot);
    }
}
