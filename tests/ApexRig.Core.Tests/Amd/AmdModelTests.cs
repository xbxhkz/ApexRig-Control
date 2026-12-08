using ApexRig.Core.Platform;
using static ApexRig.Core.Platform.AmdFeature;

namespace ApexRig.Core.Tests.Amd;

public class AmdModelTests
{
    [Fact]
    public void Group_links_antilag_chill_boost()
    {
        AmdFeatures.Group(Chill).ShouldBe([AntiLag, Chill, Boost], ignoreOrder: true);
        AmdFeatures.Group(AntiLag).ShouldBe([AntiLag, Chill, Boost], ignoreOrder: true);
        AmdFeatures.Group(Tessellation).ShouldBe([Tessellation]);
    }

    [Fact]
    public void Fields_known_for_every_feature()
    {
        foreach (var f in Enum.GetValues<AmdFeature>()) AmdFeatures.Fields(f).ShouldNotBeEmpty(f.ToString());
        AmdFeatures.Fields(Chill).ShouldBe(["enabled", "minFps", "maxFps"]);
    }

    [Theory]
    [InlineData(@"C:\Games\Game.EXE")]
    [InlineData("game.exe")]
    [InlineData("GAME.exe")]
    public void Normalize_exe(string input) => AmdExe.Normalize(input).ShouldBe("game.exe");

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(@"C:\Games\")]
    public void Normalize_rejects_empty(string input) => Should.Throw<ArgumentException>(() => AmdExe.Normalize(input));

    [Fact]
    public void Feature_state_value_equality()
    {
        var a = new AmdFeatureState(Chill, new Dictionary<string, int> { ["enabled"] = 1, ["minFps"] = 30, ["maxFps"] = 144 });
        var b = new AmdFeatureState(Chill, new Dictionary<string, int> { ["maxFps"] = 144, ["minFps"] = 30, ["enabled"] = 1 });
        a.ShouldBe(b);
        a.GetHashCode().ShouldBe(b.GetHashCode());
        a.ShouldNotBe(b with { Values = new Dictionary<string, int> { ["enabled"] = 0, ["minFps"] = 30, ["maxFps"] = 144 } });
    }

    [Fact]
    public void No_objects_are_unavailable_with_reason()
    {
        NoAmdSettings.Instance.IsAvailable.ShouldBeFalse();
        NoAmdSettings.Instance.UnavailableReason.ShouldNotBeNullOrWhiteSpace();
        NoAmdSettings.Instance.IsSupported(Chill).ShouldBeFalse();
        Should.Throw<InvalidOperationException>(() => NoAmdSettings.Instance.Read(Chill));
        Should.Throw<InvalidOperationException>(() => NoAmdSettings.Instance.Write(new AmdFeatureState(Chill, new Dictionary<string, int>())));
        Should.Throw<InvalidOperationException>(() => NoAmdSettings.Instance.ResetShaderCache());

        NoAmdProfiles.Instance.IsAvailable.ShouldBeFalse();
        NoAmdProfiles.Instance.UnavailableReason.ShouldNotBeNullOrWhiteSpace();
        NoAmdProfiles.Instance.Profiles().ShouldBeEmpty();
        NoAmdProfiles.Instance.ProfileFor("game.exe").ShouldBeNull();
        Should.Throw<InvalidOperationException>(() => NoAmdProfiles.Instance.WriteProperty("p", "x", "1"));
        Should.Throw<InvalidOperationException>(() => NoAmdProfiles.Instance.CreateProfile("p", "game.exe"));

        NoAmdAdapter.Instance.IsPresent.ShouldBeFalse();
        NoAmdAdapter.Instance.UmdKeyPath.ShouldBeNull();
        NoAmdAdapter.Instance.UmdValues().ShouldBeEmpty();
    }
}
