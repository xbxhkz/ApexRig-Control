using ApexRig.Core.Amd;
using ApexRig.Core.Platform;

namespace ApexRig.Core.Tests.Amd;

public sealed class AmdProfileExportTests
{
    private static bool Known(AmdFeature f, string field) =>
        (f, field) is (AmdFeature.AnisotropicFiltering, "level") or (AmdFeature.Tessellation, "mode");

    private static string Json(string settings, string format = AmdProfileExport.Format, int version = AmdProfileExport.Version) =>
        $$"""{ "format": "{{format}}", "version": {{version}}, "exe": "game.exe", "settings": [{{settings}}] }""";

    [Fact]
    public void Round_trip()
    {
        var json = AmdProfileExport.Export("Game.EXE", [(AmdFeature.AnisotropicFiltering, "level", 16), (AmdFeature.Tessellation, "mode", 2)]);
        var r = AmdProfileExport.Import(json, Known);
        r.Error.ShouldBeNull();
        r.Exe.ShouldBe("game.exe");
        r.Settings.ShouldBe([(AmdFeature.AnisotropicFiltering, "level", 16), (AmdFeature.Tessellation, "mode", 2)]);
        r.Skipped.ShouldBe(0);
    }

    [Fact]
    public void Nvidia_export_is_rejected() =>
        AmdProfileExport.Import(Json("", format: "apexrig-nvidia-profile"), Known).Error.ShouldNotBeNull();

    [Fact]
    public void Wrong_version_is_rejected() =>
        AmdProfileExport.Import(Json("", version: 2), Known).Error.ShouldNotBeNull();

    [Fact]
    public void Too_big_is_rejected() =>
        AmdProfileExport.Import(new string(' ', AmdProfileExport.MaxBytes + 1), Known).Error.ShouldNotBeNull();

    [Fact]
    public void Too_many_entries_is_rejected()
    {
        var one = """{ "feature": "tessellation", "field": "mode", "value": 1 }""";
        AmdProfileExport.Import(Json(string.Join(",", Enumerable.Repeat(one, AmdProfileExport.MaxEntries + 1))), Known)
            .Error.ShouldNotBeNull();
    }

    [Fact]
    public void Unknown_field_is_skipped_rest_kept()
    {
        var r = AmdProfileExport.Import(Json("""
            { "feature": "tessellation", "field": "mode", "value": 1 },
            { "feature": "chill", "field": "maxFps", "value": 144 },
            { "feature": "warpDrive", "field": "level", "value": 9 }
            """), Known);
        r.Error.ShouldBeNull();
        r.Settings.ShouldBe([(AmdFeature.Tessellation, "mode", 1)]);
        r.Skipped.ShouldBe(2);
    }

    [Fact]
    public void Malformed_json_is_rejected()
    {
        AmdProfileExport.Import("{ not json", Known).Error.ShouldNotBeNull();
        AmdProfileExport.Import("[]", Known).Error.ShouldNotBeNull();
        AmdProfileExport.Import(Json("""{ "feature": "tessellation", "field": "mode", "value": "1" }"""), Known).Error.ShouldNotBeNull();
        AmdProfileExport.Import("""{ "format": "apexrig-amd-profile", "version": 1, "exe": "", "settings": [] }""", Known).Error.ShouldNotBeNull();
        AmdProfileExport.Import("""{ "format": "apexrig-amd-profile", "version": 1, "exe": "a.exe", "settings": [], "extra": 1 }""", Known).Error.ShouldNotBeNull();
    }
}
