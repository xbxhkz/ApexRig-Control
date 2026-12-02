using ApexRig.Core.Catalog;
using ApexRig.Core.Dynamic;
using ApexRig.Core.Platform;

namespace ApexRig.Catalog.Tests;

public class MsiReferenceTests
{
    private static readonly IReadOnlyList<MsiClassRef> Refs = MsiReference.LoadEmbedded();
    private static PciDevice Dev(int? classCode) =>
        new(@"PCI\VEN_1234&DEV_0001\1", "Device", Guid.Empty, classCode, InterruptSupport.Msi, 1, null);

    [Fact]
    public void Loads_the_eight_classes()
    {
        Refs.Select(r => r.Key).ShouldBe(["gpu", "nvme", "ahci", "storage-other", "network", "usb-xhci", "audio", "other"], ignoreOrder: true);
    }

    [Fact]
    public void Storage_classes_are_critical_with_recovery()
    {
        var storage = Refs.Where(r => r.PciBaseClass == 0x01).ToList();
        storage.Select(r => r.Key).ShouldBe(["nvme", "ahci", "storage-other"], ignoreOrder: true);
        storage.ShouldAllBe(r => r.Tier == Tier.Critical);
        Refs.Where(r => r.Tier == Tier.Critical).ShouldAllBe(r => r.Recovery != null && r.Recovery.Contains("Safe Mode"));
        Refs.Where(r => r.Tier != Tier.Critical).Select(r => r.Key).ShouldBe(["gpu", "network", "usb-xhci", "audio", "other"], ignoreOrder: true);
    }

    [Fact]
    public void Classify_picks_most_specific()
    {
        MsiReference.Classify(Dev(0x0108)).Key.ShouldBe("nvme");
        MsiReference.Classify(Dev(0x0106)).Key.ShouldBe("ahci");
        MsiReference.Classify(Dev(0x0104)).Key.ShouldBe("storage-other");
        MsiReference.Classify(Dev(0x0300)).Key.ShouldBe("gpu");
        MsiReference.Classify(Dev(0x0302)).Key.ShouldBe("gpu");
        MsiReference.Classify(Dev(0x0C03)).Key.ShouldBe("usb-xhci");
        MsiReference.Classify(Dev(0x0403)).Key.ShouldBe("audio");
        MsiReference.Classify(Dev(0x0200)).Key.ShouldBe("network");
    }

    [Fact]
    public void Unknown_class_falls_back_to_other()
    {
        MsiReference.Classify(Dev(0x0C05)).Key.ShouldBe("other");
        MsiReference.Classify(Dev(null)).Key.ShouldBe("other");
        var other = Refs.Single(r => r.Key == "other");
        other.Benefit.ShouldBe(MsiBenefit.Unknown);
        other.PciBaseClass.ShouldBeNull();
    }

    [Fact]
    public void All_entries_have_notes() =>
        Refs.Where(r => string.IsNullOrWhiteSpace(r.Notes) || string.IsNullOrWhiteSpace(r.Title) || string.IsNullOrWhiteSpace(r.UsualDefault))
            .Select(r => r.Key).ShouldBeEmpty();

    [Fact]
    public void Unknown_yaml_key_rejected_with_line() =>
        Should.Throw<CatalogLoadException>(() => MsiReference.LoadFromYaml("m.yaml", """
            - key: x
              title: X
              benefit: low
              usualDefault: MSI
              tier: advanced
              notes: n
              bogus: 1
            """)).Message.ShouldContain("m.yaml line 7");
}
