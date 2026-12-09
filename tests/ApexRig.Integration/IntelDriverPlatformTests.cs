using ApexRig.Core.IntelDriver;
using ApexRig.Windows.IntelDriver;

namespace ApexRig.Integration;

public sealed class IntelDriverPlatformTests
{
    [Theory]
    [InlineData("CN=Intel Corporation, O=Intel Corporation, L=Santa Clara, S=California, C=US", true)]
    [InlineData("CN=\"Intel Corporation\", O=\"Intel Corporation\", C=US", true)]
    [InlineData("CN=Intel Corporation, O=Intel Corporation Evil, C=US", false)]
    [InlineData("CN=Intel Corporation, O=Evil Corp, C=US", false)]
    [InlineData("O=Advanced Micro Devices, Inc., C=US", false)]
    public void Intel_subject(string subject, bool intel) => IntelSignature.IsIntelSubject(subject).ShouldBe(intel);

    [Fact]
    public void Signature_rejects_microsoft_file()
    {
        Gate.Vm();
        new IntelSignature().IsSignedByIntel(Path.Combine(Environment.SystemDirectory, "notepad.exe")).ShouldBeFalse();
    }

    [Fact]
    public void Catalog_must_be_a_cat_file()
    {
        Gate.Vm();
        new IntelSignature().IsDriverCatalogTrusted(Path.Combine(Environment.SystemDirectory, "notepad.exe")).ShouldBeFalse();
    }

    [Fact]
    public void Installed_intel_display_catalog_is_trusted_and_lists_this_gpu()
    {
        Gate.Intel();
        var gpu = new IntelGpuInfo().All().ShouldHaveSingleItem();   // test PC: one Intel GPU
        var store = Path.Combine(Environment.SystemDirectory, @"DriverStore\FileRepository");
        var folder = Directory.GetDirectories(store, "iigd_dch.inf_amd64_*").OrderByDescending(Directory.GetLastWriteTimeUtc)
            .First(d => IntelInf.SupportedIds(File.ReadAllText(Path.Combine(d, "iigd_dch.inf"))).Contains(gpu.HardwareId));
        var inf = File.ReadAllText(Path.Combine(folder, "iigd_dch.inf"));
        IntelDriverPipeline.IsDisplayInf(inf).ShouldBeTrue();
        new IntelSignature().IsDriverCatalogTrusted(Directory.GetFiles(folder, "*.cat").ShouldHaveSingleItem()).ShouldBeTrue();
        gpu.DriverVersion.ShouldNotBeNull();
    }

    /// <summary>
    /// Hardware checklist step 1: the real pipeline (Intel signature, 7-Zip, INF search) on a package Intel's site served.
    /// Opt in with APEXRIG_INTEL_PACKAGE=&lt;path to gfx_win_*.exe&gt;. Changes nothing on the PC (prepare only).
    /// </summary>
    [Fact]
    public async Task Real_package_prepares_for_this_gpu()
    {
        var package = Environment.GetEnvironmentVariable("APEXRIG_INTEL_PACKAGE");
        Assert.SkipUnless(File.Exists(package), "Set APEXRIG_INTEL_PACKAGE to a downloaded Intel graphics driver package.");
        Gate.Intel();
        var gpu = new IntelGpuInfo().All().ShouldHaveSingleItem();
        var work = Directory.CreateTempSubdirectory("apexrig-intelpkg").FullName;
        try
        {
            var pipeline = new IntelDriverPipeline(new IntelSignature(), new ApexRig.Windows.NvidiaDriver.SevenZipFull(), new NoPnp(),
                new ApexRig.Windows.NvidiaDriver.DiskSpace(), new NoRestorePoints(), new NoJournal(), _ => { },
                _ => throw new InvalidOperationException("nothing may run"));
            var log = new List<string>();
            pipeline.Progress += (step, text) => log.Add($"{step}: {text}");

            var p = await pipeline.PrepareAsync(package!, gpu, work, TestContext.Current.CancellationToken);

            TestContext.Current.SendDiagnosticMessage(
                $"INF {Path.GetRelativePath(p.Extracted, p.Inf)}, version {p.PackageVersion}, {p.Comparison} vs {gpu.DriverVersion}");
            IntelDriverPipeline.IsDisplayInf(File.ReadAllText(p.Inf)).ShouldBeTrue();
            p.PackageVersion.ShouldNotBeNull();
            Directory.GetFiles(Path.GetDirectoryName(p.Inf)!, "*.cat").ShouldAllBe(c => new IntelSignature().IsDriverCatalogTrusted(c));
        }
        finally { Directory.Delete(work, true); }
    }

    private sealed class NoPnp : ApexRig.Core.AmdDriver.IPnpUtil
    {
        public int AddDriver(string inf) => throw new InvalidOperationException("nothing may be installed");
        public int DeleteDriver(string oemInf) => throw new InvalidOperationException("nothing may be removed");
        public IReadOnlyList<ApexRig.Core.NvidiaDriver.DeepClean.StoreDriver> EnumDrivers() => [];
    }

    private sealed class NoRestorePoints : ApexRig.Core.Platform.IRestorePoints
    {
        public ApexRig.Core.Platform.RestorePointResult TryCreate(string description) => throw new InvalidOperationException();
        public void EnableOnSystemDrive() => throw new InvalidOperationException();
        public int? GetCreationFrequencyMinutes() => null;
        public void SetCreationFrequencyMinutes(int? minutes) => throw new InvalidOperationException();
    }

    private sealed class NoJournal : ApexRig.Core.Journal.IJournal
    {
        public void Append(ApexRig.Core.Journal.JournalEntry e) => throw new InvalidOperationException();
        public ApexRig.Core.Journal.JournalReadResult ReadAll() => new([], 0);
    }
}
