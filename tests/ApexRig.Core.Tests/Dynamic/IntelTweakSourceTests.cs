using ApexRig.Core.Catalog;
using ApexRig.Core.Dynamic;
using ApexRig.Core.Intel;
using ApexRig.Core.Platform;
using ApexRig.Core.Tests.Fakes;
using static ApexRig.Core.Platform.IntelFeature;

namespace ApexRig.Core.Tests.Dynamic;

public sealed class IntelTweakSourceTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("apexrig-intel-").FullName;
    private readonly FakeIntelSettings _intel = new();
    private readonly FakeIntelAdapter _adapter = new();
    private string File => Path.Combine(_dir, "intel-requests.json");

    public void Dispose() => Directory.Delete(_dir, true);

    private IntelTweakSource Source(bool persist = false) =>
        new(_intel, _adapter, IntelCatalog.LoadCurated(), IntelCatalog.LoadRawNames(), persist ? new DynamicRequestFile(File) : null);

    [Fact]
    public void Game_id_ignores_case_and_path() =>
        IntelTweakSource.GameId(@"C:\X\Game.EXE").ShouldBe(IntelTweakSource.GameId("game.exe"));

    [Fact]
    public void Invalid_exe_rejected_before_any_call()
    {
        Should.Throw<ArgumentException>(() => Source().RequestGame("game.bat", Anisotropic, 4));
        _intel.Calls.ShouldBeEmpty();
    }

    [Fact]
    public void Global_request_is_curated_tier_no_restart()
    {
        var s = Source();
        s.RequestFeature(Cmaa, 1);
        var t = s.Generate().Single();
        t.Id.ShouldBe("intel.global.cmaa");
        t.Category.ShouldBe(IntelTweakSource.Category);
        t.Tier.ShouldBe(IntelCatalog.LoadCurated().Single(c => c.Feature == Cmaa).Tier);
        t.Restart.ShouldBe(RestartKind.None);
        t.Actions.ShouldBe([new IntelFeatureAction(Cmaa, null, 1)]);
    }

    [Fact]
    public void Out_of_range_value_refused()
    {
        _intel.Info[SharpeningFilter] = _intel.Info[SharpeningFilter] with { Max = 100 };
        Should.Throw<ArgumentException>(() => Source().RequestFeature(SharpeningFilter, 101));
        _intel.Info[LowLatency] = _intel.Info[LowLatency] with { Choices = [0, 1] };
        Should.Throw<ArgumentException>(() => Source().RequestFeature(LowLatency, 2));
    }

    [Fact]
    public void New_game_with_switch_and_removable_entry()
    {
        _intel.PerAppNeedsSwitch = true;
        var s = Source();
        s.RequestGame(@"C:\Games\Game.exe", Anisotropic, 16);
        var t = s.Generate().Single();
        t.Id.ShouldBe(IntelTweakSource.GameId("game.exe"));
        t.Tier.ShouldBe(Tier.Advanced);
        t.Restart.ShouldBe(RestartKind.None);
        t.Actions.ShouldBe([new IntelPerAppSwitchAction(), new IntelAppEntryAction("game.exe"), new IntelFeatureAction(Anisotropic, "game.exe", 16)]);
        t.Description.ShouldContain(IntelTweakSource.SwitchNote);
        t.Description.ShouldNotContain("rather than removing");
    }

    [Fact]
    public void Entry_action_kept_after_apply_so_revert_matches()
    {
        var s = Source();
        s.RequestGame("game.exe", Anisotropic, 16);
        var before = s.Generate().Single().Actions;
        _intel.Write(Anisotropic, "game.exe", 16);   // the apply created the entry
        s.Generate().Single().Actions.ShouldBe(before);
    }

    [Fact]
    public void New_game_not_removable_says_pinned()
    {
        _intel.CanRemoveApp = false;
        _intel.Global[Anisotropic] = 2;
        var s = Source();
        s.RequestGame("game.exe", Anisotropic, 16);
        var label = IntelCatalog.LoadCurated().Single(c => c.Feature == Anisotropic).ValueLabels.GetValueOrDefault(2) ?? "2";
        s.Generate().Single().Description.ShouldContain(string.Format(IntelTweakSource.PinnedRevertNote, $"Anisotropic filtering {label}"),
            Case.Insensitive);
    }

    [Fact]
    public void Existing_entry_no_entry_action()
    {
        _intel.PerApp["game.exe"] = new() { [Cmaa] = 0 };
        var s = Source();
        s.RequestGame("game.exe", Anisotropic, 16);
        s.Generate().Single().Actions.ShouldBe([new IntelFeatureAction(Anisotropic, "game.exe", 16)]);
    }

    [Fact]
    public void Non_per_app_feature_refused_for_game()
    {
        _intel.Info[EnduranceGaming] = _intel.Info[EnduranceGaming] with { PerApp = false };
        Should.Throw<ArgumentException>(() => Source().RequestGame("game.exe", EnduranceGaming, 1));
    }

    [Fact]
    public void Raw_request_is_registry_set_reboot_critical()
    {
        var s = Source();
        var v = new RegistryValue(RegKind.DWord, 1u);
        s.RequestRaw("SomeValue", v);
        var t = s.Generate().Single();
        t.Id.ShouldBe(IntelTweakSource.RawId("somevalue"));
        t.Tier.ShouldBe(Tier.Critical);
        t.Restart.ShouldBe(RestartKind.Reboot);
        t.Actions.ShouldBe([new RegistrySetAction(RegHive.Machine, FakeIntelAdapter.Path, "SomeValue", v, null)]);
    }

    [Fact]
    public void Raw_request_refused_without_adapter_key()
    {
        _adapter.IsPresent = false;
        Should.Throw<InvalidOperationException>(() => Source().RequestRaw("SomeValue", new RegistryValue(RegKind.DWord, 1u)));
    }

    [Fact]
    public void Requests_persist_capped_and_revalidated()
    {
        var entries = Enumerable.Range(0, 501).Select(i => new IntelTweakSource.PersistedRequest("raw", null, null, null, null, $"V{i}", "DWord", "1"))
            .Append(new IntelTweakSource.PersistedRequest("game", "Anisotropic", "game.bat", 4, true, null, null, null))
            .Append(new IntelTweakSource.PersistedRequest("feature", "Turbo", null, 1, null, null, null, null));
        new DynamicRequestFile(File).Save(entries);
        Source(persist: true).Generate().Count.ShouldBe(IntelTweakSource.MaxRequests);

        System.IO.File.Delete(File);
        var s = Source(persist: true);
        s.RequestFeature(Cmaa, 1);
        s.RequestGame("game.exe", Anisotropic, 16);
        var ids = s.Generate().Select(t => t.Id).ToList();
        var again = Source(persist: true).Generate();
        again.Select(t => t.Id).ShouldBe(ids);
        again.Single(t => t.Id == IntelTweakSource.GameId("game.exe")).Actions.ShouldContain(new IntelAppEntryAction("game.exe"));
    }

    [Fact]
    public void Forget_drops_the_request()
    {
        var s = Source();
        s.RequestGame("game.exe", Anisotropic, 16);
        s.Forget(IntelTweakSource.GameId("game.exe"));
        s.Generate().ShouldBeEmpty();
    }

    [Fact]
    public void Unavailable_settings_generate_no_feature_tweaks_raw_still_works()
    {
        var s = Source();
        s.RequestFeature(Cmaa, 1);
        s.RequestGame("game.exe", Anisotropic, 16);
        s.RequestRaw("SomeValue", new RegistryValue(RegKind.DWord, 1u));
        _intel.IsAvailable = false;
        s.Generate().Select(t => t.Id).ShouldBe([IntelTweakSource.RawId("somevalue")]);
        Should.Throw<InvalidOperationException>(() => s.RequestFeature(Cmaa, 0));
    }

    [Fact]
    public void Unreadable_conflicts_warned_in_preview()
    {
        // Real IGCL: Frame limit conflicts with Endurance Gaming and Frame Pacing, which are custom-struct features ApexRig
        // can't read, so undo can't turn them back on. The preview must say so.
        _intel.Info[FrameLimit] = _intel.Info[FrameLimit] with { Conflicts = [FramePacing, EnduranceGaming] };
        _intel.Unsupported.Add(FramePacing);
        _intel.Unsupported.Add(EnduranceGaming);
        var s = Source();
        s.RequestFeature(FrameLimit, 60);
        s.RequestGame("game.exe", FrameLimit, 60);
        foreach (var t in s.Generate())
            t.Warnings.ShouldContain(w => w.Message.Contains("Endurance Gaming") && w.Message.Contains("Frame pacing")
                                          && w.Message.Contains("won't turn"));

        _intel.Unsupported.Remove(FramePacing);
        _intel.Unsupported.Remove(EnduranceGaming);
        var readable = Source();
        readable.RequestFeature(FrameLimit, 60);
        readable.Generate().Single().Warnings.ShouldBeEmpty();   // readable conflicts are snapshotted and restored
    }
}
