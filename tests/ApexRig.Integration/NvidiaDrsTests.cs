using ApexRig.Core.Platform;
using ApexRig.Windows.Nvidia;

namespace ApexRig.Integration;

public class NvidiaDrsTests
{
    private const uint FrlFps = 0x10835002;   // FRL_FPS_ID (Frame Rate Limiter)

    private static NvidiaDrs Drs()
    {
        Gate.Vm();
        var d = new NvidiaDrs();
        Assert.SkipUnless(d.IsAvailable, $"No NVIDIA driver here: {d.UnavailableReason}");
        return d;
    }

    [Fact]
    public void Available_on_nvidia_pc() => Drs().UnavailableReason.ShouldBeNull();

    [Fact]
    public void Global_profile_readable_with_name()
    {
        var d = Drs();
        var g = d.GlobalProfileName();
        g.ShouldNotBeNullOrWhiteSpace();
        d.Read(g, FrlFps).ShouldNotBeNull();
    }

    [Fact]
    public void Profiles_count_over_1000()
    {
        var profiles = Drs().Profiles();
        profiles.Count.ShouldBeGreaterThan(1000);
        profiles.ShouldAllBe(p => !string.IsNullOrEmpty(p.Name));
    }

    [Fact]
    public void Available_settings_at_least_100_named()
    {
        var all = Drs().AvailableSettings();
        all.Count.ShouldBeGreaterThanOrEqualTo(100);
        all.ShouldAllBe(s => !string.IsNullOrWhiteSpace(s.Name));
        all.Select(s => s.Id).ShouldBeUnique();
    }

    [Fact]
    public void Settings_of_global_profile_have_ids_and_types()
    {
        var d = Drs();
        var settings = d.Settings(d.GlobalProfileName());
        settings.ShouldAllBe(s => s.Id != 0 && s.IsSet);
        settings.Where(s => s.Type == NvidiaSettingType.Dword).ShouldAllBe(s => s.Value != null);
    }

    [Fact]
    public void Settings_have_unique_ids()
    {
        var d = Drs();
        d.Settings(d.GlobalProfileName()).Select(s => s.Id).ShouldBeUnique();
        foreach (var p in d.Profiles().Where(p => p.SettingCount > 0).Take(200))
            d.Settings(p.Name).Select(s => s.Id).ShouldBeUnique(p.Name);
    }

    [Fact]
    public void Predefined_game_settings_are_not_reported_as_user_set()
    {
        // Review I3: NVIDIA's shipped values report location 0 too; only isCurrentPredefined == 0 means the user set it.
        var d = Drs();
        var sample = d.Profiles().Where(p => p.IsPredefined && p.AppCount > 0 && p.SettingCount > 0).Take(40)
            .SelectMany(p => d.Settings(p.Name).Select(s => (p.Name, s))).ToList();
        sample.ShouldNotBeEmpty();
        sample.Count(x => !x.s.IsSet).ShouldBeGreaterThan(sample.Count / 2);
        var (profile, predefined) = sample.First(x => !x.s.IsSet && x.s.Type == NvidiaSettingType.Dword);
        var read = d.Read(profile, predefined.Id)!.Value;
        read.IsSet.ShouldBeFalse();
        read.Value.ShouldBe(predefined.Value);
    }

    [Fact]
    public void Available_settings_report_their_real_type()
    {
        // Review I2: unset text settings must not be treated as numbers.
        var all = Drs().AvailableSettings().ToDictionary(s => s.Id);
        all[0x10354FF8].Type.ShouldBe(NvidiaSettingType.String);   // CUDA_EXCLUDED_GPUS: a GPU-id list
        all[FrlFps].Type.ShouldBe(NvidiaSettingType.Dword);
        all.Values.Count(s => s.Type == NvidiaSettingType.Dword).ShouldBeGreaterThan(80);
    }

    [Fact]
    public void Consecutive_reads_reuse_a_loaded_session()
    {
        // Review I4: each read used to reload the whole settings store (~110 ms).
        var d = Drs();
        var g = d.GlobalProfileName();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        for (var i = 0; i < 20; i++) d.Read(g, FrlFps);
        sw.Stop();
        sw.ElapsedMilliseconds.ShouldBeLessThan(800);
    }

    [Fact]
    public void Missing_profile_reads_null()
    {
        var d = Drs();
        d.Read("ApexRig — no such profile " + Guid.NewGuid(), FrlFps).ShouldBeNull();
        d.Settings("ApexRig — no such profile " + Guid.NewGuid()).ShouldBeEmpty();
    }

    [Fact]
    public void Write_unset_roundtrip_on_an_obscure_profile()
    {
        Gate.VmAdmin();
        var d = Drs();
        var target = d.Profiles().First(p => p.IsPredefined && p.AppCount == 0 && p.Name != d.GlobalProfileName()
            && d.Read(p.Name, FrlFps) is { IsSet: false });
        try
        {
            d.Write(target.Name, FrlFps, 60);
            d.Read(target.Name, FrlFps).ShouldBe((60u, true));
            d.Unset(target.Name, FrlFps);
            d.Read(target.Name, FrlFps)!.Value.IsSet.ShouldBeFalse();
        }
        finally
        {
            if (d.Read(target.Name, FrlFps) is { IsSet: true }) d.Unset(target.Name, FrlFps);
        }
    }
}
