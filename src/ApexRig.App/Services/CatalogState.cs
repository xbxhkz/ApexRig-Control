using ApexRig.Core.Catalog;
using ApexRig.Core.Engine;
using ApexRig.Core.Journal;
using ApexRig.Core.Platform;

namespace ApexRig.App.Services;

/// <summary>DI-friendly wrapper: the signed-in user may legitimately be absent.</summary>
public sealed record UserContext(InteractiveUser? User);

/// <summary>
/// The catalog plus the latest detected state of every tweak and the journal. Pages read from here and
/// call <see cref="RefreshAsync"/> after any apply; everyone is notified through <see cref="Refreshed"/>.
/// </summary>
public sealed class CatalogState(TweakCatalog catalog, Func<StateDetector> detectorFactory, IJournal journal,
    IEnumerable<ApexRig.Core.Dynamic.IDynamicTweakSource>? sources = null)
{
    private readonly IReadOnlyList<ApexRig.Core.Dynamic.IDynamicTweakSource> _sources = sources?.ToList() ?? [];

    /// <summary>The shipped catalog only: what the Tweaks page, presets, Dashboard and Windows Defaults use.</summary>
    public TweakCatalog BaseCatalog { get; } = catalog;

    /// <summary>Shipped catalog plus dynamic (power plan / MSI) tweaks; rebuilt on every refresh.</summary>
    public TweakCatalog Catalog { get; private set; } = catalog;
    public IReadOnlyDictionary<string, TweakStatus> Status { get; private set; } = new Dictionary<string, TweakStatus>();
    public JournalReadResult Journal { get; private set; } = new([], 0);

    public event EventHandler? Refreshed;

    public void Refresh()
    {
        var (merged, status, journalResult) = LoadAll();
        Publish(merged, status, journalResult);
    }

    public async Task RefreshAsync()
    {
        var (merged, status, journalResult) = await Task.Run(LoadAll);
        Publish(merged, status, journalResult);
    }

    public BatchPlanner CreatePlanner() => new(Catalog, Status);

    private (TweakCatalog, IReadOnlyDictionary<string, TweakStatus>, JournalReadResult) LoadAll()
    {
        var merged = Merge();
        return (merged, detectorFactory().DetectAll(merged), journal.ReadAll());
    }

    private TweakCatalog Merge()
    {
        if (_sources.Count == 0) return BaseCatalog;
        var all = new List<TweakDefinition>(BaseCatalog.Tweaks);
        var ids = all.Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var source in _sources)
        {
            IReadOnlyList<TweakDefinition> generated;
            try { generated = source.Generate(); }
            catch (Exception) { continue; } // one broken source must not hide the others
            foreach (var t in generated)
                if (ids.Add(t.Id)) all.Add(t);   // a dynamic id can never shadow a shipped tweak
        }
        return new TweakCatalog(all);
    }

    private void Publish(TweakCatalog merged, IReadOnlyDictionary<string, TweakStatus> status, JournalReadResult journalResult)
    {
        Catalog = merged;
        Status = status;
        Journal = journalResult;
        Refreshed?.Invoke(this, EventArgs.Empty);
    }
}
