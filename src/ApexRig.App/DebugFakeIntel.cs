using ApexRig.Core.Catalog;
using ApexRig.Core.Platform;

namespace ApexRig.App;

/// <summary>
/// Debug builds only, for screenshots of the Intel page on a PC without Intel graphics: <c>APEXRIG_FAKE_INTEL=1</c> swaps
/// in in-memory IGCL settings and a class key with sample values (shown as an Arc card). Writes change only memory.
/// </summary>
internal sealed class DebugFakeIntel
{
    public required IIntelSettings Settings { get; init; }
    public required IIntelAdapter Adapter { get; init; }

    /// <summary>The sample Arc card for the Driver tab.</summary>
    public ApexRig.Core.IntelDriver.IIntelGpuInfo Gpus { get; } = new FakeGpus();

    private sealed class FakeGpus : ApexRig.Core.IntelDriver.IIntelGpuInfo
    {
        public IReadOnlyList<ApexRig.Core.IntelDriver.IntelGpu> All() =>
            [new("Intel(R) Arc(TM) B580 Graphics (sample)", @"PCI\VEN_8086&DEV_E20B", "32.0.101.6629")];
    }

    public static DebugFakeIntel? Create()
    {
#if DEBUG
        if (Environment.GetEnvironmentVariable("APEXRIG_FAKE_INTEL") != "1") return null;
        return new DebugFakeIntel { Settings = new FakeSettings(), Adapter = new FakeAdapter() };
#else
        return null;
#endif
    }

    private sealed class FakeSettings : IIntelSettings
    {
        private static readonly IntelFeatureInfo[] Infos =
        [
            new(IntelFeature.FrameLimit, true, [IntelFeature.FramePacing, IntelFeature.EnduranceGaming], 0, 300, null, false),
            new(IntelFeature.Anisotropic, true, [], 0, 16, [0, 2, 4, 8, 16], false),
            new(IntelFeature.Cmaa, true, [], 0, 2, [0, 1, 2], false),
            new(IntelFeature.AdaptiveTessellation, true, [], 0, 100, null, false),
            new(IntelFeature.SharpeningFilter, true, [], 0, 100, null, false),
            new(IntelFeature.GamingFlipModes, true, [], 1, 32, [1, 4, 8, 32], false),
            new(IntelFeature.LowLatency, true, [], 0, 1, [0, 1], false),
            new(IntelFeature.FrameGeneration, true, [], 0, 3, [0, 1, 2, 3], false),
        ];

        private readonly Dictionary<(IntelFeature, string?), int> _values = [];
        private readonly HashSet<string> _apps = new(StringComparer.Ordinal);

        public bool IsAvailable => true;
        public string? UnavailableReason => null;
        public string AdapterName => "Intel(R) Arc(TM) B580 Graphics (sample)";
        public bool IsDiscrete => true;
        public IReadOnlyList<IntelFeatureInfo> Supported() => Infos;
        public int Read(IntelFeature f, string? app) =>
            _values.TryGetValue((f, app), out var v) ? v : app is null ? (f == IntelFeature.GamingFlipModes ? 1 : 0) : Read(f, null);
        public void Write(IntelFeature f, string? app, int value)
        {
            _values[(f, app)] = value;
            if (app is not null) _apps.Add(app);
        }
        public bool HasEntry(string app) => true;
        public IReadOnlyList<string>? Apps() => null;
        public bool CanRemoveApp => false;
        public void RemoveApp(string app) => throw new InvalidOperationException("Intel's library can't remove an application's settings.");
        public bool PerAppNeedsSwitch => false;
        public bool PerAppSwitchOn => false;
        public void SetPerAppSwitch(bool on) { }
    }

    private sealed class FakeAdapter : IIntelAdapter
    {
        public bool IsPresent => true;
        public string? DeviceName => "Intel(R) Arc(TM) B580 Graphics (sample)";
        public string? ClassKeyPath => @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}\0000";
        public IReadOnlyList<IntelRawValue> Values() =>
        [
            new("DriverDesc", new RegistryValue(RegKind.String, "Intel(R) Arc(TM) B580 Graphics")),
            new("DriverVersion", new RegistryValue(RegKind.String, "32.0.101.6629")),
            new("Disable_OverlayDSQualityEnhancement", new RegistryValue(RegKind.DWord, 0u)),
            new("FeatureTestControl", new RegistryValue(RegKind.DWord, 0x9240u)),
            new("UserModeDriverName", new RegistryValue(RegKind.MultiString, new[] { "igdumdim64.dll", "igd10iumd64.dll" })),
            new("HardwareInformation.AdapterString", new RegistryValue(RegKind.Binary, System.Text.Encoding.Unicode.GetBytes("Intel(R) Arc(TM) B580\0"))),
            new("HardwareInformation.qwMemorySize", new RegistryValue(RegKind.Binary, new byte[] { 0, 0, 0, 0, 3, 0, 0, 0 })),
        ];
    }
}
