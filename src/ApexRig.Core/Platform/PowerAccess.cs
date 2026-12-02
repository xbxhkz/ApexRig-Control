namespace ApexRig.Core.Platform;

public sealed record PowerScheme(Guid Id, string Name, bool IsActive);

public sealed record PowerValueRange(uint Min, uint Max, uint Increment, string Unit, IReadOnlyList<string> PossibleValues);

/// <summary>Windows power plans (powrprof). Values are the raw AC/DC indexes Windows stores.</summary>
public interface IPowerAccess
{
    IReadOnlyList<PowerScheme> Schemes();
    Guid ActiveScheme();

    /// <returns>null when the scheme or setting doesn't exist.</returns>
    (uint Ac, uint Dc)? Read(Guid scheme, Guid subgroup, Guid setting);

    /// <summary>Writes both values; re-applies the plan when it is the active one.</summary>
    void Write(Guid scheme, Guid subgroup, Guid setting, uint ac, uint dc);

    PowerValueRange? Range(Guid subgroup, Guid setting);
    bool? IsHidden(Guid subgroup, Guid setting);
    void SetHidden(Guid subgroup, Guid setting, bool hidden);
    Guid Duplicate(Guid source, string newName);
    void Rename(Guid scheme, string name);
    void Delete(Guid scheme);
    void Activate(Guid scheme);
}

/// <summary>Used where no power access is wired (tests, older call sites): every power target reads as missing.</summary>
public sealed class NoPowerAccess : IPowerAccess
{
    public static readonly NoPowerAccess Instance = new();
    private static InvalidOperationException Unavailable() => new("Power plans are not available.");

    public IReadOnlyList<PowerScheme> Schemes() => [];
    public Guid ActiveScheme() => Guid.Empty;
    public (uint Ac, uint Dc)? Read(Guid scheme, Guid subgroup, Guid setting) => null;
    public void Write(Guid scheme, Guid subgroup, Guid setting, uint ac, uint dc) => throw Unavailable();
    public PowerValueRange? Range(Guid subgroup, Guid setting) => null;
    public bool? IsHidden(Guid subgroup, Guid setting) => null;
    public void SetHidden(Guid subgroup, Guid setting, bool hidden) => throw Unavailable();
    public Guid Duplicate(Guid source, string newName) => throw Unavailable();
    public void Rename(Guid scheme, string name) => throw Unavailable();
    public void Delete(Guid scheme) => throw Unavailable();
    public void Activate(Guid scheme) => throw Unavailable();
}
