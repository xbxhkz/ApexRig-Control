using ApexRig.Windows;

namespace ApexRig.Integration;

public class PowerAccessTests
{
    private static readonly Guid Balanced = Guid.Parse("381b4222-f694-41f0-9685-ff5bb260df2e");
    private static readonly Guid ProcSub = Guid.Parse("54533251-82be-4824-96c1-47b60b740d00");
    private static readonly Guid MinState = Guid.Parse("893dee8e-2bef-41e0-89c6-b55d0929964c");
    private static readonly Guid UsbSub = Guid.Parse("2a737441-1930-4402-8d77-b2bebba308a3");
    private static readonly Guid UsbSuspend = Guid.Parse("48e6b7a6-50f5-4782-a5d4-53bb8f07e226");

    [Fact]
    public void Schemes_include_balanced_and_exactly_one_active()
    {
        Gate.Vm();
        var schemes = new PowerAccess().Schemes();
        schemes.ShouldContain(s => s.Id == Balanced);
        schemes.Count(s => s.IsActive).ShouldBe(1);
        schemes.ShouldAllBe(s => !string.IsNullOrWhiteSpace(s.Name));
    }

    [Fact]
    public void Read_min_processor_state_on_active_is_0_to_100()
    {
        Gate.Vm();
        var p = new PowerAccess();
        var v = p.Read(p.ActiveScheme(), ProcSub, MinState);
        v.ShouldNotBeNull();
        v.Value.Ac.ShouldBeLessThanOrEqualTo(100u);
        v.Value.Dc.ShouldBeLessThanOrEqualTo(100u);
    }

    [Fact]
    public void Range_of_min_processor_state_is_percent()
    {
        Gate.Vm();
        var r = new PowerAccess().Range(ProcSub, MinState);
        r.ShouldNotBeNull();
        r.Max.ShouldBe(100u);
        r.Unit.ShouldContain("%");
    }

    [Fact]
    public void Choice_setting_lists_possible_values()
    {
        Gate.Vm();
        new PowerAccess().Range(UsbSub, UsbSuspend)!.PossibleValues.Count.ShouldBe(2);
    }

    [Fact]
    public void Missing_setting_reads_null()
    {
        Gate.Vm();
        var p = new PowerAccess();
        p.Read(p.ActiveScheme(), ProcSub, Guid.NewGuid()).ShouldBeNull();
        p.Read(Guid.NewGuid(), ProcSub, MinState).ShouldBeNull();
    }

    [Fact]
    public void Duplicate_write_read_rename_delete_roundtrip()
    {
        Gate.VmAdmin();
        var p = new PowerAccess();
        var copy = p.Duplicate(Balanced, "ApexRig integration test");
        try
        {
            p.Write(copy, UsbSub, UsbSuspend, 0, 1);
            p.Read(copy, UsbSub, UsbSuspend).ShouldBe((0u, 1u));
            p.Rename(copy, "ApexRig integration test (renamed)");
            p.Schemes().Single(s => s.Id == copy).Name.ShouldBe("ApexRig integration test (renamed)");
        }
        finally { p.Delete(copy); }
        p.Schemes().ShouldNotContain(s => s.Id == copy);
    }
}
