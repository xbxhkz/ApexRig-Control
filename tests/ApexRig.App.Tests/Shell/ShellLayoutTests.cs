using ApexRig.App.Pages;
using ApexRig.App.Shell;

namespace ApexRig.App.Tests.Shell;

public class ShellLayoutTests
{
    [Fact]
    public void Nav_order_matches_spec()
    {
        ShellNavigation.Main.Select(n => n.Label).ShouldBe(["Dashboard", "Tweaks", "Presets", "Impact", "Power", "Interrupts", "NVIDIA", "AMD", "History & Restore"]);
        ShellNavigation.Footer.Select(n => n.Label).ShouldBe(["Settings"]);
    }

    [Fact]
    public void Nvidia_hidden_when_unavailable()
    {
        ShellNavigation.MainFor(nvidiaAvailable: false, amdAvailable: false).Select(n => n.Label)
            .ShouldBe(["Dashboard", "Tweaks", "Presets", "Impact", "Power", "Interrupts", "History & Restore"]);
        ShellNavigation.MainFor(nvidiaAvailable: true, amdAvailable: false).Single(n => n.Label == "NVIDIA").PageType.ShouldBe(typeof(NvidiaPage));
    }

    [Fact]
    public void Nav_hides_amd_without_amd()
    {
        ShellNavigation.MainFor(nvidiaAvailable: true, amdAvailable: false).ShouldNotContain(n => n.Label == "AMD");
        ShellNavigation.MainFor(nvidiaAvailable: false, amdAvailable: true).Single(n => n.Label == "AMD").PageType.ShouldBe(typeof(AmdPage));
    }

    [Fact]
    public void Nav_shows_both_on_hybrid_laptop()
    {
        var labels = ShellNavigation.MainFor(nvidiaAvailable: true, amdAvailable: true).Select(n => n.Label).ToList();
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
}
