using ApexRig.Core.Catalog;
using ApexRig.Core.Cpu;

namespace ApexRig.Catalog.Tests;

public class CpuReferenceTests
{
    [Fact]
    public void Embedded_reference_loads()
    {
        var r = CpuReferences.LoadEmbedded();
        r.VminFixMicrocode.ShouldBe(0x12Fu);
        r.AmdDualCcdX3d.ShouldContain("9950X3D");
        r.AmdDualCcdX3d.ShouldNotContain("9800X3D");
    }

    [Fact]
    public void Unknown_key_is_rejected_with_line()
    {
        var ex = Should.Throw<CatalogLoadException>(() =>
            CpuReferences.LoadFromYaml("cpu-reference.yaml", "vminFixMicrocode: 0x12F\namdDualCcdX3d: [7950X3D]\nbogus: 1\n"));
        ex.Message.ShouldContain("line 3");
        ex.Message.ShouldContain("bogus");
    }

    [Fact]
    public void Missing_key_is_rejected() =>
        Should.Throw<CatalogLoadException>(() => CpuReferences.LoadFromYaml("cpu-reference.yaml", "amdDualCcdX3d: [7950X3D]\n"))
            .Message.ShouldContain("vminFixMicrocode");
}
