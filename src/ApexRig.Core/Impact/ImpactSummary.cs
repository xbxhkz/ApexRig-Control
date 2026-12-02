using ApexRig.Core.Catalog;
using ApexRig.Core.Engine;
using ApexRig.Core.Journal;

namespace ApexRig.Core.Impact;

public sealed record ImpactGroup(string Affects, IReadOnlyList<string> TweakTitles, IReadOnlyList<BreakItem> Breaks);

/// <summary>"What's changed" on the Impact page: everything applied, grouped by what it affects (Phase 2 spec §8.1).</summary>
public sealed record ImpactSummary(IReadOnlyList<ImpactGroup> Groups, int Safe, int Advanced, int Critical, bool RestartPending)
{
    public static ImpactSummary Build(TweakCatalog c, IReadOnlyDictionary<string, TweakStatus> status,
        IReadOnlyList<JournalEntry> journal, DateTimeOffset lastBoot)
    {
        var applied = c.Tweaks.Where(t => status.TryGetValue(t.Id, out var s) && s.State == TweakState.Applied).ToList();

        var groups = applied
            .SelectMany(t => t.Affects.Select(a => (Affects: a, Tweak: t)))
            .GroupBy(x => x.Affects)
            .Select(g => new ImpactGroup(
                g.Key,
                g.Select(x => x.Tweak.Title).ToList(),
                g.SelectMany(x => x.Tweak.Breaks).DistinctBy(b => b.Feature).ToList()))
            .OrderByDescending(g => g.TweakTitles.Count).ThenBy(g => g.Affects, StringComparer.Ordinal)
            .ToList();

        var restartPending = journal
            .Where(e => e.At > lastBoot && e.TweakId is not null && e.Kind is JournalKind.Applied or JournalKind.Reverted)
            .Select(e => c.Find(e.TweakId!))
            .Any(t => t?.Restart is RestartKind.Reboot or RestartKind.SignOut);

        return new ImpactSummary(
            groups,
            applied.Count(t => t.Tier == Tier.Safe),
            applied.Count(t => t.Tier == Tier.Advanced),
            applied.Count(t => t.Tier == Tier.Critical),
            restartPending);
    }
}
