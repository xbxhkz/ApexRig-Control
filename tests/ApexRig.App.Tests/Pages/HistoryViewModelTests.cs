using ApexRig.App.Pages;
using ApexRig.App.Services;
using ApexRig.Core.Catalog;
using ApexRig.Core.Engine;
using ApexRig.Core.Journal;
using ApexRig.Core.Platform;
using ApexRig.Core.Tests.Fakes;
using static ApexRig.Core.Tests.Fakes.TweakBuilder;

namespace ApexRig.App.Tests.Pages;

public sealed class HistoryViewModelTests : IDisposable
{
    private TestWorld _w = new();
    private int _flowRuns;
    private Dictionary<string, ChangeKind>? _stagedAtRun;
    public void Dispose() => _w.Dispose();

    private HistoryViewModel Vm(params TweakBuilder[] tweaks)
    {
        _w.Dispose();
        _w = new TestWorld(tweaks);
        return Create();
    }

    private HistoryViewModel Create() => new(_w.State, new RevertService(_w.Journal), set =>
    {
        _flowRuns++;
        _stagedAtRun = set.Items.ToDictionary();
        return Task.CompletedTask;
    });

    private void Apply(params string[] ids)
    {
        var set = new ChangeSet();
        foreach (var id in ids) set.Set(id, ChangeKind.Apply);
        _w.Executor().Execute(_w.State.CreatePlanner().Plan(set), RestorePointChoice.Default);
        _w.State.Refresh();
    }

    [Fact]
    public void Lists_batches_newest_first_with_titles_and_restore_point()
    {
        var vm = Vm(Safe("a.a"), Safe("b.b"));
        Apply("a.a");
        Apply("b.b");
        vm.Batches.Count.ShouldBe(2);
        vm.Batches[0].Titles.ShouldBe("Title b.b");
        vm.Batches[0].RestorePointText.ShouldBe("Restore point created");
        vm.Batches[0].CanRevert.ShouldBeTrue();
    }

    [Fact]
    public void Incomplete_batch_flagged_and_banner_shown()
    {
        var vm = Vm(Safe("a.a"));
        var b = Guid.NewGuid();
        _w.Journal.Append(new JournalEntry(b, DateTimeOffset.UtcNow, JournalKind.BatchStarted, null, "machine", null, null, null));
        _w.Journal.Append(new JournalEntry(b, DateTimeOffset.UtcNow, JournalKind.Before, "a.a", "machine", 0,
            new RegistrySnapshot(RegHive.Machine, TestWorld.P, "a.a", null), null));
        _w.State.Refresh();
        vm.HasIncomplete.ShouldBeTrue();
        vm.Batches.Single().Incomplete.ShouldBeTrue();
        vm.Batches.Single().CanRevert.ShouldBeTrue();
    }

    [Fact]
    public async Task RevertBatch_stages_reverts_and_runs_flow()
    {
        var vm = Vm(Safe("a.a"), Safe("b.b"), Safe("c.c"));
        Apply("a.a", "b.b");
        Apply("c.c");
        await vm.RevertBatchCommand.ExecuteAsync(vm.Batches[1]);
        _flowRuns.ShouldBe(1);
        // Newest change first: b.b was applied after a.a in the same batch.
        _stagedAtRun!.ShouldBe(new Dictionary<string, ChangeKind> { ["b.b"] = ChangeKind.Revert, ["a.a"] = ChangeKind.Revert });
    }

    [Fact]
    public async Task RevertAll_stages_every_unreverted_tweak()
    {
        var vm = Vm(Safe("a.a"), Safe("b.b"));
        Apply("a.a");
        Apply("b.b");
        await vm.RevertAllCommand.ExecuteAsync(null);
        _stagedAtRun!.Keys.OrderBy(k => k).ShouldBe(["a.a", "b.b"]);
    }

    [Fact]
    public void Fully_reverted_batch_cannot_be_reverted_again()
    {
        var vm = Vm(Safe("a.a"));
        Apply("a.a");
        var set = new ChangeSet();
        set.Set("a.a", ChangeKind.Revert);
        _w.Executor().Execute(_w.State.CreatePlanner().Plan(set), RestorePointChoice.Default);
        _w.State.Refresh();
        vm.Batches.Single(b => b.Titles == "Title a.a" && b.Kind == "Applied").CanRevert.ShouldBeFalse();
        vm.CanRevertAll.ShouldBeFalse();
    }

