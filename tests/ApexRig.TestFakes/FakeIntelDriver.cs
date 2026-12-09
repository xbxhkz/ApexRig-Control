using ApexRig.Core.IntelDriver;
using ApexRig.Core.NvidiaDriver;

namespace ApexRig.Core.Tests.Fakes;

/// <summary>Every existing file is Intel-signed unless its name is in <see cref="Rejected"/>; missing files never are.</summary>
public sealed class FakeIntelSignature : IIntelSignature
{
    public HashSet<string> Rejected { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> Checked { get; } = [];

    public bool IsSignedByIntel(string file)
    {
        Checked.Add(file);
        return File.Exists(file) && !Rejected.Contains(Path.GetFileName(file));
    }

    public bool IsDriverCatalogTrusted(string cat) => IsSignedByIntel(cat);
}

/// <summary>Writes an Intel-package-shaped tree: Installer.exe, Graphics\iigd_dch.inf (with <see cref="Ids"/>) and its
/// catalog, plus a non-display INF that also names Intel ids.</summary>
public sealed class FakeIntelExtractor : IPackageExtractor
{
    public int Calls;
    public string[] Ids { get; set; } = [@"PCI\VEN_8086&DEV_7D67"];
    public string DriverVer { get; set; } = "32.0.101.8132";
    public bool Display { get; set; } = true;

    public Task ExtractAsync(string package, string destination, CancellationToken ct)
    {
        Calls++;
        Directory.CreateDirectory(destination);
        File.WriteAllText(Path.Combine(destination, "Installer.exe"), "installer");
        var gfx = Path.Combine(destination, "Graphics");
        Directory.CreateDirectory(gfx);
        if (Display)
        {
            File.WriteAllText(Path.Combine(gfx, "iigd_dch.inf"),
                $"[Version]\r\nSignature = \"$WINDOWS NT$\"\r\nClass = Display ; display class\r\nDriverVer = 10/20/2026,{DriverVer}\r\n" +
                "CatalogFile = iigd_dch.cat\r\n\r\n[IntelGfx.NTamd64.10.0]\r\n" +
                string.Concat(Ids.Select((id, i) => $"%iGPU{i}% = iGfx_w10_DS, {id}\r\n")));
            File.WriteAllText(Path.Combine(gfx, "iigd_dch.cat"), "catalog");
        }
        var npu = Path.Combine(destination, "Extensions");
        Directory.CreateDirectory(npu);
        File.WriteAllText(Path.Combine(npu, "iigd_ext.inf"),
            "[Version]\r\nClass = Extension\r\n[Intel.NTamd64]\r\n%Ext% = ext, PCI\\VEN_8086&DEV_7D67\r\n");
        return Task.CompletedTask;
    }
}

public sealed class FakeIntelGpuInfo(params IntelGpu[] gpus) : IIntelGpuInfo
{
    public IReadOnlyList<IntelGpu> All() => gpus;
}

/// <summary>Records calls; results are set per test.</summary>
public sealed class FakeIntelDriverPipeline : IIntelDriverPipeline
{
    public event Action<IntelDriverStep, string>? Progress;
    public List<string> Calls { get; } = [];
    public IntelPrepared? Prepared { get; set; }
    public Exception? PrepareThrows { get; set; }
    public Queue<IntelDriverResult> Results { get; } = new();

    public Task<IntelPrepared> PrepareAsync(string localFile, IntelGpu gpu, string workFolder, CancellationToken ct)
    {
        Calls.Add($"prepare {localFile} {workFolder}");
        Progress?.Invoke(IntelDriverStep.Verify, "checking");
        if (PrepareThrows is not null) throw PrepareThrows;
        return Task.FromResult(Prepared ?? throw new InvalidOperationException("no prepared result set"));
    }

    public Task<IntelDriverResult> OpenIntelInstallerAsync(IntelPrepared p, Core.Platform.RestorePointChoice rp, CancellationToken ct)
    {
        Calls.Add($"open {rp}");
        return Task.FromResult(Next());
    }

    public Task<IntelDriverResult> InstallAsync(IntelPrepared p, Core.Platform.RestorePointChoice rp, CancellationToken ct)
    {
        Calls.Add($"install {rp}");
        return Task.FromResult(Next());
    }

    private IntelDriverResult Next() => Results.Count > 0 ? Results.Dequeue() : new IntelDriverResult(true, false, "done");
}
