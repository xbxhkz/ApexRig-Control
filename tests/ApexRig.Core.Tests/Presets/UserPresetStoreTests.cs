using ApexRig.Core.Catalog;
using ApexRig.Core.Presets;
using ApexRig.Core.Tests.Fakes;
using static ApexRig.Core.Tests.Fakes.TweakBuilder;

namespace ApexRig.Core.Tests.Presets;

public sealed class UserPresetStoreTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("apexrig-up").FullName;
    private string Dir => Path.Combine(_root, "presets");
    private static readonly TweakCatalog Cat = TweakBuilder.Catalog(Safe("a.a"), Safe("b.b"), Safe("c.c"));
    public void Dispose() => Directory.Delete(_root, true);

    private UserPresetStore Store() => new(Dir);

    [Fact]
    public void Save_then_LoadAll_roundtrips()
    {
        var saved = Store().Save("My Setup", "mine", ["a.a", "b.b"]);
        saved.Id.ShouldStartWith("user.my-setup-");
        saved.BuiltIn.ShouldBeFalse();
        var all = Store().LoadAll();
        all.SkippedFiles.ShouldBeEmpty();
        all.Presets.Single().TweakIds.ShouldBe(["a.a", "b.b"]);
        all.Presets.Single().Name.ShouldBe("My Setup");
    }

    [Fact]
    public void Export_then_Import_roundtrips()
    {
        var s = Store();
        var json = s.Export(s.Save("Gaming", "g", ["a.a", "c.c"]));
        json.ShouldContain("\"tweaks\"");
        var r = new UserPresetStore(Path.Combine(_root, "other")).Import(json, Cat);
        r.Error.ShouldBeNull();
        r.Preset!.TweakIds.ShouldBe(["a.a", "c.c"]);
        r.UnknownIds.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("""{"name":"x","tweaks":["a.a"],"actions":[{"registry.set":{}}]}""")]
    [InlineData("""{"name":"x","tweaks":["a.a"],"values":{"a.a":1}}""")]
    [InlineData("""{"name":"x","tweaks":["a.a"],"id":"preset.privacy"}""")]
    public void Import_rejects_extra_properties_like_actions(string json)
    {
        var r = Store().Import(json, Cat);
        r.Preset.ShouldBeNull();
        r.Error!.ShouldContain("only");
        Directory.Exists(Dir).ShouldBeFalse();
    }

    [Fact]
    public void Import_rejects_non_string_ids() =>
        Store().Import("""{"name":"x","tweaks":["a.a",42]}""", Cat).Error.ShouldNotBeNull();

    [Fact]
    public void Import_rejects_oversize_input() =>
        Store().Import("{\"name\":\"" + new string('x', 1_100_000) + "\",\"tweaks\":[\"a.a\"]}", Cat).Error!.ShouldContain("1 MB");

    [Fact]
    public void Import_rejects_invalid_json_and_missing_name()
    {
        Store().Import("{not json", Cat).Error.ShouldNotBeNull();
        Store().Import("""{"name":"  ","tweaks":["a.a"]}""", Cat).Error.ShouldNotBeNull();
    }

    [Fact]
    public void Import_reports_unknown_ids_and_keeps_known()
    {
        var r = Store().Import("""{"name":"x","description":"d","tweaks":["a.a","zz.zz","b.b"]}""", Cat);
        r.Error.ShouldBeNull();
        r.UnknownIds.ShouldBe(["zz.zz"]);
        r.Preset!.TweakIds.ShouldBe(["a.a", "b.b"]);
    }

    [Fact]
    public void Import_with_no_known_ids_fails() =>
        Store().Import("""{"name":"x","tweaks":["zz.zz"]}""", Cat).Error.ShouldNotBeNull();

    [Fact]
    public void Name_with_path_traversal_saves_inside_directory()
    {
        var p = Store().Save(@"..\..\evil", "", ["a.a"]);
        p.Id.ShouldStartWith("user.evil-");
        var files = Directory.GetFiles(Dir);
        files.Single().ShouldStartWith(Path.GetFullPath(Dir));
        Directory.GetFiles(_root, "*.json", SearchOption.TopDirectoryOnly).ShouldBeEmpty();
    }

    [Fact]
    public void Delete_refuses_non_user_ids()
    {
        Should.Throw<ArgumentException>(() => Store().Delete("preset.privacy"));
        Should.Throw<ArgumentException>(() => Store().Delete(@"user.x\..\..\y"));
    }

    [Fact]
    public void Delete_removes_saved_preset()
    {
        var s = Store();
        var p = s.Save("Temp", "", ["a.a"]);
        s.Delete(p.Id);
        s.LoadAll().Presets.ShouldBeEmpty();
    }

    [Fact]
    public void Corrupt_file_is_skipped_and_reported()
    {
        Store().Save("Good", "", ["a.a"]);
        File.WriteAllText(Path.Combine(Dir, "user.bad-000000.json"), "{ broken");
        var all = Store().LoadAll();
        all.Presets.Count.ShouldBe(1);
        all.SkippedFiles.ShouldBe(["user.bad-000000.json"]);
    }

    [Fact]
    public void Import_rejects_overlong_name_or_description()
    {
        Store().Import("{\"name\":\"" + new string('n', UserPresetStore.MaxNameLength + 1) + "\",\"tweaks\":[\"a.a\"]}", Cat).Error!.ShouldContain("name");
        Store().Import("{\"name\":\"ok\",\"description\":\"" + new string('d', UserPresetStore.MaxDescriptionLength + 1) + "\",\"tweaks\":[\"a.a\"]}", Cat).Error!.ShouldContain("description");
    }
}
