using ApexRig.App.Services;

namespace ApexRig.App.Tests.Services;

public class BrowserLauncherTests
{
    // Review I3: the app runs elevated; handing the URL to explorer.exe opens it in the user's normal (unelevated)
    // browser instead of starting an admin browser.
    [Fact]
    public void Opens_through_explorer_with_the_escaped_absolute_uri()
    {
        var page = new Uri("https://github.com/xbxhkz/ApexRig-Control/releases/tag/v0.5.0%20x");
        var psi = BrowserLauncher.StartInfoFor(page);
        Path.GetFileName(psi.FileName).ShouldBe("explorer.exe");
        Path.IsPathRooted(psi.FileName).ShouldBeTrue();
        psi.UseShellExecute.ShouldBeFalse();
        psi.ArgumentList.ShouldBe([page.AbsoluteUri]);
        psi.ArgumentList[0].ShouldContain("%20");
    }

    [Theory]
    [InlineData("http://github.com/xbxhkz/ApexRig-Control/releases/tag/v1.0.0")]
    [InlineData("file:///C:/Windows/System32/calc.exe")]
    public void Refuses_anything_but_https(string url) =>
        Should.Throw<ArgumentException>(() => BrowserLauncher.StartInfoFor(new Uri(url)));
}
