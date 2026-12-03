using ApexRig.App.Apply;
using ApexRig.Core.Catalog;
using ApexRig.Core.Engine;
using ApexRig.Core.Platform;
using ApexRig.Core.Tests.Fakes;
using static ApexRig.Core.Tests.Fakes.TweakBuilder;

namespace ApexRig.App.Tests.Apply;

public sealed class FakeDialogs : IDialogService
{
    public bool ReviewAnswer { get; set; } = true;
    public bool CriticalAnswer { get; set; } = true;
    public Queue<RestorePointChoice?> BlockedAnswers { get; } = new();
    public List<string> Calls { get; } = [];
    public BatchResult? LastResult { get; private set; }

    public Task<bool> ConfirmReview(BatchPlan plan) { Calls.Add("review"); return Task.FromResult(ReviewAnswer && plan.CanExecute); }
    public Task<bool> ConfirmCritical(IReadOnlyList<TweakDefinition> critical) { Calls.Add($"critical:{critical.Count}"); Critical.Add(critical); return Task.FromResult(CriticalAnswer); }
    public List<IReadOnlyList<TweakDefinition>> Critical { get; } = [];
    public bool AskAnswer { get; set; } = true;
    public string? LastAsk { get; private set; }
    public Task<bool> Ask(string title, string message, string yes)
    {
        Calls.Add($"ask:{title}");
        LastAsk = message;
        return Task.FromResult(AskAnswer);
    }
    public Task<RestorePointChoice?> ResolveRestorePointBlocked(RestorePointResult r)
    {
        Calls.Add($"blocked:{r.Outcome}");
        return Task.FromResult(BlockedAnswers.Count > 0 ? BlockedAnswers.Dequeue() : null);
    }
    public Task ShowResult(BatchResult r) { Calls.Add("result"); LastResult = r; return Task.CompletedTask; }
}

public sealed class ApplyFlowTests : IDisposable
{
    private TestWorld _w = new();
    private readonly FakeDialogs _d = new();
    public void Dispose() => _w.Dispose();

    private ApplyFlow Flow(params TweakBuilder[] tweaks)
    {
        _w.Dispose();
        _w = new TestWorld(tweaks);
        return new ApplyFlow(_w.State, _w.Executor(), _d);
    }

    private bool IsSet(string id) => _w.Reg.Read(RegHive.Machine, TestWorld.P, id) is not null;

    [Fact]
    public async Task Cancel_at_review_executes_nothing()
    {
        var flow = Flow(Safe("a.a"));
        _w.Set.Set("a.a", ChangeKind.Apply);
        _d.ReviewAnswer = false;
        (await flow.RunAsync(_w.Set)).ShouldBeNull();
        IsSet("a.a").ShouldBeFalse();
        _w.Journal.Entries.ShouldBeEmpty();
        _w.Set.Items.Count.ShouldBe(1);
    }

    [Fact]
    public async Task Empty_changeset_does_nothing()
    {
        var flow = Flow(Safe("a.a"));
        (await flow.RunAsync(_w.Set)).ShouldBeNull();
        _d.Calls.ShouldBeEmpty();
    }

    [Fact]
    public async Task Safe_batch_applies_clears_set_and_refreshes()
    {
        var flow = Flow(Safe("a.a"));
        _w.Set.Set("a.a", ChangeKind.Apply);
        var r = await flow.RunAsync(_w.Set);
        r!.Outcome.ShouldBe(BatchOutcome.Completed);
        _d.Calls.ShouldBe(["review", "result"]);
        IsSet("a.a").ShouldBeTrue();
        _w.Set.Items.ShouldBeEmpty();
        _w.State.Status["a.a"].State.ShouldBe(TweakState.Applied);
    }

    [Fact]
    public async Task Critical_requires_second_confirmation()
    {
        var flow = Flow(Safe("a.a"), Critical("c.c"));
        _w.Set.Set("a.a", ChangeKind.Apply);
        _w.Set.Set("c.c", ChangeKind.Apply);
        _d.CriticalAnswer = false;
        (await flow.RunAsync(_w.Set)).ShouldBeNull();
        _d.Calls.ShouldBe(["review", "critical:1"]);
        IsSet("c.c").ShouldBeFalse();
        IsSet("a.a").ShouldBeFalse();
    }

    [Fact]
    public async Task Blocked_then_OwnBackup_reexecutes_and_applies()
    {
        var flow = Flow(Critical("c.c"));
        _w.RestorePoints.DefaultOutcome = RestorePointOutcome.RateLimited;
        _w.Set.Set("c.c", ChangeKind.Apply);
        _d.BlockedAnswers.Enqueue(RestorePointChoice.OwnBackup);
        var r = await flow.RunAsync(_w.Set);
        r!.Outcome.ShouldBe(BatchOutcome.Completed);
        _d.Calls.ShouldBe(["review", "critical:1", "blocked:RateLimited", "result"]);
        IsSet("c.c").ShouldBeTrue();
    }

