using ApexRig.Core.Platform;
using ApexRig.Windows.Intel;

namespace ApexRig.Integration;

/// <summary>
/// Answers the plan's Task 2 questions on real Intel hardware and restores what it changed. Opt in with
/// APEXRIG_INTEL=1. The per-app value written for the dummy apexrig-probe.exe can't be removed afterwards (IGCL has no
/// removal call); it is set back to the global value.
/// </summary>
[Collection(IntelDriver.Name)]
public sealed class IgclProbeTests
{
    private const string Probe = "apexrig-probe.exe";

    [Fact]
    public void Probe_per_app_behaviour()
    {
        Gate.IntelWrite();
        using var s = IgclSettings.Create();
        var log = new List<string>
        {
            $"adapter={s.AdapterName} discrete={s.IsDiscrete}",
            "features=" + string.Join(", ", s.Supported().Select(i => $"{i.Feature}(perApp={i.PerApp}, conflicts=[{string.Join('/', i.Conflicts)}], " +
                                                                      $"{(i.Choices is null ? $"{i.Min}..{i.Max}" : string.Join('|', i.Choices))})")),
        };
        var global = s.Read(IntelFeature.FrameLimit, null);
        log.Add($"frameLimit global={global}; unset game reads {s.Read(IntelFeature.FrameLimit, Probe)}");
        var switchWasOn = s.PerAppSwitchOn;
        log.Add($"switch on={switchWasOn} raw={s.PerAppSwitchValue?.ToString() ?? "not stored"}");
        try
        {
            s.Write(IntelFeature.FrameLimit, Probe, 77);
            log.Add($"per-app write ok with switch off; reads back {s.Read(IntelFeature.FrameLimit, Probe)}; global now {s.Read(IntelFeature.FrameLimit, null)}");
        }
        catch (InvalidOperationException ex) { log.Add($"per-app write with switch off refused: {ex.Message}"); }
        finally
        {
            try { s.Write(IntelFeature.FrameLimit, Probe, global); } catch (InvalidOperationException) { }
            s.Read(IntelFeature.FrameLimit, null).ShouldBe(global);
        }
        TestContext.Current.SendDiagnosticMessage(string.Join(Environment.NewLine, log));
        File.WriteAllLines(Path.Combine(Path.GetTempPath(), "apexrig-igcl-probe.txt"), log);
    }
}
