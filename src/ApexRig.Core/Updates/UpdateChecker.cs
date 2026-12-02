using System.Net.Http.Headers;
using System.Text.Json;

namespace ApexRig.Core.Updates;

public abstract record UpdateResult
{
    private UpdateResult() { }

    public sealed record Newer(ReleaseVersion Version, Uri Page) : UpdateResult;
    public sealed record UpToDate : UpdateResult;
    public sealed record Failed(string Reason) : UpdateResult;
}

public interface IUpdateChecker
{
    /// <summary>Never throws; network, parse and validation problems come back as <see cref="UpdateResult.Failed"/>.</summary>
    Task<UpdateResult> CheckAsync(ReleaseVersion current, CancellationToken ct);
}

/// <summary>
/// Asks the GitHub Releases API for the latest published (non-draft, non-pre-release) version. The response is untrusted:
/// the body is capped, only tag_name and html_url are read, and html_url must be this repo's releases page.
/// </summary>
public sealed class GitHubUpdateChecker(HttpMessageHandler handler, TimeSpan? timeout = null) : IUpdateChecker
{
    public const int MaxBodyBytes = 1024 * 1024;
    private readonly TimeSpan _timeout = timeout ?? TimeSpan.FromSeconds(10);

    public async Task<UpdateResult> CheckAsync(ReleaseVersion current, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(_timeout);
        try
        {
            using var client = new HttpClient(handler, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };
            using var request = new HttpRequestMessage(HttpMethod.Get, ReleaseInfo.LatestApi);
            request.Headers.UserAgent.Add(new ProductInfoHeaderValue("ApexRig-Control", null));
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cts.Token);
            if (!response.IsSuccessStatusCode) return new UpdateResult.Failed($"GitHub answered {(int)response.StatusCode}");
            if (response.Content.Headers.ContentLength > MaxBodyBytes) return new UpdateResult.Failed("response too large");

            var body = await ReadCappedAsync(await response.Content.ReadAsStreamAsync(cts.Token), cts.Token);
            if (body is null) return new UpdateResult.Failed("response too large");
            return Interpret(body, current);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return new UpdateResult.Failed("timed out"); }
        catch (HttpRequestException ex) { return new UpdateResult.Failed(ex.Message); }
        catch (IOException ex) { return new UpdateResult.Failed(ex.Message); }
    }

    private static async Task<byte[]?> ReadCappedAsync(Stream stream, CancellationToken ct)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        int n;
        while ((n = await stream.ReadAsync(chunk, ct)) > 0)
        {
            if (buffer.Length + n > MaxBodyBytes) return null;
            buffer.Write(chunk, 0, n);
        }
        return buffer.ToArray();
    }

    private static UpdateResult Interpret(byte[] body, ReleaseVersion current)
    {
        string? tag, url;
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return new UpdateResult.Failed("unexpected response");
            tag = Str(doc.RootElement, "tag_name");
            url = Str(doc.RootElement, "html_url");
        }
        catch (JsonException) { return new UpdateResult.Failed("unreadable response"); }

        if (!ReleaseVersion.TryParse(tag, out var latest)) return new UpdateResult.Failed("unrecognised version tag");
        if (!IsReleasePage(url, out var page)) return new UpdateResult.Failed("release link isn't this project's GitHub page");
        return latest!.CompareTo(current) > 0 ? new UpdateResult.Newer(latest, page!) : new UpdateResult.UpToDate();
    }

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    /// <summary>https, host github.com exactly, and still under /owner/repo/releases/ after normalisation.</summary>
    internal static bool IsReleasePage(string? url, out Uri? page)
    {
        page = null;
        if (url is null || !url.StartsWith(ReleaseInfo.ReleasesPrefix, StringComparison.Ordinal)) return false;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps || u.Host != "github.com") return false;
        if (!u.AbsolutePath.StartsWith($"/{ReleaseInfo.Owner}/{ReleaseInfo.Repo}/releases/", StringComparison.Ordinal)) return false;
        page = u;
        return true;
    }
}
