using ApexRig.Core.Catalog;
using ApexRig.Core.Nvidia;

namespace ApexRig.Catalog.Tests;

public class NvidiaSettingHelpTests
{
    private static readonly IReadOnlyDictionary<uint, string> Help = NvidiaSettingHelp.LoadEmbedded();

    [Fact]
    public void Loads_entries()
    {
        Help.Count.ShouldBeGreaterThanOrEqualTo(40);
        Help.Values.ShouldAllBe(s => !string.IsNullOrWhiteSpace(s) && s.Length <= 300);
        // Every help entry describes a setting the app knows by id.
        Help.Keys.Where(id => NvidiaSettingNames.Find(id) is null).Select(id => $"0x{id:X8}").ShouldBeEmpty();

        var parsed = NvidiaSettingHelp.LoadFromYaml("h.yaml", """
            - id: 0x00000001
              summary: 'First.'
            - id: 0x0000000A
              summary: >
                Second line,
                folded.
            """);
        parsed.Count.ShouldBe(2);
        parsed[1u].ShouldBe("First.");
        parsed[0xAu].ShouldBe("Second line, folded.");
    }

    [Fact]
    public void Unknown_key_rejected_with_line() =>
        Should.Throw<CatalogLoadException>(() => NvidiaSettingHelp.LoadFromYaml("h.yaml", """
            - id: 0x00000001
              summary: 'A'
              colour: red
            """)).Message.ShouldContain("h.yaml line 3");

    [Fact]
    public void Duplicate_id_rejected() =>
        Should.Throw<CatalogLoadException>(() => NvidiaSettingHelp.LoadFromYaml("h.yaml", """
            - id: 0x00000001
              summary: 'A'
            - id: 0x00000001
              summary: 'B'
            """)).Message.ShouldContain("duplicate");

    [Fact]
    public void Summary_too_long_rejected()
    {
        NvidiaSettingHelp.LoadFromYaml("h.yaml", $"""
            - id: 0x00000001
              summary: '{new string('a', 300)}'
            """)[1u].Length.ShouldBe(300);
        var msg = Should.Throw<CatalogLoadException>(() => NvidiaSettingHelp.LoadFromYaml("h.yaml", $"""
            - id: 0x00000001
              summary: 'ok'
            - id: 0x00000002
              summary: '{new string('a', 301)}'
            """)).Message;
        msg.ShouldContain("h.yaml line 3");
        msg.ShouldContain("300");
    }

    [Fact]
    public void Every_curated_setting_has_concept_help() =>
        NvidiaCurated.LoadEmbedded().Where(c => !Help.ContainsKey(c.Id)).Select(c => c.Key).ShouldBeEmpty();

    [Fact]
    public void Every_curated_and_named_setting_has_text()
    {
        var curated = NvidiaCurated.LoadEmbedded().ToDictionary(c => c.Id);
        var ids = NvidiaSettingNames.LoadEmbedded().Select(n => n.Id).Concat(curated.Keys).Distinct().ToList();
        ids.Count.ShouldBeGreaterThanOrEqualTo(150);
        ids.Where(id => string.IsNullOrWhiteSpace(NvidiaSettingHelp.Summary(id, curated.GetValueOrDefault(id)?.Description)))
            .Select(id => $"0x{id:X8}").ShouldBeEmpty();
    }

    [Fact]
    public void Undocumented_falls_back_to_shared_line()
    {
        NvidiaSettingHelp.Undocumented.ShouldBe(
            "Internal NVIDIA setting with no public description; leave it unless a guide you trust says otherwise.");
        NvidiaSettingHelp.Summary(0xDEADBEEF, null).ShouldBe(NvidiaSettingHelp.Undocumented);
        NvidiaSettingHelp.Summary(0xDEADBEEF, "  ").ShouldBe(NvidiaSettingHelp.Undocumented);
        NvidiaSettingHelp.Summary(0xDEADBEEF, "Curated text.").ShouldBe("Curated text.");
        // A help entry wins over the curated description.
        var (id, text) = Help.First();
        NvidiaSettingHelp.Summary(id, "Curated text.").ShouldBe(text);
    }
}
