using System.Text.Json;
using ApexRig.Core.Catalog;
using ApexRig.Core.Engine;
using ApexRig.Core.Tests.Fakes;

namespace ApexRig.Core.Tests.Engine;

public class RegistryHandlerTests
{
    private const string P = @"SOFTWARE\ApexRigTest";
    private readonly FakeRegistry _reg = new();
    private readonly ActionDispatcher _h;

    public RegistryHandlerTests() => _h = new ActionDispatcher(_reg, new FakeServices(), new FakeTasks());

    private static RegistrySetAction Set(RegistryValue v, RegistryValue? def = null) => new(RegHive.Machine, P, "N", v, def);
    private static readonly RegistryValue Dw0 = new(RegKind.DWord, 0u);

    [Fact]
    public void Detect_applied_when_value_matches()
    {
        _reg.Seed(RegHive.Machine, P, "N", Dw0);
        _h.Detect(Set(Dw0)).ShouldBe(ActionState.Applied);
    }

    [Fact]
    public void Detect_not_applied_when_absent() => _h.Detect(Set(Dw0)).ShouldBe(ActionState.NotApplied);

    [Fact]
    public void Detect_not_applied_when_same_data_different_kind()
    {
        _reg.Seed(RegHive.Machine, P, "N", new RegistryValue(RegKind.String, "0"));
        _h.Detect(Set(Dw0)).ShouldBe(ActionState.NotApplied);
    }

    [Fact]
    public void Capture_then_apply_then_restore_returns_to_absent()
    {
        var a = Set(Dw0);
        var snap = _h.Capture(a);
        _h.Apply(a);
        _reg.Read(RegHive.Machine, P, "N").ShouldBe(Dw0);
        _h.Restore(snap);
        _reg.Read(RegHive.Machine, P, "N").ShouldBeNull();
    }

    [Fact]
    public void Restore_preserves_original_kind()
    {
        var original = new RegistryValue(RegKind.String, "0");
        _reg.Seed(RegHive.Machine, P, "N", original);
        var a = Set(Dw0);
        var snap = _h.Capture(a);
        _h.Apply(a);
        _h.Restore(snap);
        _reg.Read(RegHive.Machine, P, "N").ShouldBe(original);
    }

    [Fact]
    public void RegistryDelete_restore_recreates_value_with_original_kind_and_data()
    {
        var original = new RegistryValue(RegKind.MultiString, new[] { "a", "b" });
        _reg.Seed(RegHive.User, P, "M", original);
        var a = new RegistryDeleteAction(RegHive.User, P, "M", original);
        _h.Detect(a).ShouldBe(ActionState.NotApplied);
        var snap = _h.Capture(a);
        _h.Apply(a);
        _reg.Read(RegHive.User, P, "M").ShouldBeNull();
        _h.Detect(a).ShouldBe(ActionState.Applied);
        _h.Restore(snap);
        _reg.Read(RegHive.User, P, "M").ShouldBe(original);
    }

    [Fact]
    public void ApplyDefault_with_null_default_deletes()
    {
        _reg.Seed(RegHive.Machine, P, "N", Dw0);
        _h.ApplyDefault(Set(Dw0));
        _reg.Read(RegHive.Machine, P, "N").ShouldBeNull();
    }

    [Fact]
    public void ApplyDefault_with_value_default_writes_it()
    {
        var def = new RegistryValue(RegKind.DWord, 1u);
        _h.ApplyDefault(Set(Dw0, def));
        _reg.Read(RegHive.Machine, P, "N").ShouldBe(def);
    }

    [Fact]
    public void Snapshot_json_roundtrip_preserves_binary_and_multistring()
    {
        ActionSnapshot[] snaps =
        [
            new RegistrySnapshot(RegHive.Machine, P, "B", new RegistryValue(RegKind.Binary, new byte[] { 1, 255 })),
            new RegistrySnapshot(RegHive.User, P, "M", new RegistryValue(RegKind.MultiString, new[] { "a", "b" })),
            new RegistrySnapshot(RegHive.Machine, P, "Q", new RegistryValue(RegKind.QWord, ulong.MaxValue)),
            new RegistrySnapshot(RegHive.Machine, P, "D", new RegistryValue(RegKind.DWord, uint.MaxValue)),
            new RegistrySnapshot(RegHive.Machine, P, "S", new RegistryValue(RegKind.ExpandString, "%X%")),
            new RegistrySnapshot(RegHive.Machine, P, "None", null),
            new ServiceSnapshot("Svc", ServiceStart.AutomaticDelayed),
            new TaskSnapshot(@"\T", true),
        ];
        foreach (var s in snaps)
        {
            var json = JsonSerializer.Serialize(s, SnapshotJson.Options);
            JsonSerializer.Deserialize<ActionSnapshot>(json, SnapshotJson.Options).ShouldBe(s);
        }
    }

    [Fact]
    public void RegistryValue_equality_compares_arrays_by_content()
    {
        new RegistryValue(RegKind.Binary, new byte[] { 1, 2 }).ShouldBe(new RegistryValue(RegKind.Binary, new byte[] { 1, 2 }));
        new RegistryValue(RegKind.Binary, new byte[] { 1, 2 }).ShouldNotBe(new RegistryValue(RegKind.Binary, new byte[] { 1, 3 }));
        new RegistryValue(RegKind.MultiString, new[] { "a" }).ShouldBe(new RegistryValue(RegKind.MultiString, new[] { "a" }));
        new RegistryValue(RegKind.DWord, 0u).ShouldNotBe(new RegistryValue(RegKind.QWord, 0ul));
    }
}