    [Fact]
    public void Corrupt_lines_warning_visible()
    {
        var vm = Vm(Safe("a.a"));
        vm.CorruptLinesSkipped.ShouldBe(0);
        var w = new CorruptJournalWorld();
        var vm2 = new HistoryViewModel(w.State, new RevertService(w.Journal), _ => Task.CompletedTask);
        vm2.CorruptLinesSkipped.ShouldBe(2);
        vm2.CorruptText.ShouldContain("2");
    }

    private sealed class CorruptJournalWorld
    {
        public IJournal Journal { get; } = new Corrupt();
        public CatalogState State { get; }

        public CorruptJournalWorld()
        {
            State = new CatalogState(TweakBuilder.Catalog(Safe("a.a")),
                () => new StateDetector(new ActionDispatcher(new FakeRegistry(), new FakeServices(), new FakeTasks()),
                    new FakeWindowsInfo(), new FakeConditions(), TestWorld.User), Journal);
            State.Refresh();
        }

        private sealed class Corrupt : IJournal
        {
            public void Append(JournalEntry e) { }
            public JournalReadResult ReadAll() => new([], 2);
        }
    }

    [Fact]
    public async Task History_revert_does_not_touch_pending()
    {
        var vm = Vm(Safe("a.a"), Safe("p.p"));
        Apply("a.a");
        _w.Set.Set("p.p", ChangeKind.Apply);   // something staged on the Tweaks page
        await vm.RevertAllCommand.ExecuteAsync(null);
        _stagedAtRun!.Keys.ShouldBe(["a.a"]);
        _w.Set.Items.ShouldBe(new Dictionary<string, ChangeKind> { ["p.p"] = ChangeKind.Apply });
    }

    [Fact]
    public void Reset_batch_is_labelled_Reset()
    {
        var vm = Vm(Safe("a.a"));
        _w.MarkApplied("a.a");
        _w.State.Refresh();
        var set = new ChangeSet();
        set.Set("a.a", ChangeKind.ResetToDefault);
        _w.Executor().Execute(_w.State.CreatePlanner().Plan(set), RestorePointChoice.Default);
        _w.State.Refresh();
        vm.Batches.Single().Kind.ShouldBe("Reset");
    }

    [Fact]
    public void Driver_note_is_listed_and_never_revertible()
    {
        var vm = Vm(Safe("a.a"));
        var batch = Guid.NewGuid();
        var at = DateTimeOffset.UtcNow;
        void Log(JournalKind k, string? d) => _w.Journal.Append(new JournalEntry(batch, at, k, null, JournalEntry.MachineTarget, null, null, d));
        Log(JournalKind.BatchStarted, "NVIDIA driver 621.47");
        Log(JournalKind.RestorePoint, "Created");
        Log(JournalKind.Note, "NVIDIA driver 621.47 installed (slim; removed: Display.NvApp). If something goes wrong: …");
        Log(JournalKind.BatchCompleted, null);
        _w.State.Refresh();

        var row = vm.Batches.ShouldHaveSingleItem();
        row.Kind.ShouldBe("Driver");
        row.Titles.ShouldStartWith("NVIDIA driver 621.47 installed (slim");
        row.RestorePointText.ShouldBe("Restore point created");
        row.CanRevert.ShouldBeFalse();
        row.Incomplete.ShouldBeFalse();
        vm.CanRevertAll.ShouldBeFalse();
    }

    [Fact]
    public void Clean_install_batch_is_labelled_and_not_revertible()
    {
        var vm = Vm(Safe("a.a"));
        var batch = Guid.NewGuid();
        var at = DateTimeOffset.UtcNow;
        void Log(JournalKind k, string? d, string? tweak = null) =>
            _w.Journal.Append(new JournalEntry(batch, at, k, tweak, JournalEntry.MachineTarget, null, null, d));
        Log(JournalKind.BatchStarted, "NVIDIA clean install: settings reset");
        Log(JournalKind.Reverted, Guid.NewGuid().ToString("D"), "a.a");
        Log(JournalKind.BatchCompleted, null);
        _w.State.Refresh();

        var row = vm.Batches.ShouldHaveSingleItem();
        row.Kind.ShouldBe("Cleared by clean install");
        row.CanRevert.ShouldBeFalse();
        row.Titles.ShouldContain("a.a");
    }
}
