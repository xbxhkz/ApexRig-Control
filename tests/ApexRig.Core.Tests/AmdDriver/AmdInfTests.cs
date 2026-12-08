using ApexRig.Core.AmdDriver;

namespace ApexRig.Core.Tests.AmdDriver;

public sealed class AmdInfTests
{
    private const string Inf = """
        [Version]
        Signature   = "$Windows NT$"
        Class       = Display
        DriverVer   = 11/03/2025, 32.0.22029.1019

        [Manufacturer]
        %ATI% = ATI.Mfg, NTamd64.10.0...16299

        [ATI.Mfg.NTamd64.10.0...16299]
        "AMD Radeon RX 7900 XTX" = ati2mtag_Navi31, PCI\VEN_1002&DEV_744C&SUBSYS_0E3B1002&REV_C8
        "AMD Radeon RX 7600" = ati2mtag_Navi33, pci\ven_1002&dev_7480
        ;"AMD Radeon Old" = ati2mtag_Old, PCI\VEN_1002&DEV_6798

        [ATI.Mfg.NTamd64.10.0.1]
        "AMD Radeon RX 9070 XT" = ati2mtag_Navi48, PCI\VEN_1002&DEV_7550 ; Navi 48
        """;

    [Fact]
    public void Ids_from_model_sections()
    {
        var ids = AmdInf.SupportedIds(Inf);
        ids.ShouldBe([@"PCI\VEN_1002&DEV_744C", @"PCI\VEN_1002&DEV_7480", @"PCI\VEN_1002&DEV_7550"], ignoreOrder: true);
    }

    [Fact]
    public void Commented_line_is_ignored() => AmdInf.SupportedIds(Inf).ShouldNotContain(@"PCI\VEN_1002&DEV_6798");

    [Fact]
    public void No_ids_is_empty() => AmdInf.SupportedIds("[Version]\nDriverVer = 01/01/2025,1.2.3.4\n").ShouldBeEmpty();

    [Fact]
    public void Supports_is_case_insensitive()
    {
        var ids = AmdInf.SupportedIds(Inf);
        AmdInf.Supports(ids, @"pci\ven_1002&dev_7550").ShouldBeTrue();
        AmdInf.Supports(ids, @"PCI\VEN_1002&DEV_164E").ShouldBeFalse();
    }

    [Fact]
    public void Driver_ver_parsed() => AmdInf.DriverVer(Inf).ShouldBe(new Version(32, 0, 22029, 1019));

    [Fact]
    public void Driver_ver_missing_is_null() => AmdInf.DriverVer("[Version]\nClass = Display\n").ShouldBeNull();

    [Theory]
    [InlineData("32.0.21013.1000", DriverComparison.Newer)]
    [InlineData("32.0.22029.1019", DriverComparison.Same)]
    [InlineData("32.0.23000.1",    DriverComparison.Older)]
    [InlineData(null,              DriverComparison.Unknown)]
    [InlineData("not a version",   DriverComparison.Unknown)]
    public void Compare_package_with_installed(string? installed, DriverComparison expected) =>
        AmdInf.Compare(new Version(32, 0, 22029, 1019), installed).ShouldBe(expected);

    [Fact]
    public void Compare_without_package_version_is_unknown() => AmdInf.Compare(null, "32.0.1.1").ShouldBe(DriverComparison.Unknown);

    [Fact]
    public void Wrong_card_message_is_exact() =>
        AmdInf.WrongCard.ShouldBe("This driver doesn't support your card — AMD publishes a separate driver for it. Download it from AMD and use 'Use a file I downloaded'.");
}
