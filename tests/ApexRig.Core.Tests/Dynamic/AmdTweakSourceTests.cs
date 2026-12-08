using System.Text.Json;
using ApexRig.Core.Amd;
using ApexRig.Core.Catalog;
using ApexRig.Core.Dynamic;
using ApexRig.Core.Platform;
using ApexRig.Core.Tests.Fakes;
using static ApexRig.Core.Platform.AmdFeature;
using static ApexRig.Core.Tests.Fakes.FakeAmdSettings;

namespace ApexRig.Core.Tests.Dynamic;

public sealed class AmdTweakSourceTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("apexrig-amd-").FullName;
    private readonly FakeAmdSettings _amd = new();
    private readonly FakeAmdProfiles _profiles = new();
    private readonly FakeAmdAdapter _adapter = new();
    private static readonly AmdProfileProperty Aniso = new(AnisotropicFiltering, "level", "AnisoDegree",
        new Dictionary<int, string> { [2] = "2", [16] = "16" }, ["https://a", "https://b"]);
    private string File => Path.Combine(_dir, "amd-requests.json");

    public void Dispose() => Directory.Delete(_dir, true);

    private AmdTweakSource Source(bool persist = false, IAmdProfiles? profiles = null) =>
        new(_amd, profiles ?? _profiles, _adapter, AmdCatalog.LoadCurated(), [Aniso], AmdCatalog.LoadUmdNames(),
            persist ? new DynamicRequestFile(File) : null);

    [Fact]
    public void Game_id_ignores_case_and_path() =>
        AmdTweakSource.GameId(@"C:\X\Game.EXE").ShouldBe(AmdTweakSource.GameId("game.exe"));

    [Fact]
    public void New_game_gets_create_action_first()
    {
        var s = Source();
        s.RequestGame(@"C:\Games\Game.exe", AnisotropicFiltering, "level", 16);
        var t = s.Generate().Single();
        t.Id.ShouldBe(AmdTweakSource.GameId("game.exe"));
        t.Tier.ShouldBe(Tier.Advanced);
        t.Actions.ShouldBe([new AmdProfileCreateAction("game.exe", "ApexRig: game.exe"), new AmdPropertyAction("ApexRig: game.exe", "AnisoDegree", "16")]);
    }

    [Fact]
    public void Apexrig_profile_keeps_create_action_after_apply()
    {
        _profiles.Add("ApexRig: game.exe", false, "game.exe");
        var s = Source();
        s.RequestGame("game.exe", AnisotropicFiltering, "level", 16);
        s.Generate().Single().Actions[0].ShouldBe(new AmdProfileCreateAction("game.exe", "ApexRig: game.exe"));
    }

    [Fact]
    public void Existing_profile_edited_in_place()
    {
        _profiles.Add("Cyberpunk 2077", true, "Cyberpunk2077.exe");
        var s = Source();
        s.RequestGame("cyberpunk2077.exe", AnisotropicFiltering, "level", 2);
        s.RequestGameReset("cyberpunk2077.exe", AnisotropicFiltering, "level");
        s.Generate().Single().Actions.ShouldBe([new AmdPropertyAction("Cyberpunk 2077", "AnisoDegree", null)]);
    }

    [Fact]
    public void Game_field_without_property_rejected() =>
        Should.Throw<ArgumentException>(() => Source().RequestGame("game.exe", Chill, "enabled", 1));

    [Fact]
    public void Feature_request_generates_one_tweak()
    {
        var s = Source();
        var target = S(Chill, ("enabled", 1), ("minFps", 30), ("maxFps", 144));
        s.RequestFeature(target);
        var t = s.Generate().Single();
        t.Id.ShouldBe("amd.global.chill");
        t.Category.ShouldBe(AmdTweakSource.Category);
        t.Restart.ShouldBe(RestartKind.None);
        t.Tier.ShouldBe(AmdCatalog.LoadCurated().Single(c => c.Feature == Chill).Tier);
        t.Actions.ShouldBe([new AmdFeatureAction(target)]);
    }

    [Fact]
    public void Feature_with_unknown_field_rejected() =>
        Should.Throw<ArgumentException>(() => Source().RequestFeature(S(Chill, ("enabled", 1), ("turbo", 9))));

    [Fact]
    public void Umd_request_is_registry_set_reboot_critical()
    {
        var s = Source();
        var v = new RegistryValue(RegKind.Binary, AmdCatalog.Utf16("2"));
        s.RequestUmd("TFQ", v);
        var t = s.Generate().Single();
        t.Id.ShouldBe(AmdTweakSource.UmdId("tfq"));
        t.Tier.ShouldBe(Tier.Critical);
        t.Restart.ShouldBe(RestartKind.Reboot);
        t.Recovery.ShouldNotBeNullOrWhiteSpace();
        t.Actions.ShouldBe([new RegistrySetAction(RegHive.Machine, FakeAmdAdapter.Path, "TFQ", v, null)]);
    }

    [Fact]
    public void Requests_persist_capped_and_revalidated()
    {
        var entries = Enumerable.Range(0, 501).Select(i => new AmdTweakSource.PersistedRequest("umd", null, null, null, null, null, $"V{i}", "DWord", "1"))
            .Append(new AmdTweakSource.PersistedRequest("game", null, null, "", "AnisotropicFiltering", null, null, null, null))
            .Append(new AmdTweakSource.PersistedRequest("feature", "Turbo", new Dictionary<string, int> { ["enabled"] = 1 }, null, null, null, null, null, null));
        System.IO.File.WriteAllText(File, JsonSerializer.Serialize(entries));
        Source(persist: true).Generate().Count.ShouldBe(AmdTweakSource.MaxRequests);
    }

    [Fact]
    public void Requests_survive_restart()
    {
        var s = Source(persist: true);
        s.RequestFeature(S(AntiLag, ("enabled", 1)));
        s.RequestGame("game.exe", AnisotropicFiltering, "level", 16);
        s.RequestUmd("TFQ", new RegistryValue(RegKind.Binary, AmdCatalog.Utf16("2")));
        var again = Source(persist: true).Generate().Select(t => t.Id).ToList();
        again.ShouldBe(["amd.global.antilag", AmdTweakSource.GameId("game.exe"), AmdTweakSource.UmdId("TFQ")], ignoreOrder: true);
    }

    [Fact]
    public void Cap_enforced_on_new_requests()
    {
        var s = Source();
        for (var i = 0; i < AmdTweakSource.MaxRequests; i++) s.RequestUmd($"V{i}", new RegistryValue(RegKind.DWord, 1u));
        Should.Throw<InvalidOperationException>(() => s.RequestUmd("one-more", new RegistryValue(RegKind.DWord, 1u)));
    }

    [Fact]
    public void Unavailable_backend_generates_nothing_for_it()
    {
        var s = Source(profiles: NoAmdProfiles.Instance);
        s.RequestFeature(S(AntiLag, ("enabled", 1)));
        s.Generate().Select(t => t.Id).ShouldBe(["amd.global.antilag"]);
        Should.Throw<InvalidOperationException>(() => s.RequestGame("game.exe", AnisotropicFiltering, "level", 16));
    }

    [Fact]
    public void Forget_removes_request()
    {
        var s = Source();
        s.RequestFeature(S(AntiLag, ("enabled", 1)));
        s.Forget("amd.global.antilag");
        s.Generate().ShouldBeEmpty();
    }
}
