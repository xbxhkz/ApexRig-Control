using ApexRig.Core.Catalog;
using ApexRig.Core.Dynamic;

namespace ApexRig.Core.Tests.Dynamic;

public class PowerSettingsReferenceTests
{
    private const string Valid = """
        - key: usb
          title: USB selective suspend
          subgroup: 2a737441-1930-4402-8d77-b2bebba308a3
          setting: 48e6b7a6-50f5-4782-a5d4-53bb8f07e226
          kind: choice
          tier: safe
          description: d
          implications: i
          choices:
            - { value: 0, label: Disabled }
            - { value: 1, label: Enabled }
          recommended: { ac: 0, dc: 1 }
        """;

    [Fact]
    public void Parses_a_choice_entry()
    {
        var r = PowerSettingsReference.LoadFromYaml("t.yaml", Valid).Single();
        r.Kind.ShouldBe(PowerValueKind.Choice);
        r.Tier.ShouldBe(Tier.Safe);
        r.Choices.ShouldBe([(0u, "Disabled"), (1u, "Enabled")]);
        (r.ApexRecommendedAc, r.ApexRecommendedDc).ShouldBe((0u, 1u));
        r.HiddenByDefault.ShouldBeFalse();
        r.Breaks.ShouldBeEmpty();
    }

    [Fact]
    public void Unknown_yaml_key_rejected_with_line()
    {
        var ex = Should.Throw<CatalogLoadException>(() =>
            PowerSettingsReference.LoadFromYaml("t.yaml", Valid + "\n  colour: red\n"));
        ex.Message.ShouldContain("t.yaml line 13");
        ex.Message.ShouldContain("colour");
    }

    [Fact]
    public void Bad_guid_rejected() =>
        Should.Throw<CatalogLoadException>(() =>
            PowerSettingsReference.LoadFromYaml("t.yaml", Valid.Replace("48e6b7a6-50f5-4782-a5d4-53bb8f07e226", "nope")))
            .Message.ShouldContain("GUID");
}
