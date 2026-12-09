using ApexRig.App.Services;
using ApexRig.Core.Catalog;
using ApexRig.Core.Engine;
using ApexRig.Core.Platform;
using ApexRig.Core.Tests.Fakes;

namespace ApexRig.App.Tests;

/// <summary>An in-memory machine: fakes + catalog state + settings, shared by view-model tests.</summary>
public sealed class TestWorld : IDisposable
{
    public static readonly InteractiveUser User = new("S-1-5-21-7", @"PC\tester", 1);
    public const string P = @"SOFTWARE\ApexRigTest";

    private readonly string _dir = Directory.CreateTempSubdirectory("apexrig-world").FullName;

    public FakeRegistry Reg { get; } = new();
    public FakeServices Svc { get; } = new();
    public FakeTasks Tasks { get; } = new();
    public FakeConditions Conditions { get; } = new();
    public FakeWindowsInfo Windows { get; } = new();
    public MemoryJournal Journal { get; } = new();
    public FakeRestorePoints RestorePoints { get; } = new();
    public FakeShell Shell { get; } = new();
    public ChangeSet Set { get; } = new();
    public SettingsStore Settings { get; }
    public CatalogState State { get; }
    public ActionDispatcher Handler { get; }
    public FakePower Power { get; }
    public FakeNvidia Nvidia { get; }
    public FakeAmdSettings Amd { get; }
    public FakeAmdProfiles AmdProfiles { get; }
    public FakeIntelSettings Intel { get; }

    public TestWorld(params TweakBuilder[] tweaks) : this([], tweaks) { }

    public TestWorld(IEnumerable<ApexRig.Core.Dynamic.IDynamicTweakSource> sources, params TweakBuilder[] tweaks)
        : this(new FakePower(), sources, tweaks) { }

    public TestWorld(FakePower power, IEnumerable<ApexRig.Core.Dynamic.IDynamicTweakSource> sources, params TweakBuilder[] tweaks)
        : this(power, new FakeNvidia(), sources, tweaks) { }

    public TestWorld(FakeNvidia nvidia, IEnumerable<ApexRig.Core.Dynamic.IDynamicTweakSource> sources, params TweakBuilder[] tweaks)
        : this(new FakePower(), nvidia, sources, tweaks) { }

    public TestWorld(FakePower power, FakeNvidia nvidia, IEnumerable<ApexRig.Core.Dynamic.IDynamicTweakSource> sources,
        params TweakBuilder[] tweaks) : this(power, nvidia, new FakeAmdSettings(), new FakeAmdProfiles(), new FakeIntelSettings(), sources, tweaks) { }

    public TestWorld(FakeAmdSettings amd, FakeAmdProfiles amdProfiles, IEnumerable<ApexRig.Core.Dynamic.IDynamicTweakSource> sources,
        params TweakBuilder[] tweaks) : this(new FakePower(), new FakeNvidia(), amd, amdProfiles, new FakeIntelSettings(), sources, tweaks) { }

    public TestWorld(FakeIntelSettings intel, IEnumerable<ApexRig.Core.Dynamic.IDynamicTweakSource> sources, params TweakBuilder[] tweaks)
        : this(new FakePower(), new FakeNvidia(), new FakeAmdSettings(), new FakeAmdProfiles(), intel, sources, tweaks) { }

    private TestWorld(FakePower power, FakeNvidia nvidia, FakeAmdSettings amd, FakeAmdProfiles amdProfiles, FakeIntelSettings intel,
        IEnumerable<ApexRig.Core.Dynamic.IDynamicTweakSource> sources, params TweakBuilder[] tweaks)
    {
        Intel = intel;
        Power = power;
        Nvidia = nvidia;
        Amd = amd;
        AmdProfiles = amdProfiles;
        Settings = new SettingsStore(Path.Combine(_dir, "settings.json"));
        Handler = new ActionDispatcher(Reg, Svc, Tasks, Power, Nvidia, Amd, AmdProfiles, Intel);
        State = new CatalogState(TweakBuilder.Catalog(tweaks), () => new StateDetector(Handler, Windows, Conditions, User), Journal, sources);
        State.Refresh();
    }

    public BatchExecutor Executor() => new(Handler, Journal, RestorePoints, Shell, User, TimeProvider.System);

    public void MarkApplied(string tweakId) => Reg.Seed(RegHive.Machine, P, tweakId, new RegistryValue(RegKind.DWord, 1u));

    public void Dispose() => Directory.Delete(_dir, true);
}
