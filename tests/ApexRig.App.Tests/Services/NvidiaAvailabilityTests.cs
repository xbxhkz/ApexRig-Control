using ApexRig.Core.Dynamic;
using ApexRig.Core.Nvidia;
using ApexRig.Core.Platform;

namespace ApexRig.App.Tests.Services;

public sealed class NvidiaAvailabilityTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("apexrig-nvavail").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    [Fact]
    public void Unavailable_driver_generates_no_tweaks_and_no_exception()
    {
        // A request saved on a PC that had an NVIDIA GPU, loaded where there is none.
        var file = Path.Combine(_dir, "nvidia-requests.json");
        File.WriteAllText(file, """[{"Profile":"Base Profile","SettingId":274197361,"Value":1}]""");
        var source = new NvidiaTweakSource(NoNvidia.Instance, NvidiaCurated.LoadEmbedded(), NvidiaSettingNames.LoadEmbedded(),
            new DynamicRequestFile(file));
        source.Generate().ShouldBeEmpty();

        using var w = new TestWorld([source]);
        w.State.Catalog.Tweaks.ShouldNotContain(t => t.Id.StartsWith("nvidia."));
    }
}
