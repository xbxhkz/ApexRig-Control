namespace ApexRig.Core.Catalog;

public sealed class TweakCatalog
{
    private readonly Dictionary<string, TweakDefinition> _byId;

    public TweakCatalog(IReadOnlyList<TweakDefinition> tweaks)
    {
        Tweaks = tweaks;
        _byId = tweaks.ToDictionary(t => t.Id, StringComparer.Ordinal);
        Categories = tweaks.Select(t => t.Category).Distinct().ToList();
    }

    public IReadOnlyList<TweakDefinition> Tweaks { get; }
    public IReadOnlyList<string> Categories { get; }

    public TweakDefinition? Find(string id) => _byId.GetValueOrDefault(id);
}
