using ApexRig.Core.Catalog;

namespace ApexRig.Core.Tests.Catalog;

public class CatalogLoaderTests
{
    private static string Fixture(string name) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));

    private static TweakCatalog Load(string yaml, string file = "test.yaml") =>
        CatalogLoader.LoadFromYaml([(file, yaml)]);

    private const string TaskAction = @"scheduledTask: { path: '\X\Y', enabled: false, default: true }";

    private static string Minimal(string action = TaskAction) => $"""
        - id: a.b
          title: T
          category: C
          tier: safe
          evidence: cosmetic
          reversibility: exact
          restart: none
          description: d
          implications: i
          actions:
            - {action}
        """;

    [Fact]
    public void Loads_sample_entry_with_all_fields()
    {
        var c = Load(Fixture("sample.yaml"), "sample.yaml");
        var t = c.Find("services.wlan-autoconfig.disable")!;
        t.Tier.ShouldBe(Tier.Advanced);
        t.Restart.ShouldBe(RestartKind.Reboot);
        t.Breaks.Count.ShouldBe(2);
        t.Warnings[0].When.ShouldBe("network.activeIsWifi");
        t.Warnings[0].Severity.ShouldBe(Severity.High);
        t.AppliesTo.MinBuild.ShouldBe(26100);
        t.AppliesTo.Requires.ShouldBe(["hardware.hasWifiAdapter"]);
        t.Actions[0].ShouldBe(new ServiceStartAction("WlanSvc", ServiceStart.Disabled, ServiceStart.Automatic, false));

        var r = (RegistrySetAction)c.Find("privacy.advertising-id.disable")!.Actions[0];
        r.Hive.ShouldBe(RegHive.User);
        r.Path.ShouldBe(@"Software\Microsoft\Windows\CurrentVersion\AdvertisingInfo");
        r.Value.ShouldBe(new RegistryValue(RegKind.DWord, 0u));
        r.WindowsDefault.ShouldBeNull();
    }

    [Fact]
    public void MinBuild_defaults_to_26100_when_omitted()
    {
        Load(Minimal()).Find("a.b")!.AppliesTo.MinBuild.ShouldBe(26100);
    }

    [Fact]
    public void Scheduled_task_action_parses()
    {
        Load(Minimal()).Find("a.b")!.Actions[0].ShouldBe(new ScheduledTaskAction(@"\X\Y", false, true));
    }

    [Fact]
    public void Unknown_action_key_throws_with_file_and_line()
    {
        var ex = Should.Throw<CatalogLoadException>(() => Load(Minimal("foo.bar: {}"), "bad.yaml"));
        ex.Message.ShouldContain("bad.yaml");
        ex.Message.ShouldContain("line");
        ex.Message.ShouldContain("foo.bar");
    }

    [Fact]
    public void Duplicate_id_across_files_throws()
    {
        var ex = Should.Throw<CatalogLoadException>(() =>
            CatalogLoader.LoadFromYaml([("one.yaml", Minimal()), ("two.yaml", Minimal())]));
        ex.Message.ShouldContain("a.b");
        ex.Message.ShouldContain("two.yaml");
    }

    [Theory]
    [InlineData("string", "'x'")]
    [InlineData("expandString", "'%WINDIR%'")]
    [InlineData("dword", "7")]
    [InlineData("qword", "7")]
    [InlineData("binary", "'01ff'")]
    [InlineData("multiString", "[a, b]")]
    public void RegistryValue_parses_all_kinds(string type, string value)
    {
        var yaml = Minimal($@"registry.set: {{ hive: machine, path: 'SOFTWARE\X', name: N, type: {type}, value: {value}, default: absent }}");
        var v = ((RegistrySetAction)Load(yaml).Find("a.b")!.Actions[0]).Value;
        RegistryValue expected = type switch
        {
            "string" => new(RegKind.String, "x"),
            "expandString" => new(RegKind.ExpandString, "%WINDIR%"),
            "dword" => new(RegKind.DWord, 7u),
            "qword" => new(RegKind.QWord, 7ul),
            "binary" => new(RegKind.Binary, new byte[] { 1, 255 }),
            _ => new(RegKind.MultiString, new[] { "a", "b" }),
        };
        v.ShouldBe(expected);
    }

    [Fact]
    public void Registry_default_mapping_parses_value()
    {
        var yaml = Minimal(@"registry.set: { hive: machine, path: 'SOFTWARE\X', name: N, type: dword, value: 0, default: { type: dword, value: 1 } }");
        ((RegistrySetAction)Load(yaml).Find("a.b")!.Actions[0]).WindowsDefault
            .ShouldBe(new RegistryValue(RegKind.DWord, 1u));
    }

    [Fact]
    public void Registry_delete_parses()
    {
        var yaml = Minimal(@"registry.delete: { hive: user, path: 'Software\X', name: N, default: { type: string, value: 'v' } }");
        Load(yaml).Find("a.b")!.Actions[0].ShouldBe(
            new RegistryDeleteAction(RegHive.User, @"Software\X", "N", new RegistryValue(RegKind.String, "v")));
    }
}
