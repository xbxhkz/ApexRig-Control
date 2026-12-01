using System.Collections.Concurrent;
using ApexRig.Core.Catalog;
using ApexRig.Core.Platform;

namespace ApexRig.Core.Engine;

public enum TweakState { Applied, NotApplied, Partial, NotApplicable }
public enum NotApplicableReason { None, BuildTooOld, BuildTooNew, Edition, RequirementUnmet, TargetMissing, NoInteractiveUser }

public sealed record TweakStatus(string TweakId, TweakState State, NotApplicableReason Reason, IReadOnlyList<LiveWarning> ActiveWarnings);

public sealed class StateDetector(IActionHandler handler, IWindowsInfo windows, ILiveConditions conditions, InteractiveUser? user)
{
    public TweakStatus Detect(TweakDefinition t)
    {
        var warnings = t.Warnings.Where(w => conditions.IsTrue(w.When)).ToList();
        TweakStatus Status(TweakState s, NotApplicableReason r = NotApplicableReason.None) => new(t.Id, s, r, warnings);

        var na = Applicability(t);
        if (na != NotApplicableReason.None) return Status(TweakState.NotApplicable, na);

        var states = t.Actions.Select(handler.Detect).Where(s => s != ActionState.TargetMissing).ToList();
        if (states.Count == 0) return Status(TweakState.NotApplicable, NotApplicableReason.TargetMissing);
        if (states.All(s => s == ActionState.Applied)) return Status(TweakState.Applied);
        if (states.All(s => s == ActionState.NotApplied)) return Status(TweakState.NotApplied);
        return Status(TweakState.Partial);
    }

    public IReadOnlyDictionary<string, TweakStatus> DetectAll(TweakCatalog c)
    {
        var result = new ConcurrentDictionary<string, TweakStatus>(StringComparer.Ordinal);
        Parallel.ForEach(c.Tweaks, t =>
        {
            try { result[t.Id] = Detect(t); }
            catch (Exception)
            {
                // A target we cannot read (access denied, corrupt key) must not take the whole page down.
                result[t.Id] = new TweakStatus(t.Id, TweakState.NotApplicable, NotApplicableReason.TargetMissing, []);
            }
        });
        return result;
    }

    private NotApplicableReason Applicability(TweakDefinition t)
    {
        var a = t.AppliesTo;
        if (windows.Build < a.MinBuild) return NotApplicableReason.BuildTooOld;
        if (a.MaxBuild is { } max && windows.Build > max) return NotApplicableReason.BuildTooNew;
        if (a.Editions is { } eds && !eds.Contains(windows.Edition)) return NotApplicableReason.Edition;
        if (a.Requires.Any(r => !conditions.IsTrue(r))) return NotApplicableReason.RequirementUnmet;
        if (user is null && t.Actions.Any(TargetsUserHive)) return NotApplicableReason.NoInteractiveUser;
        return NotApplicableReason.None;
    }

    public static bool TargetsUserHive(TweakAction a) => a switch
    {
        RegistrySetAction r => r.Hive == RegHive.User,
        RegistryDeleteAction r => r.Hive == RegHive.User,
        _ => false,
    };
}
