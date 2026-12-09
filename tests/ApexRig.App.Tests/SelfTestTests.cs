using ApexRig.App.Services;
using ApexRig.Core.Dynamic;
using ApexRig.Core.Storage;
using ApexRig.Core.Tests.Fakes;
using Microsoft.Extensions.DependencyInjection;

namespace ApexRig.App.Tests;

public sealed class SelfTestTests : IDisposable
{
    private sealed class StubPage;
    private sealed class Unregistered;

    private readonly TestWorld _w = new();
    private readonly string _dir = Directory.CreateTempSubdirectory("apexrig-selftest").FullName;
    private readonly List<string> _log = [];

    private IServiceProvider Services()
    {
        var s = new ServiceCollection();
        s.AddSingleton(_w.State);
        s.AddSingleton(new PowerTweakSource(new FakePower(), PowerSettingsReference.LoadEmbedded()));
        s.AddSingleton(new MsiTweakSource(new FakeDevices(), MsiReference.LoadEmbedded()));
        s.AddSingleton<StubPage>();
        return s.BuildServiceProvider();
    }

    private int Run(bool portable = true, Type[]? ui = null, string? etwFailure = null, bool etwEnvironmental = false,
        string? nativeFailure = null, NvidiaProbeResult? nvidia = null) =>
        SelfTest.Run(Services(), new DataPaths(_dir, portable), ui ?? [typeof(StubPage)], () => nativeFailure,
            _ => new EtwProbeResult(etwFailure, etwEnvironmental), () => nvidia ?? new NvidiaProbeResult(true, null), _log.Add);

    [Fact]
    public void Selftest_refuses_without_portable_data()
    {
        Run(portable: false).ShouldBe(3);
        _log.ShouldHaveSingleItem().ShouldStartWith("FAIL portable");
    }

    [Fact]
    public void Selftest_passes_when_everything_resolves()
    {
        Run().ShouldBe(0);
        _log.ShouldAllBe(l => l.StartsWith("PASS "));
        _log.ShouldContain(l => l.StartsWith("PASS etw"));
        _log.ShouldContain(l => l.Contains(nameof(StubPage)));
        _log.ShouldContain(l => l.StartsWith("PASS references"));
        _log.ShouldContain(l => l.StartsWith("PASS natives"));
        _log.ShouldContain(l => l.StartsWith("PASS 7za"));
    }

