using ApexRig.Core.Catalog;

namespace ApexRig.Catalog.Tests;

/// <summary>Quality gates for the real, embedded catalog. A failure here blocks a release.</summary>
public class CatalogContentTests
{
    /// <summary>Raised by each content task: 22 (T15) → 42 (T16) → 62 (T17) → 80 (T18).</summary>
    private const int MinimumEntries = 22;

    private static readonly TweakCatalog Catalog = CatalogLoader.LoadEmbedded();

    public static TheoryData<string> Ids() => [.. Catalog.Tweaks.Select(t => t.Id)];

    [Fact]
    public void Catalog_passes_validator() =>
        CatalogValidator.Validate(Catalog, KnownConditions.All)
            .Select(e => $"{e.TweakId} [{e.Rule}] {e.Message}").ShouldBeEmpty();

    [Fact]
    public void Catalog_meets_running_size_target() => Catalog.Tweaks.Count.ShouldBeGreaterThanOrEqualTo(MinimumEntries);

    [Theory]
    [MemberData(nameof(Ids))]
    public void Risky_tweaks_list_what_they_break(string id)
    {
        var t = Catalog.Find(id)!;
        if (t.Tier != Tier.Safe) t.Breaks.ShouldNotBeEmpty($"{id} is {t.Tier} but lists nothing it breaks");
    }

    [Theory]
    [MemberData(nameof(Ids))]
    public void Descriptions_are_substantive(string id)
    {
        var t = Catalog.Find(id)!;
        t.Description.Length.ShouldBeGreaterThanOrEqualTo(40, $"{id} description is too short to be useful");
        t.Implications.Length.ShouldBeGreaterThanOrEqualTo(30, $"{id} implications are too short to be useful");
    }

    [Theory]
    [MemberData(nameof(Ids))]
    public void Registry_paths_are_relative_to_hive(string id)
    {
        foreach (var a in Catalog.Find(id)!.Actions)
        {
            var path = a switch { RegistrySetAction r => r.Path, RegistryDeleteAction r => r.Path, _ => null };
            if (path is null) continue;
            path.ShouldNotStartWith("HK", Case.Insensitive);
            path.ShouldNotStartWith("\\");
            path.ShouldNotContain("/");
        }
    }

    [Theory]
    [MemberData(nameof(Ids))]
    public void Scheduled_task_paths_are_absolute(string id)
    {
        foreach (var a in Catalog.Find(id)!.Actions.OfType<ScheduledTaskAction>())
            a.TaskPath.ShouldStartWith("\\");
    }

    [Theory]
    [MemberData(nameof(Ids))]
    public void Id_prefix_matches_category(string id)
    {
        var t = Catalog.Find(id)!;
        var prefix = id.Split('.')[0];
        CategoryPrefixes.ShouldContainKey(t.Category);
        CategoryPrefixes[t.Category].ShouldBe(prefix, $"{id} is in category '{t.Category}'");
    }

    private static readonly Dictionary<string, string> CategoryPrefixes = new()
    {
        ["Privacy & Telemetry"] = "privacy",
        ["AI Features"] = "ai",
        ["Performance & Gaming"] = "perf",
        ["GPU & Display"] = "gpu",
        ["Input"] = "input",
        ["Services"] = "services",
        ["Scheduled Tasks"] = "tasks",
        ["Network"] = "network",
        ["Windows Update"] = "update",
        ["Visual Effects & Desktop"] = "visual",
        ["Taskbar & Start"] = "taskbar",
        ["File Explorer"] = "explorer",
        ["Context Menu"] = "context",
        ["Notifications"] = "notify",
        ["Edge"] = "edge",
    };
}
