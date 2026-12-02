using System.Net.Http.Headers;
using ApexRig.Core.NvidiaDriver;

namespace ApexRig.Windows.NvidiaDriver;

/// <summary>Downloads a driver package from NVIDIA's download hosts only (checked before and after redirects).</summary>
public sealed class DriverDownloader(HttpMessageHandler handler) : IDriverDownloader
{
    public const long MaxBytes = 2L * 1024 * 1024 * 1024;

    public async Task DownloadAsync(Uri url, string file, IProgress<double> progress, CancellationToken ct)
    {
        if (!DriverCatalogClient.IsNvidiaDownload(url)) throw new InvalidOperationException($"Refusing to download from {url.Host}: not an NVIDIA download server.");
        try
        {
            using var client = new HttpClient(handler, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.UserAgent.Add(new ProductInfoHeaderValue("ApexRig-Control", null));
            using var resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
            var final = resp.RequestMessage?.RequestUri ?? url;
            if (!DriverCatalogClient.IsNvidiaDownload(final)) throw new InvalidOperationException($"The download was redirected to {final.Host}, which isn't NVIDIA.");
            resp.EnsureSuccessStatusCode();
            var total = resp.Content.Headers.ContentLength;
            if (total > MaxBytes) throw new InvalidOperationException("The package is larger than 2 GB, which isn't a driver package.");

            await using var input = await resp.Content.ReadAsStreamAsync(ct);
            await using var output = new FileStream(file, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20, useAsync: true);
            var buffer = new byte[1 << 20];
            long done = 0;
            int n;
            while ((n = await input.ReadAsync(buffer, ct)) > 0)
            {
                done += n;
                if (done > MaxBytes) throw new InvalidOperationException("The package is larger than 2 GB, which isn't a driver package.");
                await output.WriteAsync(buffer.AsMemory(0, n), ct);
                if (total > 0) progress.Report((double)done / total.Value);
            }
        }
        catch
        {
            try { File.Delete(file); } catch (IOException) { }   // never leave a partial package behind
            throw;
        }
    }
}
