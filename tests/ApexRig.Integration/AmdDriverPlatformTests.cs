using System.Net;
using ApexRig.Windows.AmdDriver;

namespace ApexRig.Integration;

public sealed class AmdDriverPlatformTests : IDisposable
{
    private const string Refused = "AMD's site refused the download — try 'Use a file I downloaded'";
    private static readonly Uri Package = new("https://drivers.amd.com/drivers/whql-amd-software-adrenalin-edition-25.11.1-win11.exe");
    private readonly string _dir = Directory.CreateTempSubdirectory("apexrig-amd").FullName;
    private string File_ => Path.Combine(_dir, "pkg.exe");
    public void Dispose() => Directory.Delete(_dir, true);

    private sealed class Stub(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public HttpRequestMessage? Seen;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Seen = request;
            ct.ThrowIfCancellationRequested();
            var r = respond(request);
            r.RequestMessage ??= request;
            return Task.FromResult(r);
        }
    }

    private static HttpResponseMessage Bytes(int count, string type = "application/octet-stream")
    {
        var c = new ByteArrayContent(new byte[count]);
        c.Headers.ContentType = new(type);
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = c };
    }

    private Task Download(Stub stub, CancellationToken? ct = null) =>
        new AmdDownloader(stub).DownloadAsync(Package, File_, new Progress<double>(), ct ?? TestContext.Current.CancellationToken);

    [Fact]
    public async Task Referer_sent_and_package_saved()
    {
        var stub = new Stub(_ => Bytes(2 * 1024 * 1024));
        await Download(stub);
        stub.Seen!.Headers.Referrer.ShouldBe(new Uri("https://www.amd.com/"));
        new FileInfo(File_).Length.ShouldBe(2 * 1024 * 1024);
    }

    [Fact]
    public async Task Redirect_off_amd_refused()
    {
        var stub = new Stub(_ =>
        {
            var r = Bytes(2 * 1024 * 1024);
            r.RequestMessage = new HttpRequestMessage(HttpMethod.Get, "https://example.com/x.exe");   // where the redirect ended
            return r;
        });
        (await Should.ThrowAsync<InvalidOperationException>(() => Download(stub))).Message.ShouldBe(Refused);
        File.Exists(File_).ShouldBeFalse();
    }

    [Fact]
    public async Task Non_amd_url_refused_before_sending()
    {
        var stub = new Stub(_ => Bytes(2 * 1024 * 1024));
        var ex = await Should.ThrowAsync<InvalidOperationException>(() =>
            new AmdDownloader(stub).DownloadAsync(new Uri("https://amd.com.example/x.exe"), File_, new Progress<double>(), TestContext.Current.CancellationToken));
        ex.Message.ShouldBe(Refused);
        stub.Seen.ShouldBeNull();
    }

    [Fact]
    public async Task Html_response_refused_and_no_file()
    {
        var stub = new Stub(_ => Bytes(2 * 1024 * 1024, "text/html"));
        (await Should.ThrowAsync<InvalidOperationException>(() => Download(stub))).Message.ShouldBe(Refused);
        File.Exists(File_).ShouldBeFalse();
    }

    [Fact]
    public async Task Tiny_file_refused_and_removed()
    {
        var stub = new Stub(_ => Bytes(4096));
        (await Should.ThrowAsync<InvalidOperationException>(() => Download(stub))).Message.ShouldBe(Refused);
        File.Exists(File_).ShouldBeFalse();
    }

    [Fact]
    public async Task Cancelled_leaves_no_file()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        await Should.ThrowAsync<OperationCanceledException>(() => Download(new Stub(_ => Bytes(2 * 1024 * 1024)), cts.Token));
        File.Exists(File_).ShouldBeFalse();
    }

    [Theory]
    [InlineData("CN=Microsoft Windows Hardware Compatibility Publisher, O=Microsoft Corporation, L=Redmond, S=Washington, C=US", true)]
    [InlineData("CN=Microsoft Windows Hardware Compatibility Publisher, OU=MOPR, O=Microsoft Corporation, L=Redmond, S=Washington, C=US", true)]
    [InlineData("O=Microsoft Corporation, CN=Microsoft Windows Hardware Compatibility Publisher", true)]
    [InlineData("CN=Microsoft Windows, O=Microsoft Corporation, L=Redmond, S=Washington, C=US", false)]
    [InlineData("CN=Microsoft Windows Hardware Compatibility Publisher, O=Evil Corp, C=US", false)]
    [InlineData("CN=Microsoft Windows Hardware Compatibility Publisher Evil, O=Microsoft Corporation", false)]
    public void Whql_subject(string subject, bool whql) => AmdSignature.IsWhqlSubject(subject).ShouldBe(whql);

    [Fact]
    public void Signature_rejects_microsoft_file()
    {
        Gate.Vm();
        new AmdSignature().IsSignedByAmd(Path.Combine(Environment.SystemDirectory, "notepad.exe")).ShouldBeFalse();
    }

    [Theory]
    [InlineData("../x.inf")]
    [InlineData("oem1.inf & calc")]
    [InlineData("C:\\Windows\\INF\\oem1.inf")]
    public void Delete_driver_rejects_non_oem_name(string name) =>
        Should.Throw<ArgumentException>(() => new PnpUtil().DeleteDriver(name));
}

