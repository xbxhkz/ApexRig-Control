using ApexRig.Core.Amd;
using ApexRig.Core.Catalog;
using ApexRig.Core.Platform;

namespace ApexRig.App;

/// <summary>
/// Debug builds only, for screenshots of the AMD page on a PC without an AMD card: <c>APEXRIG_FAKE_AMD=1</c> swaps in
/// in-memory AMD settings, profiles and a UMD key with sample values. Writes change only memory.
/// </summary>
internal sealed class DebugFakeAmd
{
    public required IAmdSettings Settings { get; init; }
    public required IAmdProfiles Profiles { get; init; }
    public required IAmdAdapter Adapter { get; init; }
    public required ApexRig.Core.AmdDriver.IAmdCardInfo Cards { get; init; }

    public static DebugFakeAmd? Create()
    {
#if DEBUG
        if (Environment.GetEnvironmentVariable("APEXRIG_FAKE_AMD") != "1") return null;
        return new DebugFakeAmd { Settings = new FakeSettings(), Profiles = new FakeProfiles(), Adapter = new FakeAdapter(), Cards = new FakeCards() };
#else
        return null;
#endif
    }

    private sealed class FakeSettings : IAmdSettings
    {
        private readonly Dictionary<AmdFeature, AmdFeatureState> _state = Enum.GetValues<AmdFeature>().ToDictionary(f => f,
            f => new AmdFeatureState(f, AmdFeatures.Fields(f).ToDictionary(x => x, x => x switch
            {
                "minFps" => 60, "maxFps" => 144, "resolution" => 50, "sharpness" => 80, "fps" => 144, "level" => 0, _ => 0,
            })));

        public bool IsAvailable => true;
        public string? UnavailableReason => null;
        public string GpuName => "AMD Radeon RX 9070 XT (sample)";
        public bool IsSupported(AmdFeature f) => f != AmdFeature.Boost;
        public IReadOnlyList<AmdFieldRange> Ranges(AmdFeature f) => [.. AmdFeatures.Fields(f).Select(x => x switch
        {
            "enabled" => new AmdFieldRange(x, 0, 1, 1, [0, 1]),
            "minFps" or "maxFps" or "fps" => new AmdFieldRange(x, 30, 300, 1, null),
            "resolution" or "sharpness" => new AmdFieldRange(x, 10, 100, 1, null),
            _ => new AmdFieldRange(x, 0, 3, 1, [0, 1, 2, 3]),
        })];
        public AmdFeatureState Read(AmdFeature f) => _state[f];
        public void Write(AmdFeatureState s) => _state[s.Feature] = s;
        public void ResetShaderCache() { }
    }

    private sealed class FakeProfiles : IAmdProfiles
    {
        private readonly Dictionary<string, (string Exe, Dictionary<string, string> Props)> _all = new(StringComparer.Ordinal);
        public bool IsAvailable => true;
        public string? UnavailableReason => null;
        public IReadOnlyList<AmdAppProfile> Profiles() => [.. _all.Select(p => new AmdAppProfile(p.Key, [p.Value.Exe], false))];
        public AmdAppProfile? ProfileFor(string exe) => Profiles().FirstOrDefault(p => p.Executables.Contains(AmdExe.Normalize(exe)));
        public string? ReadProperty(string profile, string property) => _all.TryGetValue(profile, out var p) ? p.Props.GetValueOrDefault(property) : null;
        public void WriteProperty(string profile, string property, string value) => Get(profile)[property] = value;
        public void RemoveProperty(string profile, string property) => Get(profile).Remove(property);
        public void CreateProfile(string profile, string exe) => _all[profile] = (AmdExe.Normalize(exe), []);
        public void DeleteProfile(string profile) => _all.Remove(profile);
        private Dictionary<string, string> Get(string profile) =>
            _all.TryGetValue(profile, out var p) ? p.Props : throw new InvalidOperationException($"No profile \"{profile}\".");
    }

    private sealed class FakeCards : ApexRig.Core.AmdDriver.IAmdCardInfo
    {
        public IReadOnlyList<ApexRig.Core.AmdDriver.AmdCard> All() =>
            [new("AMD Radeon RX 9070 XT (sample)", @"PCI\VEN_1002&DEV_7550", "32.0.21001.9")];
    }

    private sealed class FakeAdapter : IAmdAdapter
    {
        public bool IsPresent => true;
        public string? DeviceName => "AMD Radeon RX 9070 XT (sample)";
        public string? UmdKeyPath => @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}\0001\UMD";
        public IReadOnlyList<AmdRawValue> UmdValues() =>
        [
            new("AnisoDegree", new RegistryValue(RegKind.Binary, AmdCatalog.Utf16("16\0"))),
            new("AnisoDegree_DEF", new RegistryValue(RegKind.Binary, AmdCatalog.Utf16("0\0"))),
            new("TFQ", new RegistryValue(RegKind.Binary, AmdCatalog.Utf16("0\0"))),
            new("TFQ_DEF", new RegistryValue(RegKind.Binary, AmdCatalog.Utf16("0\0"))),
            new("Tessellation_OPTION", new RegistryValue(RegKind.Binary, AmdCatalog.Utf16("2\0"))),
            new("Tessellation_OPTION_DEF", new RegistryValue(RegKind.Binary, AmdCatalog.Utf16("0\0"))),
            new("Main3D", new RegistryValue(RegKind.Binary, AmdCatalog.Utf16("3\0"))),
            new("ShaderCache", new RegistryValue(RegKind.DWord, 2u)),
            new("VSyncControl", new RegistryValue(RegKind.Binary, new byte[] { 0x01, 0x02, 0xFF })),
        ];
    }
}
