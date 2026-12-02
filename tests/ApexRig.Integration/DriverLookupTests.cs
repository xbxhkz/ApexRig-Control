using System.Management;
using ApexRig.Core.NvidiaDriver;

namespace ApexRig.Integration;

public class DriverLookupTests
{
    private static string? NvidiaGpuName()
    {
        using var s = new ManagementObjectSearcher("SELECT Name FROM Win32_VideoController");
        return s.Get().Cast<ManagementObject>().Select(o => o["Name"] as string).FirstOrDefault(n => n?.Contains("NVIDIA") == true);
    }

    [Fact]
    public async Task Live_lookup_finds_this_gpus_driver()
    {
        Gate.Vm();
        var gpu = NvidiaGpuName();
        Assert.SkipWhen(gpu is null, "No NVIDIA GPU on this PC.");
        using var handler = new HttpClientHandler();
        var client = new DriverCatalogClient(handler);
        var pfid = await client.FindProductIdAsync(gpu!, TestContext.Current.CancellationToken);
        pfid.ShouldNotBeNull($"no NVIDIA product id for '{gpu}'");
        var releases = await client.ReleasesAsync(pfid.Value, DriverBranch.GameReady, TestContext.Current.CancellationToken);
        releases.ShouldNotBeEmpty();
        releases.ShouldAllBe(r => DriverCatalogClient.IsNvidiaDownload(r.Download));
        releases[0].SizeBytes.ShouldNotBeNull();
    }
}
