using ApexRig.Core.Catalog;
using ApexRig.Core.Dynamic;
using ApexRig.Core.Engine;
using ApexRig.Core.Nvidia;
using ApexRig.Core.Platform;
using ApexRig.Core.Tests.Fakes;

namespace ApexRig.Core.Tests.Dynamic;

public sealed class NvidiaTweakSourceTests : IDisposable
{
    private const string G = FakeNvidia.Global;
    private const uint Pstate = 0x1057EB71;      // curated: Power management mode
    private const uint Hidden = 0x10835000;      // name table only (Profile Inspector): Ultra Low Latency - Enabled
    private const uint Mystery = 0x7EADBEEF;     // nowhere

    private readonly string _dir = Directory.CreateTempSubdirectory("apexrig-nv").FullName;
    private readonly FakeNvidia _nv = new();

    private NvidiaTweakSource Source(bool persist = false) => new(_nv, NvidiaCurated.LoadEmbedded(), NvidiaSettingNames.LoadEmbedded(),
        persist ? new DynamicRequestFile(Path.Combine(_dir, "nvidia-requests.json")) : null);

    public void Dispose() => Directory.Delete(_dir, true);

    [Fact]
    public void Request_generates_tweak_with_action()
    {
        var s = Source();
        s.Request(G, Pstate, 1);
        var t = s.Generate().ShouldHaveSingleItem();
        t.Id.ShouldBe(NvidiaTweakSource.IdFor(G, Pstate));
        t.Id.ShouldMatch(@"^nvidia\.[0-9a-f]{10}\.1057eb71$");
        t.Category.ShouldBe("NVIDIA driver settings");
        t.Title.ShouldBe("Base Profile: Power management mode → Prefer maximum performance");
        t.Tier.ShouldBe(Tier.Safe);
        t.Actions.ShouldHaveSingleItem().ShouldBe(new NvidiaSettingAction(G, Pstate, 1));
    }

    [Fact]
    public void Ids_are_stable_and_distinguish_profiles_differing_only_in_case() =>
        NvidiaTweakSource.IdFor("kenshi", Pstate).ShouldNotBe(NvidiaTweakSource.IdFor("Kenshi", Pstate));

    [Fact]
    public void Case_only_duplicate_profiles_stay_separate()
    {
        // Review I1: real drivers ship 'Kenshi' and 'kenshi' as two profiles.
        _nv.Values["Kenshi"] = [];
        _nv.Values["kenshi"] = [];
        var s = Source();
        s.Request("Kenshi", Pstate, 1);
        s.Request("kenshi", Pstate, 5);
        var actions = s.Generate().Select(t => (NvidiaSettingAction)t.Actions[0]).ToList();
        actions.ShouldBe([new NvidiaSettingAction("Kenshi", Pstate, 1), new NvidiaSettingAction("kenshi", Pstate, 5)], ignoreOrder: true);
    }

    [Fact]
    public void Odd_profile_names_roundtrip_through_persistence()
    {
        var odd = "Pokémon™ \"Quotes\" \\ back";
        var longName = new string('x', 2047);
        _nv.Values[odd] = [];
        _nv.Values[longName] = [];
        var s = Source(persist: true);
        s.Request(odd, Pstate, 1);
        s.Request(longName, Pstate, 1);
        Should.Throw<ArgumentException>(() => s.Request(new string('y', 2048), Pstate, 1));

        var reloaded = Source(persist: true).Generate();
        reloaded.Select(t => t.Id).ShouldBe([NvidiaTweakSource.IdFor(odd, Pstate), NvidiaTweakSource.IdFor(longName, Pstate)], ignoreOrder: true);
        reloaded.Single(t => t.Id == NvidiaTweakSource.IdFor(odd, Pstate)).Title.ShouldStartWith(odd + ": ");
    }

    [Fact]
    public void Removed_profile_drops_tweak_and_revert_is_skipped()
    {
        var s = Source();
        s.Request("Cyberpunk 2077", Pstate, 1);
        var id = s.Generate().Single().Id;
        _nv.Values.Remove("Cyberpunk 2077");
        s.Generate().ShouldBeEmpty();

        var set = new ChangeSet();
        set.Set(id, ChangeKind.Revert);
        var plan = new BatchPlanner(new TweakCatalog(s.Generate()), new Dictionary<string, TweakStatus>()).Plan(set);
        plan.Blocking.ShouldBeEmpty();
        var skipped = plan.Skipped.ShouldHaveSingleItem();
        skipped.TweakId.ShouldBe(id);
        // Review I5: a plain message, not a raw id blaming the app version.
        skipped.Message.ShouldContain("NVIDIA profile");
        skipped.Message.ShouldContain("restore point");
        skipped.Message.ShouldNotContain("version");
        skipped.Message.ShouldNotContain("nvidia.");
    }

