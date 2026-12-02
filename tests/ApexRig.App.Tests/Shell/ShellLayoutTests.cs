using ApexRig.App.Pages;
using ApexRig.App.Shell;

namespace ApexRig.App.Tests.Shell;

public class ShellLayoutTests
{
    [Fact]
    public void Nav_order_matches_spec()
    {
        ShellNavigation.Main.Select(n => n.Label).ShouldBe(["Dashboard", "Tweaks", "Presets", "Impact", "Power", "Interrupts", "NVIDIA", "History & Restore"]);
        ShellNavigation.Footer.Select(n => n.Label).ShouldBe(["Settings"]);
    }

    [Fact]
    public void Nvidia_hidden_when_unavailable()
    {
        ShellNavigation.MainFor(nvidiaAvailable: false).Select(n => n.Label)
            .ShouldBe(["Dashboard", "Tweaks", "Presets", "Impact", "Power", "Interrupts", "History & Restore"]);
        ShellNavigation.MainFor(nvidiaAvailable: true).Single(n => n.Label == "NVIDIA").PageType.ShouldBe(typeof(NvidiaPage));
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
