using ApexRig.App.Pages;
using ApexRig.App.Shell;
using ApexRig.Core.Platform;

namespace ApexRig.App.Tests.Shell;

public class ShellLayoutTests
{
    [Fact]
    public void Nav_order_matches_spec()
    {
        ShellNavigation.Main.Select(n => n.Label).ShouldBe(["Dashboard", "Tweaks", "Presets", "Impact", "Power", "Interrupts", "NVIDIA", "AMD", "Intel", "History & Restore"]);
        ShellNavigation.Footer.Select(n => n.Label).ShouldBe(["Settings"]);
    }

    [Fact]
    public void Nvidia_hidden_when_unavailable()
    {
        ShellNavigation.MainFor(nvidiaAvailable: false, amdAvailable: false, intelAvailable: false).Select(n => n.Label)
            .ShouldBe(["Dashboard", "Tweaks", "Presets", "Impact", "Power", "Interrupts", "History & Restore"]);
        ShellNavigation.MainFor(nvidiaAvailable: true, amdAvailable: false, intelAvailable: false).Single(n => n.Label == "NVIDIA").PageType.ShouldBe(typeof(NvidiaPage));
    }

    [Fact]
    public void Nav_hides_amd_without_amd()
    {
        ShellNavigation.MainFor(nvidiaAvailable: true, amdAvailable: false, intelAvailable: false).ShouldNotContain(n => n.Label == "AMD");
        ShellNavigation.MainFor(nvidiaAvailable: false, amdAvailable: true, intelAvailable: false).Single(n => n.Label == "AMD").PageType.ShouldBe(typeof(AmdPage));
    }

    [Fact]
    public void Nav_shows_both_on_hybrid_laptop()
    {
        var labels = ShellNavigation.MainFor(nvidiaAvailable: true, amdAvailable: true, intelAvailable: false).Select(n => n.Label).ToList();
        labels.ShouldContain("NVIDIA");
        labels.ShouldContain("AMD");
        labels.IndexOf("AMD").ShouldBe(labels.IndexOf("NVIDIA") + 1);
    }

    [Fact]
    public void Nav_items_point_at_their_pages()
    {
        ShellNavigation.Main.Single(n => n.Label == "Presets").PageType.ShouldBe(typeof(PresetsPage));
        ShellNavigation.Main.Single(n => n.Label == "Impact").PageType.ShouldBe(typeof(ImpactPage));
    }

    [Theory]
    [InlineData(@"PC\alex", "Hello, alex")]
    [InlineData("alex@contoso.com", "Hello, alex")]
    [InlineData(null, "Hello")]
    public void Dashboard_greeting_uses_account_short_name(string? account, string expected) =>
        DashboardViewModel.GreetingFor(account).ShouldBe(expected);

    [Fact]
    public void Nav_hides_intel_on_hybrid_by_default()
    {
        // NVIDIA laptop with Intel integrated graphics: the Intel page stays hidden unless the Settings switch is on.
        var available = IntelVisibility.ShowPage(anyBackend: true, discrete: false,
            onlyIntel: IntelVisibility.OnlyIntel([@"PCI\VEN_8086&DEV_7D67", @"PCI\VEN_10DE&DEV_2C58"]), settingOn: false);
        ShellNavigation.MainFor(nvidiaAvailable: true, amdAvailable: false, intelAvailable: available).ShouldNotContain(n => n.Label == "Intel");
    }

    [Fact]
    public void Nav_shows_intel_for_arc()
    {
        var labels = ShellNavigation.MainFor(nvidiaAvailable: false, amdAvailable: false,
            intelAvailable: IntelVisibility.ShowPage(true, discrete: true, onlyIntel: false, settingOn: false)).Select(n => n.Label).ToList();
        labels.ShouldContain("Intel");
        ShellNavigation.MainFor(false, false, true).Single(n => n.Label == "Intel").PageType.ShouldBe(typeof(IntelPage));
    }
}
