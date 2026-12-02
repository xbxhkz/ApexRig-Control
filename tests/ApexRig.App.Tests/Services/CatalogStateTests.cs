using ApexRig.App.Presets;
using ApexRig.App.Apply;
using ApexRig.App.Tests.Apply;
using ApexRig.App.Tests.Presets;
using ApexRig.App.Tweaks;
using ApexRig.Core.Catalog;
using ApexRig.Core.Dynamic;
using ApexRig.Core.Engine;
using ApexRig.Core.Presets;
using ApexRig.Core.Tests.Fakes;
using static ApexRig.Core.Tests.Fakes.TweakBuilder;

namespace ApexRig.App.Tests.Services;

public sealed class FakeSource(Func<IReadOnlyList<TweakDefinition>> generate) : IDynamicTweakSource
{
    public IReadOnlyList<TweakDefinition> Generate() => generate();
}

public sealed class CatalogStateTests : IDisposable
{
    private TestWorld _w = new();
    public void Dispose() => _w.Dispose();

    private static TweakDefinition Dyn(string id) => Advanced(id).With(t => t with { Category = "Interrupts (MSI)" }).Build();

    private TestWorld World(IEnumerable<IDynamicTweakSource> sources, params TweakBuilder[] tweaks)
    {
        _w.Dispose();
        _w = new TestWorld(sources, tweaks);
        return _w;
    }

    [Fact]
    public async Task Stale_async_load_does_not_overwrite_a_newer_refresh()
    {
        // Review I1: a slow startup RefreshAsync must not publish a catalog older than a later sync Refresh.
        var ids = new List<string>();
        using var entered = new SemaphoreSlim(0);
        using var release = new SemaphoreSlim(0);
        var blockNext = false;
        var w = World([new FakeSource(() =>
        {
            var snapshot = ids.ToList();
            if (blockNext) { blockNext = false; entered.Release(); release.Wait(); }
            return snapshot.Select(Dyn).ToList();
        })], Safe("a.a"));

        blockNext = true;
        var slow = w.State.RefreshAsync();
        (await entered.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken)).ShouldBeTrue();

        ids.Add("power.381b4222.cpu-min-state");
        w.State.Refresh();
        w.State.Catalog.Find("power.381b4222.cpu-min-state").ShouldNotBeNull();

        release.Release();
        await slow;
        w.State.Catalog.Find("power.381b4222.cpu-min-state").ShouldNotBeNull();
    }

    [Fact]
    public void Failing_source_keeps_its_last_good_tweaks()
    {
        // Review I6: a transient failure must not make dynamic tweaks (and their Pending entries) vanish.
        var fail = false;
        var w = World([new FakeSource(() => fail ? throw new InvalidOperationException("SetupAPI") : [Dyn("msi.abc.mode")])], Safe("a.a"));
        w.State.Catalog.Find("msi.abc.mode").ShouldNotBeNull();
        fail = true;
        w.State.Refresh();
        w.State.Catalog.Find("msi.abc.mode").ShouldNotBeNull();
    }

    [Fact]
    public void Catalog_includes_dynamic_tweaks_after_refresh()
    {
        var w = World([new FakeSource(() => [Dyn("msi.abc.mode")])], Safe("a.a"));
        w.State.Catalog.Find("msi.abc.mode").ShouldNotBeNull();
        w.State.Status.ShouldContainKey("msi.abc.mode");
    }

    [Fact]
    public void BaseCatalog_excludes_dynamic()
    {
        var w = World([new FakeSource(() => [Dyn("msi.abc.mode")])], Safe("a.a"));
        w.State.BaseCatalog.Tweaks.Select(t => t.Id).ShouldBe(["a.a"]);
    }

    [Fact]
    public void Dynamic_id_clashing_with_base_is_dropped()
    {
        var w = World([new FakeSource(() => [Dyn("a.a")])], Safe("a.a"));
        w.State.Catalog.Tweaks.Count.ShouldBe(1);
        w.State.Catalog.Find("a.a")!.Tier.ShouldBe(Tier.Safe);
    }

    [Fact]
    public void Source_throwing_is_isolated_and_other_sources_still_contribute()
    {
        var w = World([new FakeSource(() => throw new InvalidOperationException("boom")), new FakeSource(() => [Dyn("msi.ok.mode")])], Safe("a.a"));
        w.State.Catalog.Find("msi.ok.mode").ShouldNotBeNull();
    }

    [Fact]
    public void Tweaks_page_never_shows_dynamic_tweaks()
    {
        var w = World([new FakeSource(() => [Dyn("msi.abc.mode")])], Safe("a.a"));
        new TweaksViewModel(w.State, w.Set, w.Settings).AllCards.Select(c => c.Definition.Id).ShouldBe(["a.a"]);
    }

    [Fact]
    public async Task WindowsDefaults_from_page_ignores_dynamic_tweaks_off_default()
    {
        var dynamic = Dyn("msi.abc.mode") with { Actions = [Reg("msi.abc.mode")] };
        var w = World([new FakeSource(() => [dynamic])], Safe("a.a"));
        w.MarkApplied("msi.abc.mode");   // dynamic value differs from its (absent) default
        w.MarkApplied("a.a");
        w.State.Refresh();
        w.Settings.Update(s => s with { AdvancedMode = true });
        var dialogs = new FakeDialogs();
        var dir = Directory.CreateTempSubdirectory("apexrig-cs").FullName;
        try
        {
            var vm = new PresetsViewModel(w.State, new ApplyFlow(w.State, w.Executor(), dialogs), new UserPresetStore(dir),
                w.Settings, new FakeFiles(), [], w.Handler);
            await vm.ResetToDefaultsCommand.ExecuteAsync(null);
            dialogs.LastResult!.Items.Select(i => i.TweakId).ShouldBe(["a.a"]);
            w.Reg.Read(RegHive.Machine, TestWorld.P, "msi.abc.mode").ShouldNotBeNull();
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Preset_progress_ignores_dynamic()
    {
        var w = World([new FakeSource(() => [Dyn("msi.abc.mode")])], Safe("a.a"), Safe("b.b"), Safe("c.c"));
        var preset = new PresetDefinition("preset.x", "X", "d", "Star24", ["a.a", "b.b", "c.c", "msi.abc.mode"], true);
        var vm = new PresetsViewModel(w.State, new ApplyFlow(w.State, w.Executor(), new FakeDialogs()),
            new UserPresetStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"))), w.Settings, new FakeFiles(), [preset], w.Handler);
        vm.BuiltIn.Single().Progress.Total.ShouldBe(3);
    }
}
