using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;

namespace ApexRig.Core.NvidiaDriver;

public enum DriverBranch { GameReady, Studio }

public sealed record DriverRelease(string Version, string Name, Uri Download, long? SizeBytes, DateOnly? Released, DriverBranch Branch);

/// <summary>
/// NVIDIA's public driver lookup service. Responses are untrusted: size-capped, strictly parsed, and only https links
/// on NVIDIA's download hosts are kept. Never throws for network or parse problems (returns nothing instead).
/// </summary>
public sealed class DriverCatalogClient(HttpMessageHandler handler, TimeSpan? timeout = null) : IDriverCatalog
{
    public const int MaxResponseBytes = 2 * 1024 * 1024;
    public const string ProductListUrl = "https://www.nvidia.com/Download/API/lookupValueSearch.aspx?TypeID=3";
    private const string LookupUrl = "https://gfwsl.geforce.com/services_toolkit/services/com/nvidia/services/AjaxDriverService.php";

    private readonly TimeSpan _timeout = timeout ?? TimeSpan.FromSeconds(20);

    /// <summary>https, default port, and host download.nvidia.com or a subdomain of it.</summary>
    public static bool IsNvidiaDownload(Uri u) =>
        u.IsAbsoluteUri && u.Scheme == Uri.UriSchemeHttps && u.IsDefaultPort &&
        (u.Host.Equals("download.nvidia.com", StringComparison.OrdinalIgnoreCase) ||
         u.Host.EndsWith(".download.nvidia.com", StringComparison.OrdinalIgnoreCase));

    public async Task<int?> FindProductIdAsync(string gpuName, CancellationToken ct)
    {
        var wanted = Normalize(gpuName);
        var body = await GetAsync(ProductListUrl, ct);
        if (body is null) return null;
        try
        {
            using var reader = XmlReader.Create(new StringReader(body), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            foreach (var v in XDocument.Load(reader).Descendants("LookupValue"))
                if (Normalize((string?)v.Element("Name") ?? "") == wanted && int.TryParse((string?)v.Element("Value"), out var id))
                    return id;
        }
        catch (XmlException) { }
        return null;
    }

    public async Task<IReadOnlyList<DriverRelease>> ReleasesAsync(int pfid, DriverBranch branch, CancellationToken ct)
    {
        var url = $"{LookupUrl}?func=DriverManualLookup&pfid={pfid}&osID=135&languageCode=1033&beta=0&isWHQL=1&dltype=-1" +
                  $"&dch=1&upCRD={(branch == DriverBranch.Studio ? 1 : 0)}&qnf=0&sort1=0&numberOfResults=10";
        var body = await GetAsync(url, ct);
        if (body is null) return [];
        var result = new List<DriverRelease>();
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (!doc.RootElement.TryGetProperty("IDS", out var ids) || ids.ValueKind != JsonValueKind.Array) return [];
            foreach (var item in ids.EnumerateArray())
            {
                if (!item.TryGetProperty("downloadInfo", out var di) || di.ValueKind != JsonValueKind.Object) continue;
                if (Str(di, "Version") is not { Length: > 0 } version || Str(di, "DownloadURL") is not { } link
                    || !Uri.TryCreate(link, UriKind.Absolute, out var download) || !IsNvidiaDownload(download))
                    continue;
                result.Add(new DriverRelease(version, Uri.UnescapeDataString(Str(di, "Name") ?? "NVIDIA driver"), download,
                    ParseSize(Str(di, "DownloadURLFileSize")), ParseDate(Str(di, "ReleaseDateTime")), branch));
            }
        }
        catch (JsonException) { return []; }
        return result.OrderByDescending(r => r.Released ?? DateOnly.MinValue).ThenByDescending(r => r.Version, StringComparer.Ordinal).ToList();
    }

    private async Task<string?> GetAsync(string url, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(_timeout);
        try
        {
            using var client = new HttpClient(handler, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.UserAgent.Add(new ProductInfoHeaderValue("ApexRig-Control", null));
            using var resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token);
            if (!resp.IsSuccessStatusCode || resp.Content.Headers.ContentLength > MaxResponseBytes) return null;
            await using var s = await resp.Content.ReadAsStreamAsync(cts.Token);
            using var buffer = new MemoryStream();
            var chunk = new byte[16 * 1024];
            int n;
            while ((n = await s.ReadAsync(chunk, cts.Token)) > 0)
            {
                if (buffer.Length + n > MaxResponseBytes) return null;
                buffer.Write(chunk, 0, n);
            }
            return System.Text.Encoding.UTF8.GetString(buffer.ToArray());
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; }
        catch (HttpRequestException) { return null; }
        catch (IOException) { return null; }
    }

    private static string Normalize(string name)
    {
        var n = name.Trim();
        if (n.StartsWith("NVIDIA ", StringComparison.OrdinalIgnoreCase)) n = n[7..];
        return n.ToUpperInvariant();
    }

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static long? ParseSize(string? s)
    {
        if (s is null) return null;
        var parts = s.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 2 || !double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var n)) return null;
        return parts[1].ToUpperInvariant() switch
        {
            "GB" => (long)(n * 1024 * 1024 * 1024),
            "MB" => (long)(n * 1024 * 1024),
            _ => null,
        };
    }

    private static DateOnly? ParseDate(string? s) =>
        DateTime.TryParseExact(s, "ddd MMM dd, yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? DateOnly.FromDateTime(d) : null;
}