    [Fact]
    public void SevenZip_probe_checks_the_embedded_exe_and_cleans_up()
    {
        var root = Directory.CreateTempSubdirectory("apexrig-st7z").FullName;
        try
        {
            SelfTest.SevenZipProbe(root).ShouldBeNull();
            Directory.Exists(Path.Combine(root, "selftest-7za")).ShouldBeFalse();
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Selftest_skips_etw_when_the_machine_blocks_kernel_tracing()
    {
        // e.g. GitHub's hosted runners: 0x80071069, or an unelevated dev shell.
        Run(etwFailure: "Kernel event tracing is in use by another tool or blocked", etwEnvironmental: true).ShouldBe(0);
        _log.Last().ShouldBe("SKIP etw: Kernel event tracing is in use by another tool or blocked");
    }

    [Fact]
    public void Selftest_skips_nvidia_when_unavailable()
    {
        Run(nvidia: new NvidiaProbeResult(false, "No NVIDIA GPU or driver")).ShouldBe(0);
        _log.ShouldContain("SKIP nvidia: No NVIDIA GPU or driver");
    }

    [Fact]
    public void Selftest_passes_nvidia_when_available()
    {
        Run().ShouldBe(0);
        _log.ShouldContain("PASS nvidia");
    }

    [Fact]
    public void Selftest_fails_when_available_nvidia_errors()
    {
        Run(nvidia: new NvidiaProbeResult(true, "DRS session failed (-3)")).ShouldBe(2);
        _log.Last().ShouldBe("FAIL nvidia: DRS session failed (-3)");
    }

    [Fact]
    public void Selftest_fails_when_native_dlls_are_missing_from_the_bundle()
    {
        Run(nativeFailure: @"amd64\KernelTraceControl.dll not found").ShouldBe(2);
        _log.Last().ShouldStartWith("FAIL natives");
        _log.ShouldNotContain(l => l.Contains("etw"));
    }

    [Fact]
    public void Selftest_fails_on_unresolvable_type()
    {
        Run(ui: [typeof(StubPage), typeof(Unregistered)]).ShouldBe(2);
        _log.Last().ShouldStartWith("FAIL");
        _log.Last().ShouldContain(nameof(Unregistered));
        _log.ShouldNotContain(l => l.StartsWith("PASS etw"));
    }

    [Fact]
    public void Selftest_fails_when_etw_probe_reports_reason()
    {
        Run(etwFailure: "Unable to load DLL 'KernelTraceControl.dll'").ShouldBe(2);
        _log.Last().ShouldBe("FAIL etw: Unable to load DLL 'KernelTraceControl.dll'");
    }

    [Fact]
    public void Selftest_fails_when_a_step_throws()
    {
        var code = SelfTest.Run(Services(), new DataPaths(_dir, true), [typeof(StubPage)], () => null,
            _ => throw new DllNotFoundException("msdia140.dll"), () => new NvidiaProbeResult(true, null), _log.Add);
        code.ShouldBe(2);
        _log.Last().ShouldContain("msdia140.dll");
    }

    public void Dispose()
    {
        _w.Dispose();
        Directory.Delete(_dir, true);
    }
}

public class AppInfoTests
{
    [Fact]
    public void Display_text_has_version_and_short_commit()
    {
        AppInfo.Format("0.4.0+abcdef1234").ShouldBe("Version 0.4.0 (abcdef1)");
        AppInfo.Format("0.4.0").ShouldBe("Version 0.4.0");
        AppInfo.VersionOf("0.4.0+abcdef1234").ShouldBe("0.4.0");
    }

    [Fact]
    public void Running_assembly_reports_project_version() => AppInfo.Version.ShouldBe("0.11.0");
}

public class ExeDirectoryTests
{
    [Fact]
    public void Exe_directory_is_beside_the_process_not_the_extraction_folder()
    {
        // Single-file apps with IncludeAllContentForSelfExtract run from a temp extraction folder, so
        // AppContext.BaseDirectory is NOT where the exe (and portable.flag) lives.
        AppInfo.ExeDirectoryOf(@"C:\Tools\ApexRig\ApexRig-Control.exe", @"C:\Users\u\AppData\Local\Temp\.net\ApexRig-Control\abc\")
            .ShouldBe(@"C:\Tools\ApexRig");
        AppInfo.ExeDirectoryOf(null, @"C:\fallback\").ShouldBe(@"C:\fallback\");
    }
}

public class EtwClassificationTests
{
    // Review I2: only known machine refusals may be skipped; anything else (a broken bundle) must fail.
    [Theory]
    [InlineData("Measuring driver routines needs administrator rights.")]
    [InlineData("Windows dropped 12 trace events, so the timings would be incomplete.")]
    [InlineData("Kernel event tracing is in use by another tool or blocked (The instance name passed was not recognized as valid by a WMI data provider. (0x80071069)).")]
    [InlineData("Kernel event tracing is in use by another tool or blocked (Access is denied. (0x80070005)).")]
    [InlineData("Kernel event tracing is in use by another tool or blocked (Cannot create a file when that file already exists. (0x800700B7)).")]
    public void Known_machine_refusals_are_environmental(string reason) =>
        SelfTest.ClassifyEtw(reason).Environmental.ShouldBeTrue();

    [Theory]
    [InlineData("Kernel event tracing is in use by another tool or blocked (Could not load file or assembly 'Microsoft.Diagnostics.FastSerialization'.)")]
    [InlineData("Kernel event tracing is in use by another tool or blocked (The type initializer for 'X' threw an exception.)")]
    [InlineData("Unable to load DLL 'KernelTraceControl.dll'")]
    [InlineData("something unexpected")]
    public void Anything_else_fails(string reason)
    {
        var r = SelfTest.ClassifyEtw(reason);
        r.Failure.ShouldBe(reason);
        r.Environmental.ShouldBeFalse();
    }

    [Fact]
    public void Success_is_no_failure() => SelfTest.ClassifyEtw(null).ShouldBe(new EtwProbeResult(null, false));
}

public class ElevatedHardeningTests
{
    // Review I1: the always-elevated app must not run startup hooks injected via DOTNET_STARTUP_HOOKS (settable per user).
    [Fact]
    public void App_runtime_config_disables_startup_hooks()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "ApexRig-Control.runtimeconfig.json");
        var json = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
        json.RootElement.GetProperty("runtimeOptions").GetProperty("configProperties")
            .GetProperty("System.StartupHookProvider.IsSupported").GetBoolean().ShouldBeFalse();
    }
}
