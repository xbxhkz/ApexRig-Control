using ApexRig.Core.Catalog;
using ApexRig.Core.Dynamic;
using ApexRig.Core.Tests.Fakes;

namespace ApexRig.Core.Tests.Dynamic;

public class PowerReferenceFilterTests
{
    private static PowerSettingRef Ref(string key, params string[] requires) =>
        new(key, key, Guid.NewGuid(), Guid.NewGuid(), PowerValueKind.Percent, "d", "i", [], Tier.Advanced, [], null, null, false)
            { Requires = requires };

    [Fact]
    public void Hybrid_settings_hidden_without_hybrid_cpu()
    {
        var refs = new[] { Ref("always"), Ref("hybrid", KnownConditions.CpuIntelHybrid) };
        var conditions = new FakeConditions();
        PowerSettingsReference.For(refs, conditions).Select(r => r.Key).ShouldBe(["always"]);
        conditions.Set(KnownConditions.CpuIntelHybrid, true);
        PowerSettingsReference.For(refs, conditions).Select(r => r.Key).ShouldBe(["always", "hybrid"]);
    }
}
