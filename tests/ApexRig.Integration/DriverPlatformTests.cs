using ApexRig.Core.NvidiaDriver;
using ApexRig.Windows.NvidiaDriver;

namespace ApexRig.Integration;

public sealed class DriverPlatformTests : IDisposable
{
    private const string SpikePackage = @"E:\ApexRig-spike\download\621.47.exe";
    private readonly string _dir = Directory.CreateTempSubdirectory("apexrig-drv").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    [Fact]
    public void Embedded_7za_matches_pinned_hash()
    {
        // Not gated: pure check of what ships inside the app.
        var exe = SevenZip.WriteTo(_dir);
        SevenZip.Sha256Of(exe).ShouldBe(SevenZip.ExpectedSha256);
    }

    [Fact]
    public void Signature_accepts_nvidia_and_rejects_others()
    {
        Gate.Vm();
        var sig = new NvidiaSignature();
        sig.IsSignedByNvidia(Path.Combine(Environment.SystemDirectory, "notepad.exe")).ShouldBeFalse();   // Microsoft-signed
        var unsigned = Path.Combine(_dir, "unsigned.exe");
        File.WriteAllBytes(unsigned, [0x4D, 0x5A, 0, 0]);
        sig.IsSignedByNvidia(unsigned).ShouldBeFalse();
        Assert.SkipUnless(File.Exists(SpikePackage), "Spike package not on this PC.");
        sig.IsSignedByNvidia(SpikePackage).ShouldBeTrue();
    }

    [Fact]
    public void Tampered_nvidia_file_is_rejected()
    {
        Gate.Vm();
        var setup = @"E:\ApexRig-spike\extracted\setup.exe";
        Assert.SkipUnless(File.Exists(setup), "Spike extraction not on this PC.");
        var copy = Path.Combine(_dir, "setup.exe");
        File.Copy(setup, copy);
        new NvidiaSignature().IsSignedByNvidia(copy).ShouldBeTrue();
        var bytes = File.ReadAllBytes(copy);
        bytes[bytes.Length / 2] ^= 0xFF;
        File.WriteAllBytes(copy, bytes);
        new NvidiaSignature().IsSignedByNvidia(copy).ShouldBeFalse();
    }

    [Fact]
    public async Task Extract_small_archive()
    {
        Gate.Vm();
        var src = Path.Combine(_dir, "src");
        Directory.CreateDirectory(src);
        File.WriteAllText(Path.Combine(src, "a.txt"), "hello");
        var exe = SevenZip.WriteTo(_dir);
        var archive = Path.Combine(_dir, "a.7z");
        var p = System.Diagnostics.Process.Start(exe, ["a", archive, Path.Combine(src, "a.txt"), "-bso0"])!;
        await p.WaitForExitAsync(TestContext.Current.CancellationToken);
        p.ExitCode.ShouldBe(0);

        var dest = Path.Combine(_dir, "out");
        await new SevenZip().ExtractAsync(archive, dest, TestContext.Current.CancellationToken);
        File.ReadAllText(Path.Combine(dest, "a.txt")).ShouldBe("hello");
    }

    [Fact]
    public void Gpu_and_driver_version_found()
    {
        Gate.Vm();
        var gpu = new GpuInfo().Find();
        Assert.SkipWhen(gpu is null, "No NVIDIA GPU on this PC.");
        gpu.Name.ShouldContain("NVIDIA");
        gpu.DriverVersion.ShouldNotBeNull();
        gpu.DriverVersion.ShouldMatch(@"^\d{3}\.\d{2}$");
    }

    [Fact]
    public void Installed_packages_listed_from_registry()
    {
        Gate.Vm();
        new DriverInstaller().InstalledPackages().ShouldContain("Display.Driver");
    }

    [Fact]
    public async Task Downloader_refuses_non_nvidia_url()
    {
        Gate.Vm();
        var d = new DriverDownloader(new HttpClientHandler());
        await Should.ThrowAsync<InvalidOperationException>(() =>
            d.DownloadAsync(new Uri("https://example.com/x.exe"), Path.Combine(_dir, "x.exe"), new Progress<double>(), TestContext.Current.CancellationToken));
        File.Exists(Path.Combine(_dir, "x.exe")).ShouldBeFalse();
    }

    [Fact]
    public void Shader_cache_paths_resolve_for_signed_in_user()
    {
        Gate.Vm();
        // Read-only: resolves the folders Clear would work on, never deletes anything.
        var (folders, userSkipped) = new ShaderCaches(new ApexRig.Windows.InteractiveUserResolver()).Folders(allUsers: false);
        folders.ShouldContain(f => f.EndsWith(Path.Combine("NVIDIA Corporation", "NV_Cache"), StringComparison.OrdinalIgnoreCase));
        if (!userSkipped)
        {
            folders.ShouldContain(f => f.EndsWith(Path.Combine("NVIDIA", "DXCache"), StringComparison.OrdinalIgnoreCase));
            folders.Where(f => f.Contains("AppData", StringComparison.OrdinalIgnoreCase)).ShouldAllBe(f => Path.IsPathFullyQualified(f));
        }
    }

    [Fact]
    public void Real_package_components_read_and_baseline_is_small()
    {
        Gate.Vm();
        var root = @"E:\ApexRig-spike\extracted";
        Assert.SkipUnless(Directory.Exists(root), "Spike extraction not on this PC.");
        var all = PackageComponents.Read(root, out var errors);
        errors.ShouldBeEmpty();
        all.ShouldContain(c => c.Name == "Display.Driver");
        all.ShouldContain(c => c.Name == "Display.NvApp");
        PackageStripper.Validate(root, PackageStripper.MissingFiles(root)).ShouldBeEmpty();
    }
}
