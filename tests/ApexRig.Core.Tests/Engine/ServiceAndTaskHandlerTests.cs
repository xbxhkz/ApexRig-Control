using ApexRig.Core.Catalog;
using ApexRig.Core.Engine;
using ApexRig.Core.Tests.Fakes;

namespace ApexRig.Core.Tests.Engine;

public class ServiceAndTaskHandlerTests
{
    private readonly FakeServices _svc = new();
    private readonly FakeTasks _tasks = new();
    private readonly ActionDispatcher _h;

    public ServiceAndTaskHandlerTests() => _h = new ActionDispatcher(new FakeRegistry(), _svc, _tasks);

    private static ServiceStartAction Svc(bool stop = false) => new("X", ServiceStart.Disabled, ServiceStart.Automatic, stop);
    private static readonly ScheduledTaskAction Task = new(@"\Microsoft\T", false, true);

    [Fact]
    public void Service_apply_sets_start_type_and_stops_when_StopNow()
    {
        _svc.StartTypes["X"] = ServiceStart.Automatic;
        _h.Detect(Svc()).ShouldBe(ActionState.NotApplied);
        _h.Apply(Svc(stop: true));
        _svc.StartTypes["X"].ShouldBe(ServiceStart.Disabled);
        _svc.Stopped.ShouldBe(["X"]);
        _h.Detect(Svc()).ShouldBe(ActionState.Applied);
    }

    [Fact]
    public void Service_apply_does_not_stop_when_StopNow_false()
    {
        _svc.StartTypes["X"] = ServiceStart.Automatic;
        _h.Apply(Svc());
        _svc.Stopped.ShouldBeEmpty();
    }

    [Fact]
    public void Service_restore_returns_original_start_type()
    {
        _svc.StartTypes["X"] = ServiceStart.AutomaticDelayed;
        var snap = _h.Capture(Svc());
        _h.Apply(Svc());
        _h.Restore(snap);
        _svc.StartTypes["X"].ShouldBe(ServiceStart.AutomaticDelayed);
    }

    [Fact]
    public void Service_missing_detects_TargetMissing() => _h.Detect(Svc()).ShouldBe(ActionState.TargetMissing);

    [Fact]
    public void Service_missing_capture_throws_TargetMissingException() =>
        Should.Throw<TargetMissingException>(() => _h.Capture(Svc())).Target.ShouldBe("X");

    [Fact]
    public void Task_apply_disables_and_restore_reenables()
    {
        _tasks.Tasks[Task.TaskPath] = true;
        var snap = _h.Capture(Task);
        _h.Apply(Task);
        _tasks.Tasks[Task.TaskPath].ShouldBeFalse();
        _h.Detect(Task).ShouldBe(ActionState.Applied);
        _h.Restore(snap);
        _tasks.Tasks[Task.TaskPath].ShouldBeTrue();
    }

    [Fact]
    public void Task_missing_detects_TargetMissing() => _h.Detect(Task).ShouldBe(ActionState.TargetMissing);

    [Fact]
    public void Task_missing_capture_throws_TargetMissingException() =>
        Should.Throw<TargetMissingException>(() => _h.Capture(Task));

    [Fact]
    public void ApplyDefault_service_sets_WindowsDefault()
    {
        _svc.StartTypes["X"] = ServiceStart.Disabled;
        _h.ApplyDefault(Svc());
        _svc.StartTypes["X"].ShouldBe(ServiceStart.Automatic);
    }

    [Fact]
    public void ApplyDefault_task_sets_WindowsDefault()
    {
        _tasks.Tasks[Task.TaskPath] = false;
        _h.ApplyDefault(Task);
        _tasks.Tasks[Task.TaskPath].ShouldBeTrue();
    }
}
