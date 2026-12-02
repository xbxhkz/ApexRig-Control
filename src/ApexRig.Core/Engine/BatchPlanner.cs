using ApexRig.Core.Catalog;

namespace ApexRig.Core.Engine;

public sealed record PlannedChange(TweakDefinition Tweak, ChangeKind Kind, bool AddedAsDependency);
public sealed record PlanProblem(string TweakId, string Message);

/// <param name="Changes">Reverts first (dependents before their dependencies), then applies (dependencies first).</param>
/// <param name="Blocking">Non-empty means Apply is disabled.</param>
public sealed record BatchPlan(
    IReadOnlyList<PlannedChange> Changes,
    IReadOnlyList<PlanProblem> Blocking,
    Tier HighestTier,
    RestartKind Restart,
    IReadOnlyList<(string TweakTitle, BreakItem Item)> Breaks,
    IReadOnlyList<(string TweakTitle, LiveWarning Warning)> ActiveWarnings)
{
    public bool CanExecute => Blocking.Count == 0 && Changes.Count > 0;

    /// <summary>Reverts that can't be planned (their tweak is no longer in the catalog). Shown, not blocking.</summary>
    public IReadOnlyList<PlanProblem> Skipped { get; init; } = [];

    /// <summary>Copied from <see cref="ChangeSet.RevertBatchId"/>: reverts restore only this batch's records.</summary>
    public Guid? RevertBatchId { get; init; }
}

public sealed class BatchPlanner(TweakCatalog catalog, IReadOnlyDictionary<string, TweakStatus> status)
{
    /// <summary>Why a revert can't be planned, and what the user can do about it.</summary>
    public static string SkipMessage(string id)
    {
        if (id.StartsWith("msi.", StringComparison.Ordinal))
            return "The device this changed is no longer present (or Windows isn't reporting it), so ApexRig can't undo it here. " +
                   "Reconnect or re-enable the device and try again, or use the restore point created before the change.";
        if (id.StartsWith("nvidia.", StringComparison.Ordinal))
            return "The NVIDIA profile this changed no longer exists (a driver update or the NVIDIA App may have removed or " +
                   "renamed it), so there is nothing left to undo here. If you need the old setting back, use the restore " +
                   "point created before the change.";
        var parts = id.Split('.');
        if (parts.Length == 3 && parts[0] == "power" && parts[1].Length == 8 && parts[1].All(Uri.IsHexDigit))
            return "The power plan this changed no longer exists, so there is nothing left to undo. " +
                   "If it was deleted by mistake, use the restore point created before the change.";
        return $"'{id}' is no longer in this version's catalog, so it can't be undone automatically";
    }

