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
}
