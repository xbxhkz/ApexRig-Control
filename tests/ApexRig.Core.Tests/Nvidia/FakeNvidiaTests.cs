using ApexRig.Core.Platform;
using ApexRig.Core.Tests.Fakes;

namespace ApexRig.Core.Tests.Nvidia;

public class FakeNvidiaTests
{
    private readonly FakeNvidia _nv = new();

    [Fact]
    public void Read_unset_reports_not_set()
    {
        _nv.Read(FakeNvidia.Global, 0x10835002).ShouldBe((null, false));
        _nv.IsAvailable.ShouldBeTrue();
        _nv.GlobalProfileName().ShouldBe("Base Profile");
    }

    [Fact]
    public void Write_then_read()
    {
        _nv.Write(FakeNvidia.Global, 0x10835002, 60);
        _nv.Read(FakeNvidia.Global, 0x10835002).ShouldBe((60u, true));
        _nv.Settings(FakeNvidia.Global).ShouldContain(s => s.Id == 0x10835002 && s.Value == 60 && s.IsSet);
        _nv.Calls.ShouldContain("write Base Profile 0x10835002=60");
    }

    [Fact]
    public void Unset_removes()
    {
        _nv.Write(FakeNvidia.Global, 0x10835002, 60);
        _nv.Unset(FakeNvidia.Global, 0x10835002);
        _nv.Read(FakeNvidia.Global, 0x10835002).ShouldBe((null, false));
    }

    [Fact]
    public void Missing_profile_reads_null_and_write_throws()
    {
        _nv.Read("No Such Game", 1).ShouldBeNull();
        Should.Throw<InvalidOperationException>(() => _nv.Write("No Such Game", 1, 1));
        Should.Throw<InvalidOperationException>(() => _nv.Unset("No Such Game", 1));
    }

    [Fact]
    public void Profile_names_are_case_sensitive_like_the_driver()
    {
        _nv.Read("base profile", 7).ShouldBeNull();
        Should.Throw<InvalidOperationException>(() => _nv.Write("base profile", 7, 1));
    }

    [Fact]
    public void Predefined_values_read_as_not_user_set_and_return_after_unset()
    {
        _nv.Predefined["Cyberpunk 2077"] = new() { [0x10835002] = 90 };
        _nv.Read("Cyberpunk 2077", 0x10835002).ShouldBe((90u, false));
        _nv.Settings("Cyberpunk 2077").ShouldContain(s => s.Id == 0x10835002 && !s.IsSet && s.Value == 90);
        _nv.Write("Cyberpunk 2077", 0x10835002, 60);
        _nv.Read("Cyberpunk 2077", 0x10835002).ShouldBe((60u, true));
        _nv.Unset("Cyberpunk 2077", 0x10835002);
        _nv.Read("Cyberpunk 2077", 0x10835002).ShouldBe((90u, false));
    }

    [Fact]
    public void No_nvidia_is_unavailable_and_reads_nothing()
    {
        var n = NoNvidia.Instance;
        n.IsAvailable.ShouldBeFalse();
        n.UnavailableReason.ShouldNotBeNullOrWhiteSpace();
        n.Profiles().ShouldBeEmpty();
        n.Read("Base Profile", 1).ShouldBeNull();
        Should.Throw<InvalidOperationException>(() => n.Write("Base Profile", 1, 1));
    }
}
