using ApexRig.Core.Catalog;
using ApexRig.Core.Engine;
using ApexRig.Core.Impact;
using ApexRig.Core.Journal;
using ApexRig.Core.Tests.Fakes;
using static ApexRig.Core.Tests.Fakes.TweakBuilder;

namespace ApexRig.Core.Tests.Impact;

public class ImpactSummaryTests
{
    private static readonly DateTimeOffset Boot = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);

    private static readonly TweakCatalog Cat = TweakBuilder.Catalog(
        Safe("p.p").With(t => t with { Affects = ["Privacy"] }).Breaks("Tips"),
        Safe("q.q").With(t => t with { Affects = ["Privacy", "Start"] }).Breaks("Tips").Breaks("Recent files"),
        Advanced("g.g").With(t => t with { Affects = ["Gaming"] }).Restart(RestartKind.Reboot),
        Critical("c.c").With(t => t with { Affects = ["Gaming"] }),
        Safe("off.off").With(t => t with { Affects = ["Network"] }));

    private static Dictionary<string, TweakStatus> Status(params string[] applied) =>
        Cat.Tweaks.ToDictionary(t => t.Id, t => new TweakStatus(t.Id, applied.Contains(t.Id) ? TweakState.Applied : TweakState.NotApplied, NotApplicableReason.None, []));

    private static JournalEntry E(JournalKind k, string tweak, DateTimeOffset at) => new(Guid.NewGuid(), at, k, tweak, "machine", null, null, null);

    [Fact]
    public void Groups_by_affects_with_distinct_breaks()
    {
        var s = ImpactSummary.Build(Cat, Status("p.p", "q.q", "g.g"), [], Boot);
        s.Groups.Select(g => g.Affects).ShouldBe(["Privacy", "Gaming", "Start"]);   // by count desc, then name
        var privacy = s.Groups[0];
        privacy.TweakTitles.ShouldBe(["Title p.p", "Title q.q"]);
        privacy.Breaks.Select(b => b.Feature).ShouldBe(["Tips", "Recent files"]);
    }

    [Fact]
    public void Counts_by_tier_of_applied_only()
    {
        var s = ImpactSummary.Build(Cat, Status("p.p", "g.g", "c.c"), [], Boot);
        (s.Safe, s.Advanced, s.Critical).ShouldBe((1, 1, 1));
    }

    [Fact]
    public void RestartPending_true_only_for_reboot_tweaks_changed_after_boot()
    {
        ImpactSummary.Build(Cat, Status("g.g"), [E(JournalKind.Applied, "g.g", Boot.AddMinutes(-5))], Boot).RestartPending.ShouldBeFalse();
        ImpactSummary.Build(Cat, Status("g.g"), [E(JournalKind.Applied, "g.g", Boot.AddMinutes(5))], Boot).RestartPending.ShouldBeTrue();
        ImpactSummary.Build(Cat, Status("p.p"), [E(JournalKind.Applied, "p.p", Boot.AddMinutes(5))], Boot).RestartPending.ShouldBeFalse();
        ImpactSummary.Build(Cat, Status(), [E(JournalKind.Reverted, "g.g", Boot.AddMinutes(5))], Boot).RestartPending.ShouldBeTrue();
    }

    [Fact]
    public void Empty_when_nothing_applied()
    {
        var s = ImpactSummary.Build(Cat, Status(), [], Boot);
        s.Groups.ShouldBeEmpty();
        (s.Safe + s.Advanced + s.Critical).ShouldBe(0);
    }
}
