using ApexRig.Core.Catalog;
using ApexRig.Core.Engine;

namespace ApexRig.Core.Presets;

/// <param name="Total">Tweaks in the preset that exist in the catalog.</param>
public sealed record PresetProgress(int Total, int Applied, int NotApplicable, Tier HighestTier, RestartKind Restart)
{
    /// <summary>Everything that can apply on this PC already has.</summary>
    public bool IsFullyApplied => Applied > 0 && Applied + NotApplicable == Total;
}

public static class PresetStaging
{
    /// <summary>
    /// A fresh change set with <see cref="ChangeKind.Apply"/> for each preset tweak that isn't applied yet and
    /// applies to this PC. Never contains reverts, and never touches the shared Pending set.
    /// </summary>
    public static ChangeSet Stage(PresetDefinition p, TweakCatalog c, IReadOnlyDictionary<string, TweakStatus> status)
    {
        var set = new ChangeSet();
        set.ReplaceWith(Known(p, c)
            .Where(t => State(status, t.Id) is not (TweakState.Applied or TweakState.NotApplicable))
            .Select(t => KeyValuePair.Create(t.Id, ChangeKind.Apply)));
        return set;
    }

    public static PresetProgress Progress(PresetDefinition p, TweakCatalog c, IReadOnlyDictionary<string, TweakStatus> status)
    {
        var tweaks = Known(p, c).ToList();
        return new PresetProgress(
            tweaks.Count,
            tweaks.Count(t => State(status, t.Id) == TweakState.Applied),
            tweaks.Count(t => State(status, t.Id) == TweakState.NotApplicable),
            tweaks.Count == 0 ? Tier.Safe : tweaks.Max(t => t.Tier),
            tweaks.Count == 0 ? RestartKind.None : tweaks.Max(t => t.Restart));
    }

    private static IEnumerable<TweakDefinition> Known(PresetDefinition p, TweakCatalog c) =>
        p.TweakIds.Distinct().Select(c.Find).OfType<TweakDefinition>();

    private static TweakState State(IReadOnlyDictionary<string, TweakStatus> status, string id) =>
        status.TryGetValue(id, out var s) ? s.State : TweakState.NotApplied;
}
