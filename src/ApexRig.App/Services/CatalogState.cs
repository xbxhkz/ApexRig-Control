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

    // Loads can overlap (startup RefreshAsync vs. a page's sync Refresh). Each load is numbered when it starts;
    // a result older than the last one published is dropped, so a stale catalog never overwrites a newer one.
    private readonly Lock _loadGate = new();
    private long _loadsStarted;
    private long _lastPublished;

    // Last good output per source, used when a source throws (a transient SetupAPI/powrprof failure must not
    // make its tweaks — and their Pending entries — vanish).
    private readonly Dictionary<ApexRig.Core.Dynamic.IDynamicTweakSource, IReadOnlyList<TweakDefinition>> _lastGood = [];

    /// <summary>The shipped catalog only: what the Tweaks page, presets, Dashboard and Windows Defaults use.</summary>
    public TweakCatalog BaseCatalog { get; } = catalog;

    /// <summary>Shipped catalog plus dynamic (power plan / MSI) tweaks; rebuilt on every refresh.</summary>
    public TweakCatalog Catalog { get; private set; } = catalog;
    public IReadOnlyDictionary<string, TweakStatus> Status { get; private set; } = new Dictionary<string, TweakStatus>();
    public JournalReadResult Journal { get; private set; } = new([], 0);

    public event EventHandler? Refreshed;

    public void Refresh()
    {
        var (gen, merged, status, journalResult) = LoadAll();
        Publish(gen, merged, status, journalResult);
    }

    public async Task RefreshAsync()
    {
        var (gen, merged, status, journalResult) = await Task.Run(LoadAll);
        Publish(gen, merged, status, journalResult);
    }

    public BatchPlanner CreatePlanner() => new(Catalog, Status);

    private (long, TweakCatalog, IReadOnlyDictionary<string, TweakStatus>, JournalReadResult) LoadAll()
    {
        var gen = Interlocked.Increment(ref _loadsStarted);
        var merged = Merge();
        // Detection shares live-condition state; one detection at a time.
        lock (_loadGate) return (gen, merged, detectorFactory().DetectAll(merged), journal.ReadAll());
    }

    private TweakCatalog Merge()
    {
        if (_sources.Count == 0) return BaseCatalog;
        var all = new List<TweakDefinition>(BaseCatalog.Tweaks);
        var ids = all.Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var source in _sources)
        {
            IReadOnlyList<TweakDefinition> generated;
            try
            {
                generated = source.Generate();
                lock (_lastGood) _lastGood[source] = generated;
            }
            catch (Exception)
            {
                // One broken source must not hide the others, and a transient failure keeps its last good list.
                lock (_lastGood) generated = _lastGood.GetValueOrDefault(source) ?? [];
            }
            foreach (var t in generated)
                if (ids.Add(t.Id)) all.Add(t);   // a dynamic id can never shadow a shipped tweak
        }
        return new TweakCatalog(all);
    }

    private void Publish(long gen, TweakCatalog merged, IReadOnlyDictionary<string, TweakStatus> status, JournalReadResult journalResult)
    {
        if (gen < Interlocked.Read(ref _lastPublished)) return;   // a newer load already published
        Interlocked.Exchange(ref _lastPublished, gen);
        Catalog = merged;
        Status = status;
        Journal = journalResult;
        Refreshed?.Invoke(this, EventArgs.Empty);
    }
}
