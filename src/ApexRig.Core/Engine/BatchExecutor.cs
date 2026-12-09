using ApexRig.Core.Catalog;
using ApexRig.Core.Journal;
using ApexRig.Core.Platform;

namespace ApexRig.Core.Engine;

public enum ItemOutcome { Applied, Reverted, Failed, SkippedTargetMissing }
public sealed record ItemResult(string TweakId, ItemOutcome Outcome, string? Error);
public enum BatchOutcome { Completed, CompletedWithErrors, BlockedNoRestorePoint }

public sealed record BatchResult(
    Guid BatchId, BatchOutcome Outcome, RestorePointResult RestorePoint,
    IReadOnlyList<ItemResult> Items, RestartKind Restart);

/// <summary>
/// Executes a plan: restore point (with the Critical gate), then for every action a journaled
/// "Before" snapshot is flushed to disk before the system is touched.
/// </summary>
public sealed class BatchExecutor(
    IActionHandler handler, IJournal journal, IRestorePoints restorePoints, IShellControl shell,
    InteractiveUser? user, TimeProvider time)
{
    public const string FrequencyValueName = RestorePointGate.FrequencyValueName;
    public const string FrequencyKeyPath = RestorePointGate.FrequencyKeyPath;

    public BatchResult Execute(BatchPlan plan, RestorePointChoice choice)
    {
        if (plan.Blocking.Count > 0)
            throw new InvalidOperationException("Plan has blocking problems: " + string.Join("; ", plan.Blocking.Select(b => b.Message)));

        var batch = Guid.NewGuid();
        void Log(JournalKind k, string? tweak = null, string? target = null, int? idx = null, ActionSnapshot? snap = null, string? detail = null) =>
            journal.Append(new JournalEntry(batch, time.GetUtcNow(), k, tweak, target ?? JournalEntry.MachineTarget, idx, snap, detail));

        Log(JournalKind.BatchStarted, detail: $"{plan.Changes.Count} change(s)");

        var rp = CreateRestorePoint(plan, choice, batch, Log);
        Log(JournalKind.RestorePoint, detail: RestorePointGate.Describe(rp));

        if (rp.Outcome != RestorePointOutcome.Created && plan.HighestTier == Tier.Critical && choice != RestorePointChoice.OwnBackup)
        {
            Log(JournalKind.BatchCompleted, detail: "blocked: no restore point");
            return new BatchResult(batch, BatchOutcome.BlockedNoRestorePoint, rp, [], RestartKind.None);
        }
        if (choice == RestorePointChoice.OwnBackup)
            Log(JournalKind.OwnBackupAcknowledged, detail: "I have my own backup — proceed anyway");

        var items = new List<ItemResult>();
        foreach (var change in plan.Changes)
            items.Add(change.Kind switch
            {
                ChangeKind.Apply => Apply(change.Tweak, batch, Log),
                ChangeKind.ResetToDefault => ResetToDefault(change.Tweak, Log),
                _ => Revert(change.Tweak, batch, plan.RevertBatchId, Log),
            });

        var succeeded = items.Any(i => i.Outcome is ItemOutcome.Applied or ItemOutcome.Reverted);
        if (plan.Restart == RestartKind.Explorer && succeeded)
        {
            try { shell.RestartExplorer(); }
            catch (Exception ex) { Log(JournalKind.Failed, detail: $"Explorer restart: {ex.Message}"); }
        }

        Log(JournalKind.BatchCompleted);
        var outcome = items.Any(i => i.Outcome == ItemOutcome.Failed) ? BatchOutcome.CompletedWithErrors : BatchOutcome.Completed;
        return new BatchResult(batch, outcome, rp, items, plan.Restart);
    }

    private delegate void LogFn(JournalKind k, string? tweak = null, string? target = null, int? idx = null, ActionSnapshot? snap = null, string? detail = null);

    private RestorePointResult CreateRestorePoint(BatchPlan plan, RestorePointChoice choice, Guid batch, LogFn log) =>
        RestorePointGate.Create(restorePoints, choice, $"ApexRig-Control: before {plan.Changes.Count} change(s)", batch,
            (kind, snap, detail) => log(kind, snap: snap, detail: detail));

    private ItemResult Apply(TweakDefinition t, Guid batch, LogFn log)
    {
        var touched = 0;
        var captured = new List<(int Index, string Target, ActionSnapshot Snapshot)>();
        try
        {
            for (var i = 0; i < t.Actions.Count; i++)
            {
                var a = t.Actions[i];
                if (handler.Detect(a) == ActionState.TargetMissing) continue;
                var snap = handler.Capture(a);
                log(JournalKind.Before, t.Id, TargetOf(a), i, snap);
                captured.Add((i, TargetOf(a), snap));
                handler.Apply(a);
                touched++;
            }
        }
        catch (TargetMissingException) when (touched == 0)
        {
            return new ItemResult(t.Id, ItemOutcome.SkippedTargetMissing, null);
        }
        catch (Exception ex)
        {
            log(JournalKind.Failed, t.Id, detail: ex.Message);
            if (touched > 0) RollBack(t.Id, batch, captured, log);
            return new ItemResult(t.Id, ItemOutcome.Failed, ex.Message);
        }

        if (touched == 0) return new ItemResult(t.Id, ItemOutcome.SkippedTargetMissing, null);
        log(JournalKind.Applied, t.Id);
        return new ItemResult(t.Id, ItemOutcome.Applied, null);
    }

    /// <summary>
    /// A later step failed after earlier ones applied: undo every step this apply touched (the failed one too, in
    /// case it half-happened), newest first, so a failed apply never leaves the tweak half-applied. Each undone step
    /// gets a Reverted entry naming this batch and step, which closes its Before; a step that can't be undone keeps
    /// its Before, revertible from History.
    /// </summary>
    private void RollBack(string tweakId, Guid batch, List<(int Index, string Target, ActionSnapshot Snapshot)> captured, LogFn log)
    {
        for (var i = captured.Count - 1; i >= 0; i--)
        {
            var (index, target, snap) = captured[i];
            try { handler.Restore(snap); }
            catch (TargetMissingException) { }
            catch (Exception) { continue; }
            log(JournalKind.Reverted, tweakId, target, index, detail: batch.ToString());
        }
    }

    /// <summary>
    /// Writes each action's Windows default. A Before is journaled like any change, so a reset can itself be
    /// reverted back to what was there.
    /// </summary>
    private ItemResult ResetToDefault(TweakDefinition t, LogFn log)
    {
        try
        {
            for (var i = 0; i < t.Actions.Count; i++)
            {
                var a = t.Actions[i];
                if (handler.IsAtDefault(a) is not false) continue; // missing target, or already default
                log(JournalKind.Before, t.Id, TargetOf(a), i, handler.Capture(a));
                handler.ApplyDefault(a);
            }
            log(JournalKind.Applied, t.Id, detail: ResetDetail);
            return new ItemResult(t.Id, ItemOutcome.Reverted, null);
        }
        catch (Exception ex)
        {
            log(JournalKind.Failed, t.Id, detail: ex.Message);
            return new ItemResult(t.Id, ItemOutcome.Failed, ex.Message);
        }
    }

    public const string ResetDetail = "reset-to-default";

    private ItemResult Revert(TweakDefinition t, Guid batch, Guid? onlyBatch, LogFn log)
    {
        try
        {
            var befores = JournalQueries.RevertibleBefores(journal.ReadAll().Entries, t.Id)
                .Where(b => b.BatchId != batch && (onlyBatch is null || b.BatchId == onlyBatch)).ToList();

            // Check every entry before touching anything, so a refused revert leaves the system and journal as they were.
            foreach (var b in befores)
            {
                if (b.Target != JournalEntry.MachineTarget && b.Target != user?.Sid)
                {
                    var msg = $"This change was made for another Windows account ({b.Target}). Sign in as that account to undo it.";
                    log(JournalKind.Failed, t.Id, detail: msg);
                    return new ItemResult(t.Id, ItemOutcome.Failed, msg);
                }
                if (!SnapshotMatchesCatalog(t, b))
                {
                    const string msg = "A recorded original value doesn't match this tweak's definition, so it was not restored. The change journal may have been edited.";
                    log(JournalKind.Failed, t.Id, detail: msg);
                    return new ItemResult(t.Id, ItemOutcome.Failed, msg);
                }
            }

            if (befores.Count > 0)
            {
                var restored = 0;
                foreach (var b in befores)
                {
                    try { handler.Restore(b.Snapshot!); }
                    catch (TargetMissingException) { continue; }   // e.g. the power plan was deleted: nothing to restore
                    log(JournalKind.Reverted, t.Id, b.Target, b.ActionIndex, detail: b.BatchId.ToString());
                    restored++;
                }
                if (restored == 0) return new ItemResult(t.Id, ItemOutcome.SkippedTargetMissing, null);
            }
            else
            {
                for (var i = 0; i < t.Actions.Count; i++)
                {
                    var a = t.Actions[i];
                    if (handler.Detect(a) == ActionState.TargetMissing) continue;
                    handler.ApplyDefault(a);
                    log(JournalKind.Reverted, t.Id, TargetOf(a), i, detail: JournalEntry.DefaultRevert);
                }
            }
            return new ItemResult(t.Id, ItemOutcome.Reverted, null);
        }
        catch (Exception ex)
        {
            log(JournalKind.Failed, t.Id, detail: ex.Message);
            return new ItemResult(t.Id, ItemOutcome.Failed, ex.Message);
        }
    }

    /// <summary>
    /// The elevated process only restores what the catalog action at that index could have changed:
    /// the same registry value, service or task. Anything else in the journal is ignored.
    /// </summary>
    private static bool SnapshotMatchesCatalog(TweakDefinition t, JournalEntry b)
    {
        if (b.Snapshot is AmdFeatureSnapshot or AmdProfileCreateSnapshot or AmdPropertySnapshot
            or IntelFeatureSnapshot or IntelAppEntrySnapshot or IntelPerAppSwitchSnapshot)
            return t.Actions.Any(a => Matches(a, b.Snapshot));   // a game's tweak gains actions as settings are added
        return b.ActionIndex is { } i && i >= 0 && i < t.Actions.Count && Matches(t.Actions[i], b.Snapshot);
    }

    private static bool Matches(TweakAction action, ActionSnapshot? snapshot)
    {
        static bool Same(string x, string y) => string.Equals(x, y, StringComparison.OrdinalIgnoreCase);
        static bool SameApp(string? x, string? y) => string.Equals(x, y, StringComparison.OrdinalIgnoreCase);
        return (action, snapshot) switch
        {
            (RegistrySetAction a, RegistrySnapshot s) => a.Hive == s.Hive && Same(a.Path, s.Path) && Same(a.Name, s.Name),
            (RegistryDeleteAction a, RegistrySnapshot s) => a.Hive == s.Hive && Same(a.Path, s.Path) && Same(a.Name, s.Name),
            (ServiceStartAction a, ServiceSnapshot s) => Same(a.ServiceName, s.ServiceName),
            (ScheduledTaskAction a, TaskSnapshot s) => Same(a.TaskPath, s.TaskPath),
            // NVIDIA profile names are case-sensitive (the driver has 'Kenshi' and 'kenshi').
            (NvidiaSettingAction a, NvidiaSnapshot s) => a.Profile == s.Profile && a.SettingId == s.SettingId,
            (NvidiaUnsetAction a, NvidiaSnapshot s) => a.Profile == s.Profile && a.SettingId == s.SettingId,
            (AmdFeatureAction a, AmdFeatureSnapshot s) => s.Group.Any(g => g.Feature == a.Target.Feature),
            (AmdProfileCreateAction a, AmdProfileCreateSnapshot s) => a.Profile == s.Profile,
            (AmdPropertyAction a, AmdPropertySnapshot s) => a.Profile == s.Profile && a.Property == s.Property,
            (IntelFeatureAction a, IntelFeatureSnapshot s) => s.Group.Count > 0 && s.Group[0].Feature == a.Feature && SameApp(a.App, s.App),
            (IntelAppEntryAction a, IntelAppEntrySnapshot s) => Same(a.App, s.App),
            (IntelPerAppSwitchAction, IntelPerAppSwitchSnapshot) => true,
            (PowerSettingAction a, PowerSnapshot s) => a.Subgroup == s.Subgroup && a.Setting == s.Setting && (a.Scheme is null || a.Scheme == s.Scheme),
            _ => false,
        };
    }

    private string TargetOf(TweakAction a) =>
        StateDetector.TargetsUserHive(a) ? user?.Sid ?? throw new InvalidOperationException("No signed-in user for a per-user tweak")
                                          : JournalEntry.MachineTarget;
}
