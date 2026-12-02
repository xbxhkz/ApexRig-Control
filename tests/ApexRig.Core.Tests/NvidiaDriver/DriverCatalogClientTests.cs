using System.Net;
using System.Text;
using ApexRig.Core.NvidiaDriver;

namespace ApexRig.Core.Tests.NvidiaDriver;

public class DriverCatalogClientTests
{
    private const string ProductXml = """
        <?xml version="1.0" encoding="UTF-8"?><LookupValueSearch><LookupValues>
        <LookupValue ParentID="1"><Name>GeForce RTX 5080</Name><Value>1065</Value></LookupValue>
        <LookupValue ParentID="2"><Name>GeForce RTX 5080 Laptop GPU</Name><Value>1074</Value></LookupValue>
        </LookupValues></LookupValueSearch>
        """;

    private static string Release(string version, string url, string date, string size = "1.04 GB") =>
        "{\"downloadInfo\":{\"Version\":\"" + version + "\",\"Name\":\"GeForce%20Game%20Ready%20Driver\",\"DownloadURL\":\"" + url +
        "\",\"DownloadURLFileSize\":\"" + size + "\",\"ReleaseDateTime\":\"" + date + "\",\"IsWHQL\":\"1\"}}";

    private static string Releases(params string[] items) => "{\"Success\":\"1\",\"IDS\":[" + string.Join(",", items) + "]}";

    private sealed class Fake(Func<HttpRequestMessage, string> body, HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler
    {
        public List<Uri> Requests { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            Requests.Add(r.RequestUri!);
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body(r), Encoding.UTF8) });
        }
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("GeForce RTX 5080 Laptop GPU")]
    [InlineData("NVIDIA GeForce RTX 5080 Laptop GPU")]
    [InlineData("nvidia geforce rtx 5080 laptop gpu")]
    public async Task Finds_pfid_for_exact_gpu_name(string gpu)
    {
        var client = new DriverCatalogClient(new Fake(_ => ProductXml));
        (await client.FindProductIdAsync(gpu, Ct)).ShouldBe(1074);
        (await client.FindProductIdAsync("GeForce RTX 9999", Ct)).ShouldBeNull();
    }

    [Fact]
    public async Task Parses_releases_newest_first()
    {
        var client = new DriverCatalogClient(new Fake(_ => Releases(
            Release("621.40", "https://us.download.nvidia.com/Windows/621.40/a.exe", "Tue Nov 24, 2026"),
            Release("621.47", "https://us.download.nvidia.com/Windows/621.47/b.exe", "Tue Dec 01, 2026"))));
        var r = await client.ReleasesAsync(1074, DriverBranch.GameReady, Ct);
        r.Select(x => x.Version).ShouldBe(["621.47", "621.40"]);
        r[0].Name.ShouldBe("GeForce Game Ready Driver");
        r[0].Released.ShouldBe(new DateOnly(2026, 12, 1));
        r[0].SizeBytes.ShouldBe((long)(1.04 * 1024 * 1024 * 1024));
        r[0].Branch.ShouldBe(DriverBranch.GameReady);
    }

    [Fact]
    public async Task Rejects_non_nvidia_download_urls()
    {
        var client = new DriverCatalogClient(new Fake(_ => Releases(
            Release("1.0", "http://us.download.nvidia.com/x.exe", "Tue Dec 01, 2026"),
            Release("2.0", "https://evil.example/x.exe", "Tue Dec 01, 2026"),
            Release("3.0", "https://download.nvidia.com.evil.example/x.exe", "Tue Dec 01, 2026"),
            Release("4.0", "https://us.download.nvidia.com/ok.exe", "Tue Dec 01, 2026"))));
        (await client.ReleasesAsync(1074, DriverBranch.GameReady, Ct)).ShouldHaveSingleItem().Version.ShouldBe("4.0");

        DriverCatalogClient.IsNvidiaDownload(new Uri("https://international.download.nvidia.com/a.exe")).ShouldBeTrue();
        DriverCatalogClient.IsNvidiaDownload(new Uri("https://download.nvidia.com/a.exe")).ShouldBeTrue();
        DriverCatalogClient.IsNvidiaDownload(new Uri("https://xdownload.nvidia.com/a.exe")).ShouldBeFalse();
        DriverCatalogClient.IsNvidiaDownload(new Uri("https://us.download.nvidia.com:8443/a.exe")).ShouldBeFalse();
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("""{"Success":"0"}""")]
    [InlineData("""{"Success":"1","IDS":[{"downloadInfo":{"Version":5}}]}""")]
    public async Task Malformed_response_returns_empty_with_no_exception(string body) =>
        (await new DriverCatalogClient(new Fake(_ => body)).ReleasesAsync(1074, DriverBranch.GameReady, Ct)).ShouldBeEmpty();

    [Fact]
    public async Task Oversized_or_failed_response_returns_empty()
    {
        (await new DriverCatalogClient(new Fake(_ => new string('x', 3_000_000))).ReleasesAsync(1074, DriverBranch.GameReady, Ct))
            .ShouldBeEmpty();
        (await new DriverCatalogClient(new Fake(_ => "", HttpStatusCode.InternalServerError)).FindProductIdAsync("x", Ct)).ShouldBeNull();
    }

    [Fact]
    public async Task Studio_branch_sets_upCRD_1()
    {
        var fake = new Fake(_ => Releases());
        await new DriverCatalogClient(fake).ReleasesAsync(1074, DriverBranch.Studio, Ct);
        var q = fake.Requests.Single().Query;
        q.ShouldContain("pfid=1074");
        q.ShouldContain("upCRD=1");
        q.ShouldContain("dch=1");
        q.ShouldContain("osID=135");
    }
}