    public BatchPlan Plan(ChangeSet set)
    {
        var blocking = new List<PlanProblem>();
        var skipped = new List<PlanProblem>();
        var known = new List<(TweakDefinition t, ChangeKind k)>();
        foreach (var (id, kind) in set.Items)
        {
            if (catalog.Find(id) is { } t) known.Add((t, kind));
            else if (kind != ChangeKind.Apply)
                skipped.Add(new(id, SkipMessage(id)));
            else blocking.Add(new(id, $"'{id}' is not in the catalog"));
        }

        var reverting = known.Where(x => x.k != ChangeKind.Apply).Select(x => x.t.Id).ToHashSet();
        var staged = known.Where(x => x.k == ChangeKind.Apply).Select(x => x.t.Id).ToHashSet();

        bool IsApplied(string id) =>
            status.TryGetValue(id, out var s) && s.State is TweakState.Applied && !reverting.Contains(id);

        // Applies, dependencies first; missing dependencies are added and flagged.
        var applies = new List<PlannedChange>();
        var done = new HashSet<string>();
        var visiting = new HashSet<string>();
        void Visit(TweakDefinition t, bool asDependency)
        {
            if (done.Contains(t.Id)) return;
            if (!visiting.Add(t.Id))
            {
                blocking.Add(new(t.Id, $"{t.Title} is part of a dependency cycle"));
                return;
            }
            foreach (var depId in t.DependsOn)
            {
                if (IsApplied(depId)) continue;
                if (catalog.Find(depId) is { } dep) Visit(dep, asDependency: !staged.Contains(depId));
                else blocking.Add(new(t.Id, $"{t.Title} needs '{depId}', which is not in the catalog"));
            }
            visiting.Remove(t.Id);
            if (done.Add(t.Id)) applies.Add(new(t, ChangeKind.Apply, asDependency));
        }
        foreach (var (t, _) in known.Where(x => x.k == ChangeKind.Apply)) Visit(t, asDependency: false);

        // Reverts, dependents before what they depend on.
        var revertDefs = known.Where(x => x.k == ChangeKind.Revert).Select(x => x.t).ToList();
        var reverts = revertDefs
            .OrderByDescending(t => DependencyDepth(t, revertDefs.Select(r => r.Id).ToHashSet()))
            .Select(t => new PlannedChange(t, ChangeKind.Revert, false))
            .ToList();

        // Resets to the Windows default (Phase 2 spec §7.3): ordered with reverts; a reset of a tweak that
        // doesn't apply to this PC is skipped rather than blocking the whole reset.
        var resets = new List<PlannedChange>();
        foreach (var (t, _) in known.Where(x => x.k == ChangeKind.ResetToDefault))
        {
            if (status.TryGetValue(t.Id, out var st) && st.State == TweakState.NotApplicable)
                skipped.Add(new(t.Id, $"{t.Title} does not apply to this PC, so it was left as it is"));
            else resets.Add(new(t, ChangeKind.ResetToDefault, false));
        }

        var changes = reverts.Concat(resets).Concat(applies).ToList();

        // Only applies are gated on applicability: undoing a recorded change must always be possible,
        // even if the hardware or account that made the tweak applicable has since gone away.
        foreach (var c in applies)
            if (status.TryGetValue(c.Tweak.Id, out var s) && s.State == TweakState.NotApplicable)
                blocking.Add(new(c.Tweak.Id, $"{c.Tweak.Title} does not apply to this PC"));

        // After this batch, which tweaks will be on?
        var onAfter = catalog.Tweaks.Where(t => IsApplied(t.Id)).Select(t => t.Id)
            .Concat(applies.Select(a => a.Tweak.Id)).ToHashSet();

        foreach (var a in applies)
            foreach (var other in onAfter.Where(o => o != a.Tweak.Id).Select(catalog.Find).OfType<TweakDefinition>())
                if (a.Tweak.ConflictsWith.Contains(other.Id) || other.ConflictsWith.Contains(a.Tweak.Id))
                    if (!blocking.Any(b => b.TweakId == other.Id && b.Message.Contains(a.Tweak.Title)))
                        blocking.Add(new(a.Tweak.Id, $"{a.Tweak.Title} conflicts with {other.Title}"));

        foreach (var r in reverts)
            foreach (var dependent in catalog.Tweaks.Where(t => onAfter.Contains(t.Id) && t.DependsOn.Contains(r.Tweak.Id)))
                blocking.Add(new(r.Tweak.Id, $"{dependent.Title} depends on this"));

        var applying = applies.Select(a => a.Tweak).ToList();
        return new BatchPlan(
            changes,
            blocking,
            changes.Count == 0 ? Tier.Safe : changes.Max(c => c.Tweak.Tier),
            changes.Count == 0 ? RestartKind.None : changes.Max(c => c.Tweak.Restart),
            applying.SelectMany(t => t.Breaks.Select(b => (t.Title, b))).ToList(),
            applying.SelectMany(t => (status.TryGetValue(t.Id, out var s) ? s.ActiveWarnings : []).Select(w => (t.Title, w))).ToList())
        {
            Skipped = skipped,
            RevertBatchId = set.RevertBatchId,
        };
    }

    /// <summary>How many tweaks in <paramref name="scope"/> this one (transitively) depends on.</summary>
    private int DependencyDepth(TweakDefinition t, HashSet<string> scope, HashSet<string>? seen = null)
    {
        seen ??= [];
        if (!seen.Add(t.Id)) return 0;
        return t.DependsOn.Where(scope.Contains).Select(catalog.Find).OfType<TweakDefinition>()
            .Select(d => 1 + DependencyDepth(d, scope, seen)).DefaultIfEmpty(0).Max();
    }
}
