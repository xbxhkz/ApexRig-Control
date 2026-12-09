using ApexRig.Core.Engine;
using ApexRig.Core.Intel;
using ApexRig.Core.Platform;
using static ApexRig.Core.Platform.IntelFeature;

namespace ApexRig.Core.Tests.Intel;

public class IntelProfileExportTests
{
    private static bool PerApp(IntelFeature f) => f != EnduranceGaming;

    private static string Json(string settings, string exe = "game.exe", int version = 1, string format = IntelProfileExport.Format) =>
        $$"""{ "format": "{{format}}", "version": {{version}}, "exe": "{{exe}}", "settings": [{{settings}}] }""";

    [Fact]
    public void Export_round_trips()
    {
        var json = IntelProfileExport.Export(@"C:\Games\Game.EXE", [new IntelFeatureValue(Anisotropic, 16), new IntelFeatureValue(LowLatency, 1)]);
        json.ShouldContain("\"anisotropic\"");
        var r = IntelProfileExport.Import(json, PerApp);
        r.Error.ShouldBeNull();
        r.Exe.ShouldBe("game.exe");
        r.Settings.ShouldBe([new IntelFeatureValue(Anisotropic, 16), new IntelFeatureValue(LowLatency, 1)]);
        r.Skipped.ShouldBe(0);
    }

    [Theory]
    [InlineData("""{ "format": "apexrig-amd-profile", "version": 1, "exe": "game.exe", "settings": [] }""")]
    [InlineData("""{ "format": "apexrig-nvidia-profile", "version": 1, "profile": "Base Profile", "settings": [] }""")]
    [InlineData("""{ "format": "apexrig-intel-profile", "version": 2, "exe": "game.exe", "settings": [] }""")]
    [InlineData("""{ "format": "apexrig-intel-profile", "version": 1, "exe": "game.bat", "settings": [] }""")]
    [InlineData("""{ "format": "apexrig-intel-profile", "version": 1, "exe": "game.exe", "settings": [], "extra": 1 }""")]
    [InlineData("""{ "format": "apexrig-intel-profile", "version": 1, "exe": "game.exe", "settings": [ { "feature": "cmaa", "value": "1" } ] }""")]
    [InlineData("""{ "format": "apexrig-intel-profile", """)]
    [InlineData("[]")]
    public void Bad_files_are_errors(string json)
    {
        var r = IntelProfileExport.Import(json, PerApp);
        r.Error.ShouldNotBeNullOrWhiteSpace();
        r.Settings.ShouldBeEmpty();
    }

    [Fact]
    public void Oversized_or_too_many_entries_rejected()
    {
        IntelProfileExport.Import(new string(' ', IntelProfileExport.MaxBytes + 1), PerApp).Error.ShouldNotBeNull();
        var many = string.Join(",", Enumerable.Repeat("""{ "feature": "cmaa", "value": 1 }""", IntelProfileExport.MaxEntries + 1));
        IntelProfileExport.Import(Json(many), PerApp).Error.ShouldNotBeNull();
    }

    [Fact]
    public void Unknown_or_not_per_app_feature_skipped()
    {
        var r = IntelProfileExport.Import(Json("""{ "feature": "turbo", "value": 1 }, { "feature": "enduranceGaming", "value": 1 }, { "feature": "7", "value": 1 }, { "feature": "cmaa", "value": 1 }"""), PerApp);
        r.Error.ShouldBeNull();
        r.Settings.ShouldBe([new IntelFeatureValue(Cmaa, 1)]);
        r.Skipped.ShouldBe(3);
    }
}
