using ApexRig.Core.Catalog;

namespace ApexRig.Catalog.Tests;

/// <summary>Quality gates for the real, embedded catalog. A failure here blocks a release.</summary>
public class CatalogContentTests
{
    /// <summary>Raised by each content task: 22 (T15) → 42 (T16) → 62 (T17) → 80 (T18).</summary>
    private const int MinimumEntries = 80;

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

    /// <summary>
    /// Fixed-length quanta (bits 2-3 = 10) give foreground and background threads the same time slice, so a
    /// value with them can never "favor the foreground app" as such a tweak would claim (final review I6).
    /// </summary>
    [Fact]
    public void No_tweak_sets_fixed_length_quanta_for_Win32PrioritySeparation()
    {
        var offending = Catalog.Tweaks.SelectMany(t => t.Actions.OfType<RegistrySetAction>().Select(a => (t.Id, a)))
            .Where(x => x.a.Name.Equals("Win32PrioritySeparation", StringComparison.OrdinalIgnoreCase)
                        && x.a.Value.Data is uint v && ((v >> 2) & 0b11) == 0b10)
            .Select(x => x.Id).ToList();
        offending.ShouldBeEmpty();
    }

    /// <summary>
    /// Values guarded by Windows' User Choice Protection Driver (UCPD): writes are denied even for elevated
    /// administrators, so a tweak using them can never apply (found by the VM catalog round-trip).
    /// </summary>
    private static readonly (string Path, string Name)[] UcpdProtected =
    [
        (@"SOFTWARE\Policies\Microsoft\Dsh", "AllowNewsAndInterests"),
        (@"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "TaskbarDa"),
    ];

    [Fact]
    public void No_tweak_writes_values_protected_by_UCPD()
    {
        var offending = Catalog.Tweaks.SelectMany(t => t.Actions.OfType<RegistrySetAction>().Select(a => (t.Id, a)))
            .Where(x => UcpdProtected.Any(p => p.Path.Equals(x.a.Path, StringComparison.OrdinalIgnoreCase)
                                               && p.Name.Equals(x.a.Name, StringComparison.OrdinalIgnoreCase)))
            .Select(x => x.Id).ToList();
        offending.ShouldBeEmpty();
    }

    [Fact]
    public void Static_power_ids_never_look_like_dynamic() =>
        Catalog.Tweaks.Where(t => t.Id.StartsWith("power.", StringComparison.Ordinal))
            .Where(t => System.Text.RegularExpressions.Regex.IsMatch(t.Id.Split('.')[1], "^[0-9a-f]{8}$"))
            .Select(t => t.Id).ShouldBeEmpty();

    [Fact]
    public void Power_category_has_three_active_plan_tweaks()
    {
        var power = Catalog.Tweaks.Where(t => t.Category == "Power").ToList();
        power.Select(t => t.Id).ShouldBe(["power.usb-selective-suspend.disable", "power.pcie-aspm.off", "power.disk-idle.never"], ignoreOrder: true);
        power.SelectMany(t => t.Actions).ShouldAllBe(a => a is PowerSettingAction && ((PowerSettingAction)a).Scheme == null);

        var aspm = power.Single(t => t.Id == "power.pcie-aspm.off");
        aspm.Tier.ShouldBe(Tier.Advanced);
        aspm.Warnings.ShouldContain(w => w.When == KnownConditions.IsLaptop);
        aspm.Actions.Single().ShouldBe(new PowerSettingAction(null, Guid.Parse("501a4d13-42af-4429-9fd1-a8218c268e20"),
            Guid.Parse("ee12f906-d277-404b-b6da-e5fa1a576df5"), 0, 0, 1, 2));

        var disk = (PowerSettingAction)power.Single(t => t.Id == "power.disk-idle.never").Actions.Single();
        (disk.Ac, disk.Dc, disk.DefaultAc, disk.DefaultDc).ShouldBe((0u, 0u, 1200u, 600u));
        power.Single(t => t.Id == "power.disk-idle.never").Tier.ShouldBe(Tier.Safe);

        var usb = (PowerSettingAction)power.Single(t => t.Id == "power.usb-selective-suspend.disable").Actions.Single();
        (usb.Ac, usb.Dc, usb.DefaultAc, usb.DefaultDc).ShouldBe((0u, 0u, 1u, 1u));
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
        
        ["Notifications"] = "notify",
        ["Edge"] = "edge",
        ["Power"] = "power",
    };
}
