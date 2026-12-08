using System.Diagnostics;
using ApexRig.Core.AmdDriver;

namespace ApexRig.Windows.AmdDriver;

/// <summary>
/// Reads AMD's drivers page (AMD publishes no version API) and takes the newest Adrenalin package link from it. AMD's
/// site answers non-browser clients with an error page, so a browser-like User-Agent is sent.
/// </summary>
public sealed class AmdDriverLookup(HttpMessageHandler handler) : IAmdDriverLookup
{
    public static readonly Uri Page = new("https://www.amd.com/en/support/download/drivers.html");
    private const long MaxPageBytes = 8 * 1024 * 1024;
    private const string BrowserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";

    public async Task<AmdRelease?> NewestAsync(CancellationToken ct)
    {
        try
        {
            using var client = new HttpClient(handler, disposeHandler: false)
            {
                Timeout = TimeSpan.FromSeconds(30), MaxResponseContentBufferSize = MaxPageBytes,
            };
            using var req = new HttpRequestMessage(HttpMethod.Get, Page);
            req.Headers.UserAgent.ParseAdd(BrowserAgent);
            req.Headers.Accept.ParseAdd("text/html");
            using var resp = await client.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode) return null;
            return AmdDriverPage.Parse(await resp.Content.ReadAsStringAsync(ct));
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or InvalidOperationException) { return null; }
    }
}

/// <summary>Starts AMD's Setup.exe (no switches) for the user to click through.</summary>
public static class AmdInstallerLauncher
{
    /// <returns>0 when it started.</returns>
    /// <exception cref="InvalidOperationException">It couldn't be started.</exception>
    public static Task<int> StartAsync(string setupExe)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(setupExe)
            {
                UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(setupExe)!,
            });
            return Task.FromResult(p is null ? 1 : 0);
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            throw new InvalidOperationException($"AMD's installer couldn't be started: {ex.Message}", ex);
        }
    }
}
