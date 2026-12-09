using ApexRig.Core.IntelDriver;
using ApexRig.Windows.IntelDriver;

namespace ApexRig.Integration;

public sealed class IntelDriverPlatformTests
{
    [Theory]
    [InlineData("CN=Intel Corporation, O=Intel Corporation, L=Santa Clara, S=California, C=US", true)]
    [InlineData("CN=\"Intel Corporation\", O=\"Intel Corporation\", C=US", true)]
    [InlineData("CN=Intel Corporation, O=Intel Corporation Evil, C=US", false)]
    [InlineData("CN=Intel Corporation, O=Evil Corp, C=US", false)]
    [InlineData("O=Advanced Micro Devices, Inc., C=US", false)]
    public void Intel_subject(string subject, bool intel) => IntelSignature.IsIntelSubject(subject).ShouldBe(intel);

    [Fact]
    public void Signature_rejects_microsoft_file()
    {
        Gate.Vm();
        new IntelSignature().IsSignedByIntel(Path.Combine(Environment.SystemDirectory, "notepad.exe")).ShouldBeFalse();
    }

    [Fact]
    public void Catalog_must_be_a_cat_file()
    {
        Gate.Vm();
        new IntelSignature().IsDriverCatalogTrusted(Path.Combine(Environment.SystemDirectory, "notepad.exe")).ShouldBeFalse();
    }

    [Fact]
    public void Installed_intel_display_catalog_is_trusted_and_lists_this_gpu()
    {
        Gate.Intel();
        var gpu = new IntelGpuInfo().All().ShouldHaveSingleItem();   // test PC: one Intel GPU
        var store = Path.Combine(Environment.SystemDirectory, @"DriverStore\FileRepository");
        var folder = Directory.GetDirectories(store, "iigd_dch.inf_amd64_*").OrderByDescending(Directory.GetLastWriteTimeUtc)
            .First(d => IntelInf.SupportedIds(File.ReadAllText(Path.Combine(d, "iigd_dch.inf"))).Contains(gpu.HardwareId));
        var inf = File.ReadAllText(Path.Combine(folder, "iigd_dch.inf"));
        IntelDriverPipeline.IsDisplayInf(inf).ShouldBeTrue();
        new IntelSignature().IsDriverCatalogTrusted(Directory.GetFiles(folder, "*.cat").ShouldHaveSingleItem()).ShouldBeTrue();
        gpu.DriverVersion.ShouldNotBeNull();
    }
}
