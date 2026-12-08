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

    // AMD's landing page (Dec 2026) links only the minimal-setup stub; its version names the release-notes page that
    // links the full package.
    private const string Landing = """
        <a id="button-8dbca2589a" target="_blank" href="https://drivers.amd.com/drivers/installer/26.20/whql/amd-software-adrenalin-edition-26.11.2-minimalsetup-261118_web.exe" data-bs-yt-play-label="Play">Download</a>
        <a href="https://drivers.amd.com/drivers/installer/26.10/whql/amd-software-adrenalin-edition-26.10.1-minimalsetup-261001_web.exe">Older</a>
        """;

    [Fact]
    public void Landing_page_with_only_the_stub_has_no_package() => AmdDriverPage.Parse(Landing).ShouldBeNull();

    [Fact]
    public void Newest_version_counts_the_stub() => AmdDriverPage.NewestVersion(Landing).ShouldBe("26.11.2");

    [Fact]
    public void Newest_version_ignores_other_hosts() =>
        AmdDriverPage.NewestVersion("""<a href="https://evil.example/drivers/amd-software-adrenalin-edition-99.1.1-minimalsetup-1_web.exe">x</a>""").ShouldBeNull();

    [Fact]
    public void Release_notes_page_for_a_version() =>
        AmdDriverPage.ReleaseNotes("26.11.2").ShouldBe(new Uri("https://www.amd.com/en/resources/support-articles/release-notes/RN-RAD-WIN-26-11-2.html"));

    [Fact]
    public void Release_notes_package_is_found() =>
        AmdDriverPage.Parse("""<p>can be downloaded from the following link:</p><a href="https://drivers.amd.com/drivers/whql-amd-software-adrenalin-edition-26.11.2-win11-c.exe">Download</a>""")!
            .Version.ShouldBe("26.11.2");
}
