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
    public const string FrequencyValueName = "SystemRestorePointCreationFrequency";
    public const string FrequencyKeyPath = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\SystemRestore";

    public BatchResult Execute(BatchPlan plan, RestorePointChoice choice)
    {
        if (plan.Blocking.Count > 0)
            throw new InvalidOperationException("Plan has blocking problems: " + string.Join("; ", plan.Blocking.Select(b => b.Message)));

        var batch = Guid.NewGuid();
        void Log(JournalKind k, string? tweak = null, string? target = null, int? idx = null, ActionSnapshot? snap = null, string? detail = null) =>
            journal.Append(new JournalEntry(batch, time.GetUtcNow(), k, tweak, target ?? JournalEntry.MachineTarget, idx, snap, detail));

        Log(JournalKind.BatchStarted, detail: $"{plan.Changes.Count} change(s)");

        var rp = CreateRestorePoint(plan, choice, batch, Log);
        Log(JournalKind.RestorePoint, detail: rp.Detail is null ? rp.Outcome.ToString() : $"{rp.Outcome}: {rp.Detail}");

        if (rp.Outcome != RestorePointOutcome.Created && plan.HighestTier == Tier.Critical && choice != RestorePointChoice.OwnBackup)
        {
            Log(JournalKind.BatchCompleted, detail: "blocked: no restore point");
            return new BatchResult(batch, BatchOutcome.BlockedNoRestorePoint, rp, [], RestartKind.None);
        }
        if (choice == RestorePointChoice.OwnBackup)
            Log(JournalKind.OwnBackupAcknowledged, detail: "I have my own backup — proceed anyway");

        var items = new List<ItemResult>();
        foreach (var change in plan.Changes)
            items.Add(change.Kind == ChangeKind.Apply ? Apply(change.Tweak, Log) : Revert(change.Tweak, batch, Log));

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

    private RestorePointResult CreateRestorePoint(BatchPlan plan, RestorePointChoice choice, Guid batch, LogFn log)
    {
        var description = $"ApexRig-Control: before {plan.Changes.Count} change(s)";
        try
        {
            switch (choice)
            {
                case RestorePointChoice.EnableSystemRestore:
                    restorePoints.EnableOnSystemDrive();
                    return restorePoints.TryCreate(description);

                case RestorePointChoice.LiftLimitOnce:
                    var original = restorePoints.GetCreationFrequencyMinutes();
                    var snap = new RegistrySnapshot(RegHive.Machine, FrequencyKeyPath, FrequencyValueName,
                        original is { } m ? new RegistryValue(RegKind.DWord, (uint)m) : null);
                    log(JournalKind.Before, snap: snap, detail: FrequencyValueName);
                    restorePoints.SetCreationFrequencyMinutes(0);
                    try { return restorePoints.TryCreate(description); }
                    finally
                    {
                        restorePoints.SetCreationFrequencyMinutes(original);
                        log(JournalKind.Reverted, idx: null, detail: batch.ToString());
                    }

                default:
                    return restorePoints.TryCreate(description);
            }
        }
        catch (Exception ex)
        {
            return new RestorePointResult(RestorePointOutcome.Failed, ex.Message);
        }
    }

    private ItemResult Apply(TweakDefinition t, LogFn log)
    {
        var touched = 0;
        try
        {
            for (var i = 0; i < t.Actions.Count; i++)
            {
                var a = t.Actions[i];
                if (handler.Detect(a) == ActionState.TargetMissing) continue;
                var snap = handler.Capture(a);
                log(JournalKind.Before, t.Id, TargetOf(a), i, snap);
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
            return new ItemResult(t.Id, ItemOutcome.Failed, ex.Message);
        }

        if (touched == 0) return new ItemResult(t.Id, ItemOutcome.SkippedTargetMissing, null);
        log(JournalKind.Applied, t.Id);
        return new ItemResult(t.Id, ItemOutcome.Applied, null);
    }

    private ItemResult Revert(TweakDefinition t, Guid batch, LogFn log)
    {
        try
        {
            var befores = JournalQueries.RevertibleBefores(journal.ReadAll().Entries, t.Id)
                .Where(b => b.BatchId != batch).ToList();
            if (befores.Count > 0)
            {
                foreach (var b in befores)
                {
                    handler.Restore(b.Snapshot!);
                    log(JournalKind.Reverted, t.Id, b.Target, b.ActionIndex, detail: b.BatchId.ToString());
                }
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

    private string TargetOf(TweakAction a) =>
        StateDetector.TargetsUserHive(a) ? user?.Sid ?? throw new InvalidOperationException("No signed-in user for a per-user tweak")
                                          : JournalEntry.MachineTarget;
}
