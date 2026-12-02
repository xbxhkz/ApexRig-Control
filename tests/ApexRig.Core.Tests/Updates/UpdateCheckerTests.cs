using System.Net;
using System.Text;
using ApexRig.Core.Updates;

namespace ApexRig.Core.Tests.Updates;

public class UpdateCheckerTests
{
    private static readonly ReleaseVersion Current = new(0, 4, 0, null);
    private const string Page = "https://github.com/xbxhkz/ApexRig-Control/releases/tag/v0.5.0";

    private sealed class FakeHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(request);
            return respond(request, ct);
        }
    }

    private static FakeHandler Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new((_, _) => Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") }));

    private static Task<UpdateResult> Check(FakeHandler h, TimeSpan? timeout = null) =>
        new GitHubUpdateChecker(h, timeout).CheckAsync(Current, TestContext.Current.CancellationToken);

    [Fact]
    public async Task Newer_release_returns_page()
    {
        var h = Json($$"""{"tag_name":"v0.5.0","html_url":"{{Page}}","body":"ignored"}""");
        var r = (await Check(h)).ShouldBeOfType<UpdateResult.Newer>();
        r.Version.ShouldBe(new ReleaseVersion(0, 5, 0, null));
        r.Page.ShouldBe(new Uri(Page));

        var req = h.Requests.ShouldHaveSingleItem();
        req.Method.ShouldBe(HttpMethod.Get);
        req.RequestUri.ShouldBe(new Uri(ReleaseInfo.LatestApi));
        req.Headers.UserAgent.ToString().ShouldBe("ApexRig-Control");
    }

    [Theory]
    [InlineData("v0.4.0")]
    [InlineData("v0.3.9")]
    public async Task Same_or_older_is_up_to_date(string tag) =>
        (await Check(Json($$"""{"tag_name":"{{tag}}","html_url":"https://github.com/xbxhkz/ApexRig-Control/releases/tag/{{tag}}"}""")))
            .ShouldBeOfType<UpdateResult.UpToDate>();

    [Theory]
    [InlineData("https://evil.example/xbxhkz/ApexRig-Control/releases/tag/v0.5.0")]
    [InlineData("https://github.com/someoneelse/x/releases/tag/v0.5.0")]
    [InlineData("http://github.com/xbxhkz/ApexRig-Control/releases/tag/v0.5.0")]
    [InlineData("https://github.com/xbxhkz/ApexRig-Control/releases/../../evil")]
    [InlineData("https://github.com.evil.example/xbxhkz/ApexRig-Control/releases/tag/v0.5.0")]
    [InlineData("file:///C:/Windows/System32/calc.exe")]
    public async Task Foreign_url_fails(string url) =>
        (await Check(Json($$"""{"tag_name":"v0.5.0","html_url":"{{url}}"}"""))).ShouldBeOfType<UpdateResult.Failed>();

    [Fact]
    public async Task Oversized_body_fails()
    {
        var padding = new string('x', 2 * 1024 * 1024);
        (await Check(Json($$"""{"tag_name":"v0.5.0","html_url":"{{Page}}","body":"{{padding}}"}""")))
            .ShouldBeOfType<UpdateResult.Failed>();
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("""{"html_url":"https://github.com/xbxhkz/ApexRig-Control/releases/tag/v0.5.0"}""")]
    [InlineData("""{"tag_name":"latest","html_url":"https://github.com/xbxhkz/ApexRig-Control/releases/tag/latest"}""")]
    [InlineData("""{"tag_name":5,"html_url":"https://github.com/xbxhkz/ApexRig-Control/releases/tag/v0.5.0"}""")]
    [InlineData("""{"tag_name":"v0.5.0"}""")]
    [InlineData("[]")]
    public async Task Malformed_or_missing_fields_fail(string body) =>
        (await Check(Json(body))).ShouldBeOfType<UpdateResult.Failed>();

    [Fact]
    public async Task Http_error_and_timeout_fail()
    {
        (await Check(Json("{}", HttpStatusCode.NotFound))).ShouldBeOfType<UpdateResult.Failed>();

        var slow = new FakeHandler(async (_, ct) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(30), ct);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        (await Check(slow, TimeSpan.FromMilliseconds(50))).ShouldBeOfType<UpdateResult.Failed>();

        var throwing = new FakeHandler((_, _) => throw new HttpRequestException("no network"));
        (await Check(throwing)).ShouldBeOfType<UpdateResult.Failed>();
    }

    [Fact]
    public void Update_check_is_enabled_now_the_repo_is_public() => ReleaseInfo.UpdateCheckEnabled.ShouldBeTrue();
}
