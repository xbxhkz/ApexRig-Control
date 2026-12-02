using ApexRig.Core.Storage;

namespace ApexRig.Core.Tests.Storage;

public sealed class DataPathsTests : IDisposable
{
    private readonly string _exe = Directory.CreateTempSubdirectory("apexrig-exe").FullName;
    private readonly string _pd = Directory.CreateTempSubdirectory("apexrig-pd").FullName;

    public void Dispose()
    {
        Directory.Delete(_exe, true);
        Directory.Delete(_pd, true);
    }

    [Fact]
    public void Portable_when_data_folder_exists()
    {
        Directory.CreateDirectory(Path.Combine(_exe, "ApexRig-Data"));
        var p = DataPaths.Resolve(_exe, _pd);
        p.IsPortable.ShouldBeTrue();
        p.Root.ShouldBe(Path.Combine(_exe, "ApexRig-Data"));
        p.JournalFile.ShouldBe(Path.Combine(_exe, "ApexRig-Data", "journal.jsonl"));
    }

    [Fact]
    public void Portable_when_flag_file_exists()
    {
        File.WriteAllText(Path.Combine(_exe, "portable.flag"), "");
        var p = DataPaths.Resolve(_exe, _pd);
        p.IsPortable.ShouldBeTrue();
        p.Root.ShouldBe(Path.Combine(_exe, "ApexRig-Data"));
    }

    [Fact]
    public void Installed_uses_programdata_subfolder()
    {
        var p = DataPaths.Resolve(_exe, _pd);
        p.IsPortable.ShouldBeFalse();
        p.Root.ShouldBe(Path.Combine(_pd, "ApexRig-Control"));
        p.SettingsFile.ShouldBe(Path.Combine(_pd, "ApexRig-Control", "settings.json"));
    }

    [Fact]
    public void AppSettings_missing_file_returns_defaults() =>
        AppSettings.Load(Path.Combine(_pd, "none.json")).ShouldBe(AppSettings.Defaults);

    [Fact]
    public void AppSettings_corrupt_file_returns_defaults()
    {
        var f = Path.Combine(_pd, "settings.json");
        File.WriteAllText(f, "{ not json");
        AppSettings.Load(f).ShouldBe(new AppSettings(false, false, AnimationMode.FollowWindows));
    }

    [Fact]
    public void Old_settings_file_with_Theme_loads_with_animations_default()
    {
        var f = Path.Combine(_pd, "settings.json");
        File.WriteAllText(f, """{"AdvancedMode":true,"AdvancedIntroShown":true,"Theme":"light"}""");
        AppSettings.Load(f).ShouldBe(new AppSettings(true, true, AnimationMode.FollowWindows));
    }

    [Fact]
    public void Settings_without_update_check_load_as_unasked()
    {
        var f = Path.Combine(_pd, "settings.json");
        File.WriteAllText(f, """{"AdvancedMode":true,"AdvancedIntroShown":true,"Animations":"On"}""");
        var s = AppSettings.Load(f);
        s.UpdateCheck.ShouldBe(UpdateCheckChoice.Unasked);
        s.AdvancedMode.ShouldBeTrue();
        s.Animations.ShouldBe(AnimationMode.On);
    }

    [Fact]
    public void Update_check_choice_roundtrips()
    {
        var f = Path.Combine(_pd, "settings.json");
        (AppSettings.Defaults with { UpdateCheck = UpdateCheckChoice.On }).Save(f);
        File.ReadAllText(f).ShouldContain("\"UpdateCheck\": \"On\"");
        AppSettings.Load(f).UpdateCheck.ShouldBe(UpdateCheckChoice.On);
    }

    [Fact]
    public void Animations_roundtrip_as_string()
    {
        var f = Path.Combine(_pd, "settings.json");
        new AppSettings(false, false, AnimationMode.On).Save(f);
        File.ReadAllText(f).ShouldContain("\"On\"");
        AppSettings.Load(f).Animations.ShouldBe(AnimationMode.On);
    }

    [Fact]
    public void AppSettings_roundtrip()
    {
        var f = Path.Combine(_pd, "sub", "settings.json");
        var s = new AppSettings(true, true, AnimationMode.Off);
        s.Save(f);
        AppSettings.Load(f).ShouldBe(s);
    }
}
