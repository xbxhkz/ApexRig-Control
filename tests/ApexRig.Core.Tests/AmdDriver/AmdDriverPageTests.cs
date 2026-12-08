using ApexRig.Core.AmdDriver;

namespace ApexRig.Core.Tests.AmdDriver;

public sealed class AmdDriverPageTests
{
    // Shapes copied from AMD's Adrenalin download page: a full package, the minimal-setup stub, and an older full package.
    private const string Sample = """
        <html><body>
        <a href="https://drivers.amd.com/drivers/amd-software-adrenalin-edition-25.11.1-minimalsetup-251110_web.exe">Download</a>
        <a class="btn" href="https://drivers.amd.com/drivers/whql-amd-software-adrenalin-edition-25.11.1-win11-nov.exe">Download Windows Drivers</a>
        <a href='https://drivers.amd.com/drivers/whql-amd-software-adrenalin-edition-25.9.2-win11-sep.exe'>Previous</a>
        </body></html>
        """;

    [Fact]
    public void Picks_newest_full_package()
    {
        var r = AmdDriverPage.Parse(Sample).ShouldNotBeNull();
        r.Version.ShouldBe("25.11.1");
        r.Url.ToString().ShouldBe("https://drivers.amd.com/drivers/whql-amd-software-adrenalin-edition-25.11.1-win11-nov.exe");
    }

    [Fact]
    public void Highest_version_wins_whatever_the_order()
    {
        const string html = """
            <a href="https://drivers.amd.com/drivers/amd-software-adrenalin-edition-25.9.2-win11.exe">a</a>
            <a href="https://drivers.amd.com/drivers/amd-software-adrenalin-edition-25.10.1-win11.exe">b</a>
            """;
        AmdDriverPage.Parse(html)!.Version.ShouldBe("25.10.1");
    }

    [Fact]
    public void Minimal_setup_only_is_null() =>
        AmdDriverPage.Parse("""<a href="https://drivers.amd.com/drivers/amd-software-adrenalin-edition-25.11.1-minimalsetup-251110_web.exe">x</a>""").ShouldBeNull();

    [Fact]
    public void Changed_layout_is_null() => AmdDriverPage.Parse("<html><body><p>No links here</p></body></html>").ShouldBeNull();

    [Fact]
    public void Http_link_is_ignored() =>
        AmdDriverPage.Parse("""<a href="http://drivers.amd.com/drivers/amd-software-adrenalin-edition-25.11.1-win11.exe">x</a>""").ShouldBeNull();

    [Fact]
    public void Other_host_is_ignored() =>
        AmdDriverPage.Parse("""<a href="https://drivers.amd.com.evil.example/drivers/amd-software-adrenalin-edition-25.11.1-win11.exe">x</a>""").ShouldBeNull();
}