    [Fact]
    public async Task Blocked_then_cancel_leaves_changeset_intact()
    {
        var flow = Flow(Critical("c.c"));
        _w.RestorePoints.DefaultOutcome = RestorePointOutcome.Disabled;
        _w.Set.Set("c.c", ChangeKind.Apply);
        (await flow.RunAsync(_w.Set)).ShouldBeNull();
        _w.Set.Items.Keys.ShouldBe(["c.c"]);
        IsSet("c.c").ShouldBeFalse();
        _d.Calls.ShouldNotContain("result");
    }

    [Fact]
    public async Task Blocked_again_after_choice_asks_again()
    {
        var flow = Flow(Critical("c.c"));
        _w.RestorePoints.DefaultOutcome = RestorePointOutcome.RateLimited;
        _w.Set.Set("c.c", ChangeKind.Apply);
        _d.BlockedAnswers.Enqueue(RestorePointChoice.LiftLimitOnce); // fake stays rate-limited
        _d.BlockedAnswers.Enqueue(RestorePointChoice.OwnBackup);
        (await flow.RunAsync(_w.Set))!.Outcome.ShouldBe(BatchOutcome.Completed);
        _d.Calls.Count(c => c.StartsWith("blocked")).ShouldBe(2);
    }

    [Fact]
    public async Task Failed_items_remain_staged_after_result()
    {
        var flow = Flow(Safe("bad.bad"), Safe("ok.ok"));
        _w.Reg.WriteFault = (_, _, n) => n == "bad.bad" ? new UnauthorizedAccessException("denied") : null;
        _w.Set.Set("bad.bad", ChangeKind.Apply);
        _w.Set.Set("ok.ok", ChangeKind.Apply);
        var r = await flow.RunAsync(_w.Set);
        r!.Outcome.ShouldBe(BatchOutcome.CompletedWithErrors);
        _w.Set.Items.Keys.ShouldBe(["bad.bad"]);
    }

    [Fact]
    public async Task Blocking_plan_never_executes()
    {
        var flow = Flow(Safe("a.a"), Safe("b.b").ConflictsWith("a.a"));
        _w.MarkApplied("a.a");
        _w.State.Refresh();
        _w.Set.Set("b.b", ChangeKind.Apply);
        (await flow.RunAsync(_w.Set)).ShouldBeNull();
        _w.Journal.Entries.ShouldBeEmpty();
    }

    // Review Focus 1 — a preset (or any separate batch) never touches the shared Pending set.
    [Fact]
    public async Task Preset_run_leaves_pending_changeset_untouched()
    {
        var flow = Flow(Safe("a.a"), Safe("b.b"), Safe("x.x"));
        _w.MarkApplied("x.x");
        _w.State.Refresh();
        _w.Set.Set("x.x", ChangeKind.Revert);   // user's staged revert in Pending

        var preset = new ChangeSet();
        preset.Set("a.a", ChangeKind.Apply);
        preset.Set("b.b", ChangeKind.Apply);
        var r = await flow.RunAsync(preset);

        r!.Items.Select(i => i.TweakId).OrderBy(x => x).ShouldBe(["a.a", "b.b"]);
        _w.Set.Items.ShouldBe(new Dictionary<string, ChangeKind> { ["x.x"] = ChangeKind.Revert });
        IsSet("x.x").ShouldBeTrue(); // the staged revert did not run
    }

    [Fact]
    public async Task Cancelled_preset_run_leaves_pending_untouched()
    {
        var flow = Flow(Safe("a.a"), Safe("x.x"));
        _w.Set.Set("x.x", ChangeKind.Apply);
        _d.ReviewAnswer = false;
        var preset = new ChangeSet();
        preset.Set("a.a", ChangeKind.Apply);
        (await flow.RunAsync(preset)).ShouldBeNull();
        _w.Set.Items.Keys.ShouldBe(["x.x"]);
    }

    [Fact]
    public async Task Failed_preset_items_are_not_moved_into_pending()
    {
        var flow = Flow(Safe("bad.bad"), Safe("x.x"));
        _w.Reg.WriteFault = (_, _, n) => n == "bad.bad" ? new UnauthorizedAccessException("denied") : null;
        var preset = new ChangeSet();
        preset.Set("bad.bad", ChangeKind.Apply);
        (await flow.RunAsync(preset))!.Outcome.ShouldBe(BatchOutcome.CompletedWithErrors);
        _w.Set.Items.ShouldBeEmpty();
    }
}
