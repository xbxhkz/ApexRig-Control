namespace ApexRig.Core.Engine;

/// <summary>
/// Apply turns a tweak on; Revert restores what ApexRig recorded before changing it; ResetToDefault writes the
/// Windows default regardless of history (the "Windows Defaults" action).
/// </summary>
public enum ChangeKind { Apply, Revert, ResetToDefault }

/// <summary>The staged (pending) changes. Nothing touches the system until a batch built from it is executed.</summary>
public sealed class ChangeSet
{
    private readonly Dictionary<string, ChangeKind> _items = new(StringComparer.Ordinal);

    public event EventHandler? Changed;

    public IReadOnlyDictionary<string, ChangeKind> Items => _items;

    /// <summary>
    /// When set, Revert restores only what this batch recorded (History "Revert" on one batch), instead of
    /// every recorded change for the tweak (Revert all / toggling off).
    /// </summary>
    public Guid? RevertBatchId { get; set; }

    public void Set(string tweakId, ChangeKind kind)
    {
        _items[tweakId] = kind;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Remove(string tweakId)
    {
        if (_items.Remove(tweakId)) Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Clear()
    {
        _items.Clear();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Replaces all items with one notification.</summary>
    public void ReplaceWith(IEnumerable<KeyValuePair<string, ChangeKind>> items)
    {
        _items.Clear();
        foreach (var (k, v) in items) _items[k] = v;
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
