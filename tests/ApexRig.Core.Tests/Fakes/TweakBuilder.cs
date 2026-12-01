using ApexRig.Core.Catalog;

namespace ApexRig.Core.Tests.Fakes;

/// <summary>Fluent builder for TweakDefinition in tests. Defaults form a valid Safe registry tweak.</summary>
public sealed class TweakBuilder
{
    private TweakDefinition _t;

    private TweakBuilder(string id, Tier tier)
    {
        _t = new TweakDefinition(
            id, $"Title {id}", "Cat", null, [], tier, Evidence.Cosmetic, Reversibility.Exact, RestartKind.None,
            "desc", "impl", [], [], [], [],
            new AppliesTo(AppliesTo.DefaultMinBuild, null, null, []),
            tier == Tier.Critical ? "recover" : null, [],
            [Reg(id)]);
    }

    public static TweakBuilder Safe(string id) => new(id, Tier.Safe);
    public static TweakBuilder Advanced(string id) => new(id, Tier.Advanced);
    public static TweakBuilder Critical(string id) => new(id, Tier.Critical);

    /// <summary>A machine-hive DWORD set to 1, default absent, keyed on the given name.</summary>
    public static RegistrySetAction Reg(string name, RegHive hive = RegHive.Machine) =>
        new(hive, @"SOFTWARE\ApexRigTest", name, new RegistryValue(RegKind.DWord, 1u), null);

    public TweakBuilder With(Func<TweakDefinition, TweakDefinition> f) { _t = f(_t); return this; }
    public TweakBuilder WithActions(params TweakAction[] a) => With(t => t with { Actions = a });
    public TweakBuilder DependsOn(params string[] ids) => With(t => t with { DependsOn = ids });
    public TweakBuilder ConflictsWith(params string[] ids) => With(t => t with { ConflictsWith = ids });
    public TweakBuilder Restart(RestartKind r) => With(t => t with { Restart = r });
    public TweakBuilder Warn(string when, Severity s = Severity.High) =>
        With(t => t with { Warnings = [.. t.Warnings, new LiveWarning(when, s, $"warn {when}")] });
    public TweakBuilder Breaks(string feature) =>
        With(t => t with { Breaks = [.. t.Breaks, new BreakItem(feature, $"{feature} stops")] });
    public TweakBuilder Applies(AppliesTo a) => With(t => t with { AppliesTo = a });

    public TweakDefinition Build() => _t;

    public static TweakCatalog Catalog(params TweakBuilder[] b) => new(b.Select(x => x.Build()).ToList());
}
