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
public sealed class CatalogState(TweakCatalog catalog, Func<StateDetector> detectorFactory, IJournal journal)
{
    public TweakCatalog Catalog { get; } = catalog;
    public IReadOnlyDictionary<string, TweakStatus> Status { get; private set; } = new Dictionary<string, TweakStatus>();
    public JournalReadResult Journal { get; private set; } = new([], 0);

    public event EventHandler? Refreshed;

    public void Refresh()
    {
        var (status, journalResult) = Load();
        Publish(status, journalResult);
    }

    public async Task RefreshAsync()
    {
        var (status, journalResult) = await Task.Run(Load);
        Publish(status, journalResult);
    }

    public BatchPlanner CreatePlanner() => new(Catalog, Status);

    private (IReadOnlyDictionary<string, TweakStatus>, JournalReadResult) Load() =>
        (detectorFactory().DetectAll(Catalog), journal.ReadAll());

    private void Publish(IReadOnlyDictionary<string, TweakStatus> status, JournalReadResult journalResult)
    {
        Status = status;
        Journal = journalResult;
        Refreshed?.Invoke(this, EventArgs.Empty);
    }
}
