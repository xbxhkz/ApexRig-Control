using ApexRig.Core.Catalog;
using ApexRig.Core.Platform;

namespace ApexRig.Core.Dynamic;

/// <summary>
/// Turns the power settings the user asked to change on the Power page into ordinary tweaks, so they go through
/// the same preview, restore point, journal and revert path as everything else.
/// </summary>
public sealed class PowerTweakSource(IPowerAccess power, IReadOnlyList<PowerSettingRef> reference) : IDynamicTweakSource
{
    public const string Category = "Power plan settings";
    public const string LaptopWarning = "You're on a laptop: this changes battery behaviour.";

    private sealed record Target(uint Ac, uint Dc, uint BaselineAc, uint BaselineDc);

    private readonly Dictionary<string, PowerSettingRef> _refs = reference.ToDictionary(r => r.Key, StringComparer.Ordinal);
    private readonly Dictionary<(Guid Scheme, string Key), Target> _requests = [];
    private readonly Lock _gate = new();

    public IReadOnlyList<PowerSettingRef> Reference => reference;

    public static string IdFor(Guid scheme, string key) => $"power.{scheme.ToString("N")[..8]}.{key}";

    /// <summary>Remembers the target for one setting on one plan, replacing any earlier request.</summary>
    /// <exception cref="ArgumentException">unknown key.</exception>
    /// <exception cref="ArgumentOutOfRangeException">value outside the setting's kind.</exception>
    /// <exception cref="InvalidOperationException">the plan doesn't have this setting.</exception>
    public void Request(Guid scheme, string key, uint ac, uint dc)
    {
        var r = _refs.GetValueOrDefault(key) ?? throw new ArgumentException($"unknown power setting '{key}'", nameof(key));
        CheckValue(r, ac, nameof(ac));
        CheckValue(r, dc, nameof(dc));
        lock (_gate)
        {
            // The baseline is the value before ApexRig first touched it; re-requests keep it.
            var (baseAc, baseDc) = _requests.TryGetValue((scheme, key), out var prev)
                ? (prev.BaselineAc, prev.BaselineDc)
                : power.Read(scheme, r.Subgroup, r.Setting) ?? throw new InvalidOperationException($"this plan has no '{r.Title}' setting");
            if (ac == baseAc && dc == baseDc) _requests.Remove((scheme, key));
            else _requests[(scheme, key)] = new Target(ac, dc, baseAc, baseDc);
        }
    }

    /// <summary>Requests ApexRig's suggested values for every setting that has one and that the plan has.</summary>
    public void RequestRecommended(Guid scheme)
    {
        foreach (var r in reference)
        {
            if (r.ApexRecommendedAc is not { } ac || r.ApexRecommendedDc is not { } dc) continue;
            if (power.Read(scheme, r.Subgroup, r.Setting) is null) continue;
            Request(scheme, r.Key, ac, dc);
        }
    }

    public void Forget(Guid scheme, string key)
    {
        lock (_gate) _requests.Remove((scheme, key));
    }

    public IReadOnlyList<TweakDefinition> Generate()
    {
        var names = power.Schemes().ToDictionary(s => s.Id, s => s.Name);
        List<KeyValuePair<(Guid Scheme, string Key), Target>> requests;
        lock (_gate) requests = _requests.ToList();

        return requests
            .Where(kv => names.ContainsKey(kv.Key.Scheme))
            .Select(kv => Build(kv.Key.Scheme, names[kv.Key.Scheme], _refs[kv.Key.Key], kv.Value))
            .ToList();
    }

    private static TweakDefinition Build(Guid scheme, string planName, PowerSettingRef r, Target t) => new(
        Id: IdFor(scheme, r.Key),
        Title: $"{planName}: {r.Title} → plugged in {ValueText(r, t.Ac)}, battery {ValueText(r, t.Dc)}",
        Category: Category, Subcategory: planName, Tags: ["power", r.Key],
        Tier: r.Tier, Evidence: Evidence.Reported, Reversibility: Reversibility.Exact, Restart: RestartKind.None,
        Description: r.Description, Implications: r.Implications, Breaks: r.Breaks,
        DependsOn: [], ConflictsWith: [], Affects: [],
        AppliesTo: new AppliesTo(AppliesTo.DefaultMinBuild, null, null, []), Recovery: null,
        Warnings: t.Dc != t.BaselineDc ? [new LiveWarning(KnownConditions.IsLaptop, Severity.Info, LaptopWarning)] : [],
        Actions: [new PowerSettingAction(scheme, r.Subgroup, r.Setting, t.Ac, t.Dc, t.BaselineAc, t.BaselineDc)]);

    public static string ValueText(PowerSettingRef r, uint v) => r.Kind switch
    {
        PowerValueKind.Percent => $"{v}%",
        PowerValueKind.Choice => r.Choices.FirstOrDefault(c => c.Value == v).Label ?? v.ToString(),
        _ when v == 0 => "Never",
        _ when v % 3600 == 0 => $"{v / 3600} h",
        _ when v % 60 == 0 => $"{v / 60} min",
        _ => $"{v} s",
    };

    private static void CheckValue(PowerSettingRef r, uint v, string name)
    {
        var ok = r.Kind switch
        {
            PowerValueKind.Percent => v <= 100,
            PowerValueKind.Choice => r.Choices.Any(c => c.Value == v),
            _ => true,
        };
        if (!ok) throw new ArgumentOutOfRangeException(name, v, $"{v} is not a valid value for '{r.Title}'");
    }
}