public sealed class AmdDriverStoreTests
{
    private const string AmdSigner = "CN=\"Advanced Micro Devices, Inc.\", O=\"Advanced Micro Devices, Inc.\", C=US";

    [Fact]
    public void Combine_pairs_amd_display_packages_with_present_devices()
    {
        IReadOnlyList<ApexRig.Core.NvidiaDriver.DeepClean.StoreDriver> store =
        [
            new("oem10.inf", "Advanced Micro Devices, Inc.", "Display", AmdSigner),
            new("oem11.inf", "Advanced Micro Devices, Inc.", "Display", AmdSigner),
            new("oem12.inf", "Advanced Micro Devices, Inc.", "System", AmdSigner),     // chipset: not a display package
            new("oem13.inf", "NVIDIA", "Display", "CN=NVIDIA Corporation, O=NVIDIA Corporation"),
        ];
        var r = AmdDriverStore.Combine(store,
        [
            (@"PCI\VEN_1002&DEV_7550&SUBSYS_24111002&REV_C0\4&2A1B3C&0&0008", "oem10.inf"),
            (@"PCI\VEN_1002&DEV_164E&SUBSYS_88771043&REV_C9\3&11583659&0&41", "OEM11.INF"),
            (@"PCI\VEN_10DE&DEV_2C58\4&1", "oem11.inf"),
        ]);
        r.Select(x => x.OemInf).ShouldBe(["oem10.inf", "oem11.inf"]);
        r[0].BoundHardwareIds.ShouldBe([@"PCI\VEN_1002&DEV_7550"]);
        r[1].BoundHardwareIds.ShouldBe([@"PCI\VEN_1002&DEV_164E", @"PCI\VEN_10DE&DEV_2C58\4&1"]);
    }

    [Fact]
    public void Real_store_lists_only_oem_names()
    {
        Gate.Vm();
        new AmdDriverStore().AmdDisplayPackages().ShouldAllBe(p => p.OemInf.StartsWith("oem", StringComparison.OrdinalIgnoreCase));
    }
}

public sealed class AmdDriverLookupTests
{
    private sealed class Stub(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public HttpRequestMessage? Seen;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Seen = request;
            return Task.FromResult(respond(request));
        }
    }

    [Fact]
    public async Task Newest_package_read_from_the_page_with_a_browser_agent()
    {
        var stub = new Stub(_ => new HttpResponseMessage(System.Net.HttpStatusCode.OK)
        {
            Content = new StringContent("""<a href="https://drivers.amd.com/drivers/whql-amd-software-adrenalin-edition-25.11.1-win11.exe">x</a>"""),
        });
        var r = await new AmdDriverLookup(stub).NewestAsync(TestContext.Current.CancellationToken);
        r!.Version.ShouldBe("25.11.1");
        stub.Seen!.RequestUri.ShouldBe(AmdDriverLookup.Page);
        stub.Seen.Headers.UserAgent.ToString().ShouldStartWith("Mozilla/5.0");
    }

    [Fact]
    public async Task Error_status_is_null() =>
        (await new AmdDriverLookup(new Stub(_ => new HttpResponseMessage(System.Net.HttpStatusCode.Forbidden)))
            .NewestAsync(TestContext.Current.CancellationToken)).ShouldBeNull();

    [Fact]
    public async Task Stub_only_landing_page_follows_to_the_release_notes()
    {
        var asked = new List<Uri>();
        var stub = new Stub(r =>
        {
            asked.Add(r.RequestUri!);
            var html = r.RequestUri == AmdDriverLookup.Page
                ? """<a href="https://drivers.amd.com/drivers/installer/26.20/whql/amd-software-adrenalin-edition-26.11.2-minimalsetup-261118_web.exe">x</a>"""
                : """<a href="https://drivers.amd.com/drivers/whql-amd-software-adrenalin-edition-26.11.2-win11-c.exe">x</a>""";
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(html) };
        });
        var r = await new AmdDriverLookup(stub).NewestAsync(TestContext.Current.CancellationToken);
        r!.Url.ShouldBe(new Uri("https://drivers.amd.com/drivers/whql-amd-software-adrenalin-edition-26.11.2-win11-c.exe"));
        asked.ShouldBe([AmdDriverLookup.Page, ApexRig.Core.AmdDriver.AmdDriverPage.ReleaseNotes("26.11.2")]);
    }

    [Fact]
    public async Task Network_failure_is_null() =>
        (await new AmdDriverLookup(new Stub(_ => throw new HttpRequestException("offline")))
            .NewestAsync(TestContext.Current.CancellationToken)).ShouldBeNull();
}
