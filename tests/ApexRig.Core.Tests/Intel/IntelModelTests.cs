using ApexRig.Core.Platform;
using ApexRig.Core.Storage;

namespace ApexRig.Core.Tests.Intel;

public sealed class IntelModelTests
{
    [Theory]
    [InlineData(@"C:\Games\Game.EXE")]
    [InlineData("game.exe")]
    [InlineData("  GAME.exe  ")]
    public void Normalize_exe(string input) => IntelExe.Normalize(input).ShouldBe("game.exe");

    [Theory]
    [InlineData("game.bat")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(@"C:\Games\")]
    [InlineData(".exe")]
    public void Normalize_exe_rejects(string input) => Should.Throw<ArgumentException>(() => IntelExe.Normalize(input));

    [Fact]
    public void Normalize_exe_rejects_too_long() =>
        Should.Throw<ArgumentException>(() => IntelExe.Normalize(new string('a', IntelExe.MaxLength) + ".exe"));

    [Fact]
    public void Only_intel_ignores_non_pci()
    {
        IntelVisibility.OnlyIntel([@"PCI\VEN_8086&DEV_7D67&SUBSYS_14741462&REV_06\3&11583659&0&10", @"ROOT\BasicDisplay\0000"]).ShouldBeTrue();
        IntelVisibility.OnlyIntel([@"PCI\VEN_8086&DEV_7D67\x", @"PCI\VEN_10DE&DEV_2C19\y"]).ShouldBeFalse();
        IntelVisibility.OnlyIntel([@"pci\ven_8086&dev_56a0\x"]).ShouldBeTrue();
        IntelVisibility.OnlyIntel([]).ShouldBeFalse();
        IntelVisibility.OnlyIntel([@"ROOT\BasicDisplay\0000"]).ShouldBeFalse();
    }

    [Fact]
    public void Show_page_rule()
    {
        IntelVisibility.ShowPage(anyBackend: true, discrete: false, onlyIntel: false, settingOn: false).ShouldBeFalse(); // NVIDIA + Intel iGPU
        IntelVisibility.ShowPage(true, false, false, settingOn: true).ShouldBeTrue();
        IntelVisibility.ShowPage(true, discrete: true, false, false).ShouldBeTrue();                                     // Arc
        IntelVisibility.ShowPage(true, false, onlyIntel: true, false).ShouldBeTrue();
        IntelVisibility.ShowPage(anyBackend: false, true, true, true).ShouldBeFalse();
    }

    [Fact]
    public void No_objects_are_unavailable_with_reason()
    {
        var s = NoIntelSettings.Instance;
        s.IsAvailable.ShouldBeFalse();
        s.UnavailableReason.ShouldNotBeNullOrWhiteSpace();
        s.Supported().ShouldBeEmpty();
        s.Apps().ShouldBeNull();
        s.CanRemoveApp.ShouldBeFalse();
        Should.Throw<InvalidOperationException>(() => s.Read(IntelFeature.FrameLimit, null));
        Should.Throw<InvalidOperationException>(() => s.Write(IntelFeature.FrameLimit, null, 60));
        Should.Throw<InvalidOperationException>(() => s.RemoveApp("game.exe"));
        Should.Throw<InvalidOperationException>(() => s.SetPerAppSwitch(true));

        var a = NoIntelAdapter.Instance;
        a.IsPresent.ShouldBeFalse();
        a.ClassKeyPath.ShouldBeNull();
        a.Values().ShouldBeEmpty();
    }

    [Fact]
    public void Show_intel_page_defaults_off_and_round_trips()
    {
        AppSettings.Defaults.ShowIntelPage.ShouldBeFalse();
        var dir = Directory.CreateTempSubdirectory("apexrig-intel-settings").FullName;
        try
        {
            var path = Path.Combine(dir, "settings.json");
            (AppSettings.Defaults with { ShowIntelPage = true }).Save(path);
            AppSettings.Load(path).ShowIntelPage.ShouldBeTrue();

            File.WriteAllText(path, """{ "AdvancedMode": true, "AdvancedIntroShown": false, "Animations": "FollowWindows" }""");
            var old = AppSettings.Load(path);
            old.AdvancedMode.ShouldBeTrue();
            old.ShowIntelPage.ShouldBeFalse();
        }
        finally { Directory.Delete(dir, recursive: true); }
    }
}