    [Fact]
    public void Request_for_missing_profile_throws() =>
        Should.Throw<InvalidOperationException>(() => Source().Request("No Such Game", Pstate, 1));

    [Fact]
    public void Unset_request_generates_unset_action()
    {
        _nv.Write(G, Pstate, 1);
        var s = Source();
        s.RequestUnset(G, Pstate);
        var t = s.Generate().ShouldHaveSingleItem();
        t.Title.ShouldEndWith("→ driver default");
        t.Actions.ShouldHaveSingleItem().ShouldBe(new NvidiaUnsetAction(G, Pstate));
    }

    [Fact]
    public void Requests_matching_current_state_with_no_earlier_request_create_nothing()
    {
        _nv.Write(G, Pstate, 1);
        var s = Source();
        s.Request(G, Pstate, 1);
        s.RequestUnset(G, Hidden);
        s.Generate().ShouldBeEmpty();
    }

    [Fact]
    public void Non_dword_setting_rejected()
    {
        _nv.Values[G][0x12345678] = 0;
        _nv.StringSettings.Add(0x12345678);
        Should.Throw<ArgumentException>(() => Source().Request(G, 0x12345678, 1));
    }

    [Fact]
    public void Unset_text_setting_rejected()
    {
        // Review I2: a text setting the profile doesn't set must not be staged as a number.
        _nv.Available.Add(new NvidiaAvailableSetting(0x10354FF8, "List of Universal GPU ids", [], NvidiaSettingType.String));
        Should.Throw<ArgumentException>(() => Source().Request(G, 0x10354FF8, 1));
    }

    [Fact]
    public void Unset_setting_of_unknown_type_rejected()
    {
        Should.Throw<ArgumentException>(() => Source().Request(G, Mystery, 1));
    }

    [Fact]
    public void Requests_are_capped()
    {
        // Review I4: requests never expire, so their number must be bounded.
        var s = Source();
        for (uint i = 0; i < NvidiaTweakSource.MaxRequests; i++) { _nv.Values[G][0x20000000 + i] = 0; s.Request(G, 0x20000000 + i, 1); }
        _nv.Values[G][0x2FFFFFFF] = 0;
        Should.Throw<InvalidOperationException>(() => s.Request(G, 0x2FFFFFFF, 1)).Message.ShouldContain("too many", Case.Insensitive);
        s.Request(G, 0x20000000, 2);   // replacing an existing request is still fine
    }

    [Fact]
    public void Persisted_hostile_entries_dropped()
    {
        File.WriteAllText(Path.Combine(_dir, "nvidia-requests.json"),
            $$"""[{"Profile":"","SettingId":1,"Value":1},{"Profile":"{{new string('z', 3000)}}","SettingId":1,"Value":1},""" +
            """{"Profile":"Base Profile","SettingId":274197361,"Value":1}]""");
        Source(persist: true).Generate().ShouldHaveSingleItem().Id.ShouldBe(NvidiaTweakSource.IdFor(G, Pstate));
    }

    [Fact]
    public void Generated_tweaks_pass_CatalogValidator()
    {
        var s = Source();
        s.Request(G, Pstate, 1);
        s.Request(G, Hidden, 1);
        s.Request("Cyberpunk 2077", 0x000F00BA, 1);   // rBAR: critical
        _nv.Write(G, Mystery, 3);
        s.RequestUnset(G, Mystery);
        var tweaks = s.Generate();
        tweaks.Count.ShouldBe(4);
        tweaks.Single(t => t.Id.EndsWith("000f00ba")).Tier.ShouldBe(Tier.Critical);
        CatalogValidator.Validate(new TweakCatalog(tweaks), KnownConditions.All).Select(e => $"{e.TweakId} {e.Rule}").ShouldBeEmpty();
    }

    [Fact]
    public void Names_fall_back_curated_driver_table_unknown()
    {
        _nv.Available.Add(new NvidiaAvailableSetting(0x00ABCDEF, "Driver-named setting", []));
        var s = Source();
        s.Request(G, Pstate, 5);
        s.Request(G, 0x00ABCDEF, 2);
        s.Request(G, Hidden, 1);
        _nv.Write(G, Mystery, 3);   // known DWORD only because the profile sets it
        s.Request(G, Mystery, 9);
        var titles = s.Generate().ToDictionary(t => t.Actions[0] switch { NvidiaSettingAction a => a.SettingId, NvidiaUnsetAction u => u.SettingId, _ => 0u }, t => t.Title);
        titles[Pstate].ShouldBe("Base Profile: Power management mode → Optimal performance");
        titles[0x00ABCDEF].ShouldBe("Base Profile: Driver-named setting → 0x00000002");
        titles[Hidden].ShouldBe("Base Profile: Ultra Low Latency - Enabled → On");
        titles[Mystery].ShouldBe("Base Profile: Unknown setting 0x7EADBEEF → 0x00000009");
    }
}
