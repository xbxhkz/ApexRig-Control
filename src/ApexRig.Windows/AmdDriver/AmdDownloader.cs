using System.Net.Http.Headers;
using ApexRig.Core.AmdDriver;

namespace ApexRig.Windows.AmdDriver;

/// <summary>
/// Downloads an AMD package from https amd.com hosts only (checked before and after redirects). drivers.amd.com
/// answers requests without an amd.com Referer with an HTML page instead of the exe, so one is always sent, and an
/// HTML or tiny response is treated as AMD refusing.
/// </summary>
public sealed class AmdDownloader(HttpMessageHandler handler) : IAmdDownloader
{
    public const long MaxBytes = 3L * 1024 * 1024 * 1024;
    public const long MinBytes = 1024 * 1024;
    private static readonly Uri Referer = new("https://www.amd.com/");

    public static bool IsAmdHost(Uri url) =>
        url.Scheme == Uri.UriSchemeHttps
        && (url.Host.Equals("amd.com", StringComparison.OrdinalIgnoreCase) || url.Host.EndsWith(".amd.com", StringComparison.OrdinalIgnoreCase));

    public async Task DownloadAsync(Uri url, string file, IProgress<double> progress, CancellationToken ct)
    {
        if (!IsAmdHost(url)) throw new InvalidOperationException(AmdDriverMessages.Refused);
        try
        {
            using var client = new HttpClient(handler, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.UserAgent.Add(new ProductInfoHeaderValue("ApexRig-Control", null));
            req.Headers.Referrer = Referer;
            using var resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
            var final = resp.RequestMessage?.RequestUri ?? url;
            if (!IsAmdHost(final) || !resp.IsSuccessStatusCode
                || resp.Content.Headers.ContentType?.MediaType?.Equals("text/html", StringComparison.OrdinalIgnoreCase) == true
                || resp.Content.Headers.ContentLength < MinBytes)
                throw new InvalidOperationException(AmdDriverMessages.Refused);
            var total = resp.Content.Headers.ContentLength;
            if (total > MaxBytes) throw new InvalidOperationException(AmdDriverMessages.TooLarge);

            long done = 0;
            await using (var input = await resp.Content.ReadAsStreamAsync(ct))
            await using (var output = new FileStream(file, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20, useAsync: true))
            {
                var buffer = new byte[1 << 20];
                int n;
                while ((n = await input.ReadAsync(buffer, ct)) > 0)
                {
                    done += n;
                    if (done > MaxBytes) throw new InvalidOperationException(AmdDriverMessages.TooLarge);
                    await output.WriteAsync(buffer.AsMemory(0, n), ct);
                    if (total > 0) progress.Report((double)done / total.Value);
                }
            }
            if (done < MinBytes) throw new InvalidOperationException(AmdDriverMessages.Refused);
        }
        catch
        {
            try { File.Delete(file); } catch (IOException) { }   // never leave a partial or refused package behind
            throw;
        }
    }
}
