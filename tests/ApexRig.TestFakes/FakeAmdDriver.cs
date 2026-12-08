using ApexRig.Core.AmdDriver;
using ApexRig.Core.NvidiaDriver;
using ApexRig.Core.NvidiaDriver.DeepClean;

namespace ApexRig.Core.Tests.Fakes;

public sealed class FakeAmdDownloader : IAmdDownloader
{
    public int Calls;
    public bool Cancel;
    public Exception? Throw;

    public Task DownloadAsync(Uri url, string file, IProgress<double> progress, CancellationToken ct)
    {
        Calls++;
        File.WriteAllText(file, "partial");
        if (Cancel) { File.Delete(file); throw new OperationCanceledException(); }
        if (Throw is not null) { File.Delete(file); throw Throw; }
        File.WriteAllText(file, "amd package");
        progress.Report(1);
        return Task.CompletedTask;
    }
}

/// <summary>Every existing file is AMD-signed unless its name is in <see cref="Rejected"/>; missing files never are.</summary>
public sealed class FakeAmdSignature : IAmdSignature
{
    public HashSet<string> Rejected { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> Checked { get; } = [];

    public bool IsSignedByAmd(string file)
    {
        Checked.Add(file);
        return File.Exists(file) && !Rejected.Contains(Path.GetFileName(file));
    }

    public bool IsDriverCatalogTrusted(string cat) => IsSignedByAmd(cat);
}

/// <summary>Writes an Adrenalin-shaped tree: Setup.exe, a display INF (with <see cref="Ids"/>) and its catalog, an audio INF.</summary>
public sealed class FakeAmdExtractor : IPackageExtractor
{
    public const string InfFolder = @"Packages\Drivers\Display\WT6A_INF";
    public int Calls;
    public string[] Ids { get; set; } = [@"PCI\VEN_1002&DEV_7550"];
    public bool Adlx { get; set; } = true;
    public string DriverVer { get; set; } = "32.0.22029.1019";

    public Task ExtractAsync(string package, string destination, CancellationToken ct)
    {
        Calls++;
        Directory.CreateDirectory(destination);
        File.WriteAllText(Path.Combine(destination, "Setup.exe"), "setup");
        var display = Path.Combine(destination, InfFolder);
        Directory.CreateDirectory(display);
        File.WriteAllText(Path.Combine(display, "u0412345.inf"),
            $"[Version]\nClass = Display\nDriverVer = 11/03/2025,{DriverVer}\nCatalogFile = u0412345.cat\n\n[ATI.Mfg.NTamd64.10.0]\n" +
            string.Concat(Ids.Select((id, i) => $"\"AMD Radeon {i}\" = ati2mtag_X, {id}&SUBSYS_00011002\n")));
        File.WriteAllText(Path.Combine(display, "u0412345.cat"), "catalog");
        if (Adlx) File.WriteAllText(Path.Combine(display, "amdadlx64.dll"), "adlx");
        var audio = Path.Combine(destination, @"Packages\Drivers\Audio");
        Directory.CreateDirectory(audio);
        File.WriteAllText(Path.Combine(audio, "atihdwt6.inf"), "[Version]\nClass = MEDIA\n[AMD.NTamd64]\n\"HD Audio\" = x, HDAUDIO\\FUNC_01&VEN_1002&DEV_AA01\n");
        return Task.CompletedTask;
    }
}

public sealed class FakePnpUtil : IPnpUtil
{
    public List<string> Calls { get; } = [];
    public int AddResult { get; set; }
    public HashSet<string> DeleteFails { get; } = new(StringComparer.OrdinalIgnoreCase);

    public int AddDriver(string inf)
    {
        Calls.Add("add " + inf);
        return AddResult;
    }

    public int DeleteDriver(string oemInf)
    {
        Calls.Add("delete " + oemInf);
        return DeleteFails.Contains(oemInf) ? 1 : 0;
    }

    public IReadOnlyList<StoreDriver> EnumDrivers() => [];
}

public sealed class FakeAmdDriverStore : IAmdDriverStore
{
    public List<(string OemInf, IReadOnlyList<string> BoundHardwareIds)> Packages { get; } = [];
    public IReadOnlyList<(string OemInf, IReadOnlyList<string> BoundHardwareIds)> AmdDisplayPackages() => Packages;
}

public sealed class FakeDiskSpace : IDiskSpace
{
    public long Free { get; set; } = 20L * 1024 * 1024 * 1024;
    public long FreeBytes(string path) => Free;
    public IReadOnlyList<string> FixedDrives() => [@"C:\"];
}
