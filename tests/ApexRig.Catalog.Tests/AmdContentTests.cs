using ApexRig.Core.Amd;
using ApexRig.Core.Platform;

namespace ApexRig.Catalog.Tests;

public class AmdContentTests
{
    [Fact]
    public void Every_feature_has_one_curated_entry() =>
        AmdCatalog.LoadCurated().Select(c => c.Feature).ShouldBe(Enum.GetValues<AmdFeature>(), ignoreOrder: true);

    [Fact]
    public void Recommended_and_labels_use_known_fields()
    {
        foreach (var c in AmdCatalog.LoadCurated())
        {
            var fields = AmdFeatures.Fields(c.Feature);
            (c.Recommended?.Keys ?? []).ShouldAllBe(k => fields.Contains(k));
            c.ValueLabels.Keys.ShouldAllBe(k => fields.Contains(k));
        }
    }

    [Fact]
    public void Profile_properties_load_and_are_unique()
    {
        var p = AmdCatalog.LoadProfileProperties();
        p.Select(x => (x.Feature, x.Field)).Distinct().Count().ShouldBe(p.Count);
    }

    [Fact]
    public void Umd_names_unique() =>
        AmdCatalog.LoadUmdNames().Select(n => n.Name.ToLowerInvariant()).Distinct().Count().ShouldBe(AmdCatalog.LoadUmdNames().Count);
}
