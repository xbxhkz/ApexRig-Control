using ApexRig.App.Services;
using ApexRig.Core.Catalog;
using ApexRig.Core.Engine;
using ApexRig.Core.Platform;

namespace ApexRig.App.Apply;

public interface IDialogService
{
    /// <summary>Lists every change, what it breaks and live warnings. Returns false when cancelled or blocked.</summary>
    Task<bool> ConfirmReview(BatchPlan plan);

    /// <summary>Worst case + recovery for each Critical tweak; hold-to-confirm for 3 seconds.</summary>
    Task<bool> ConfirmCritical(IReadOnlyList<TweakDefinition> critical);

    /// <returns>null when the user cancels.</returns>
    Task<RestorePointChoice?> ResolveRestorePointBlocked(RestorePointResult result);

    Task ShowResult(BatchResult result);

    /// <summary>A yes/no question (e.g. suspending BitLocker for a deep clean).</summary>
    /// <returns>true only when the user picked <paramref name="yes"/>.</returns>
    Task<bool> Ask(string title, string message, string yes);
}

/// <summary>
/// Review → (Critical confirm) → execute → (restore-point resolution) → result → refresh, for the change set
/// it is given. The Pending bar passes the shared set; presets, Windows Defaults and History pass their own,
/// so those batches never pick up — or disturb — what the user has staged (Phase 2 spec §7.4).
/// </summary>
public sealed class ApplyFlow(CatalogState state, BatchExecutor executor, IDialogService dialogs)
{
    private int _running;

    /// <summary>
    /// Applies <paramref name="set"/>. Afterwards, items that applied or were skipped are removed from it and
    /// failed items stay, so a set the user can see (Pending) keeps them for a retry.
    /// </summary>
    /// <returns>null when nothing was applied (empty, cancelled, blocked).</returns>
    public async Task<BatchResult?> RunAsync(ChangeSet set)
    {
        if (set.Items.Count == 0) return null;
        if (Interlocked.Exchange(ref _running, 1) == 1) return null;
        try
        {
            var plan = state.CreatePlanner().Plan(set);
            if (!await dialogs.ConfirmReview(plan) || !plan.CanExecute) return null;

            var critical = plan.Changes.Where(c => c.Tweak.Tier == Tier.Critical).Select(c => c.Tweak).ToList();
            if (critical.Count > 0 && !await dialogs.ConfirmCritical(critical)) return null;

            var result = await Task.Run(() => executor.Execute(plan, RestorePointChoice.Default));
            while (result.Outcome == BatchOutcome.BlockedNoRestorePoint)
            {
                var choice = await dialogs.ResolveRestorePointBlocked(result.RestorePoint);
                if (choice is null) return null;
                var chosen = choice.Value;
                result = await Task.Run(() => executor.Execute(plan, chosen));
            }

            await dialogs.ShowResult(result);

            var keep = result.Items.Where(i => i.Outcome == ItemOutcome.Failed).Select(i => i.TweakId).ToHashSet();
            set.ReplaceWith(set.Items.Where(kv => keep.Contains(kv.Key)).ToList());
            await state.RefreshAsync();
            return result;
        }
        finally
        {
            Interlocked.Exchange(ref _running, 0);
        }
    }
}
