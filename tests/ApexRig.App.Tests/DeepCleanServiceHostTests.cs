using ApexRig.Core.NvidiaDriver.DeepClean;

namespace ApexRig.App.Tests;

public sealed class DeepCleanServiceHostTests
{
    [Fact]
    public void State_path_comes_after_the_switch()
    {
        DeepCleanServiceHost.StatePathFrom(["--driver-deep-clean-service", @"D:\W\deep-clean.json"]).ShouldBe(@"D:\W\deep-clean.json");
        DeepCleanServiceHost.StatePathFrom(["--DRIVER-DEEP-CLEAN-SERVICE", @"D:\W\s.json"]).ShouldBe(@"D:\W\s.json");
        DeepCleanServiceHost.StatePathFrom(["--driver-deep-clean-service"]).ShouldBe("");   // refused: no window, exit 1
        DeepCleanServiceHost.StatePathFrom([]).ShouldBeNull();
        DeepCleanServiceHost.StatePathFrom(["--selftest"]).ShouldBeNull();
    }

    [Fact]
    public void Portable_copy_journals_in_the_work_folder()
    {
        DeepCleanServiceHost.JournalPath(@"D:\Work\621.47\ApexRig-Control.exe", @"D:\Work\621.47\deep-clean.json", @"C:\ProgramData")
            .ShouldBe(@"D:\Work\621.47\" + DeepCleanServiceHost.PortableJournalName);
    }

    [Fact]
    public void Installed_exe_journals_in_program_data()
    {
        DeepCleanServiceHost.JournalPath(@"C:\Program Files\ApexRig-Control-Nowhere\ApexRig-Control.exe", @"D:\Work\621.47\deep-clean.json",
                @"C:\ProgramData")
            .ShouldBe(@"C:\ProgramData\ApexRig-Control\journal.jsonl");
    }

    private sealed class FakeSafeBoot(List<string> calls) : ISafeBoot
    {
        public bool SafeMode, ClearThrows;
        public bool IsSafeMode { get { calls.Add("read"); return SafeMode; } }
        public void EnableMinimal() => calls.Add("enable");
        public void Clear()
        {
            calls.Add("clear");
            if (ClearThrows) throw new InvalidOperationException("bcdedit failed");
        }
    }

    [Fact]
    public async Task Safe_mode_is_switched_off_before_anything_is_built()
    {
        var calls = new List<string>();
        await DeepCleanServiceHost.RunServiceAsync(new FakeSafeBoot(calls),
            () => { calls.Add("build"); return _ => { calls.Add("run"); return Task.CompletedTask; }; },
            () => calls.Add("restart"), calls.Add, CancellationToken.None);

        calls.ShouldBe(["clear", "build", "run"]);
    }

    [Fact]
    public async Task Build_failure_in_safe_mode_restarts_into_normal_windows()
    {
        var calls = new List<string>();
        await DeepCleanServiceHost.RunServiceAsync(new FakeSafeBoot(calls) { SafeMode = true },
            () => throw new IOException("ProgramData unreadable"), () => calls.Add("restart"), _ => calls.Add("log"), CancellationToken.None);

        calls.ShouldBe(["clear", "log", "read", "restart"]);
    }

    [Fact]
    public async Task Build_failure_never_restarts_while_safe_mode_is_still_on()
    {
        var calls = new List<string>();
        await DeepCleanServiceHost.RunServiceAsync(new FakeSafeBoot(calls) { SafeMode = true, ClearThrows = true },
            () => throw new IOException("ProgramData unreadable"), () => calls.Add("restart"), _ => calls.Add("log"), CancellationToken.None);

        calls.ShouldNotContain("restart");   // it would boot straight back into Safe Mode
        calls[0].ShouldBe("clear");
    }

    [Fact]
    public async Task Clear_failure_still_runs_the_runner()
    {
        var calls = new List<string>();
        await DeepCleanServiceHost.RunServiceAsync(new FakeSafeBoot(calls) { ClearThrows = true },
            () => { calls.Add("build"); return _ => { calls.Add("run"); return Task.CompletedTask; }; },
            () => calls.Add("restart"), _ => calls.Add("log"), CancellationToken.None);

        calls.ShouldBe(["clear", "log", "build", "run"]);   // the runner decides what is safe without Safe Mode cleared
    }

    [Fact]
    public async Task Build_failure_in_normal_windows_records_failed_and_unregisters()
    {
        var calls = new List<string>();
        string? recorded = null;
        await DeepCleanServiceHost.RunServiceAsync(new FakeSafeBoot(calls),
            () => throw new IOException("ProgramData unreadable"), () => calls.Add("restart"), _ => calls.Add("log"), CancellationToken.None,
            unregister: () => calls.Add("unregister"), recordFailure: m => { calls.Add("record"); recorded = m; });

        calls.ShouldBe(["clear", "log", "read", "record", "unregister"]);   // never repeats at every boot
        recorded!.ShouldContain("ProgramData unreadable");
    }

    [Fact]
    public async Task Build_failure_cleanup_failures_never_rethrow()
    {
        var calls = new List<string>();
        await DeepCleanServiceHost.RunServiceAsync(new FakeSafeBoot(calls),
            () => throw new IOException("ProgramData unreadable"), () => calls.Add("restart"), _ => calls.Add("log"), CancellationToken.None,
            unregister: () => { calls.Add("unregister"); throw new InvalidOperationException("SCM refused"); },
            recordFailure: _ => { calls.Add("record"); throw new IOException("state locked"); });

        calls.ShouldContain("record");
        calls.ShouldContain("unregister");
        calls.ShouldNotContain("restart");
    }

    [Fact]
    public async Task Build_failure_in_safe_mode_leaves_cleanup_to_normal_windows()
    {
        var calls = new List<string>();
        await DeepCleanServiceHost.RunServiceAsync(new FakeSafeBoot(calls) { SafeMode = true },
            () => throw new IOException("ProgramData unreadable"), () => calls.Add("restart"), _ => calls.Add("log"), CancellationToken.None,
            unregister: () => calls.Add("unregister"), recordFailure: _ => calls.Add("record"));

        calls.ShouldBe(["clear", "log", "read", "restart"]);
    }

    [Fact]
    public async Task Build_failure_with_safe_mode_still_set_never_unregisters()
    {
        var calls = new List<string>();
        await DeepCleanServiceHost.RunServiceAsync(new FakeSafeBoot(calls) { ClearThrows = true },
            () => throw new IOException("ProgramData unreadable"), () => calls.Add("restart"), _ => calls.Add("log"), CancellationToken.None,
            unregister: () => calls.Add("unregister"), recordFailure: _ => calls.Add("record"));

        calls.ShouldNotContain("unregister");   // the service is the only way out of a Safe Mode boot that may still come
        calls.ShouldNotContain("restart");
    }

    [Fact]
    public void Failure_is_recorded_in_the_state_file()
    {
        var work = Directory.CreateTempSubdirectory("apexrig-dchost").FullName;
        try
        {
            var statePath = Path.Combine(work, DeepCleanStateFile.FileName);
            var exe = Path.Combine(work, "ApexRig-Control.exe");
            DeepCleanStateFile.Write(statePath, new DeepCleanState(1, Guid.NewGuid(), "621.47", ["Display.Driver"], work,
                Path.Combine(work, "extracted"), exe, DeepCleanStage.PackagesRemoved, false, null, ["oem5.inf"], DateTimeOffset.UtcNow));

            DeepCleanServiceHost.RecordFailure(statePath, exe, "The deep clean couldn't start: ProgramData unreadable").ShouldBeTrue();

            var s = DeepCleanStateFile.Read(statePath, out var error, exe);
            error.ShouldBeNull();
            s!.Stage.ShouldBe(DeepCleanStage.Failed);
            s.Message!.ShouldContain("ProgramData unreadable");
            s.NotRemoved.ShouldBe(["oem5.inf"]);

            File.WriteAllText(statePath, "{ bad");
            DeepCleanServiceHost.RecordFailure(statePath, exe, "x").ShouldBeFalse();   // an untrusted state is never rewritten
            File.ReadAllText(statePath).ShouldBe("{ bad");
        }
        finally { Directory.Delete(work, true); }
    }
}
