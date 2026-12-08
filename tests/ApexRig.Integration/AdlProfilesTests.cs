using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using ApexRig.Core.Platform;
using ApexRig.Windows.Amd;

namespace ApexRig.Integration;

public sealed class AdlProfilesTests
{
    [Fact]
    public void Layouts_match_headers()
    {
        // display-library commit 84c881cb, include/adl_structures.h + adl_defines.h
        Unsafe.SizeOf<Adl.PropertyRecordCreate>().ShouldBe(24);
        Adl.PropertyNameLength.ShouldBe(64);
        Adl.RecordHeader.ShouldBe(72);
        Adl.TypeDword.ShouldBe(2);
        Adl.TypeString.ShouldBe(5);
    }

    private static byte[] Record(string name, int type, byte[] data)
    {
        var b = new byte[(72 + data.Length + 3) / 4 * 4];
        Encoding.ASCII.GetBytes(name).CopyTo(b, 0);
        BitConverter.GetBytes(type).CopyTo(b, 64);
        BitConverter.GetBytes(data.Length).CopyTo(b, 68);
        data.CopyTo(b, 72);
        return b;
    }

    private static byte[] Profile(params byte[][] records) =>
        [.. BitConverter.GetBytes(records.Length), .. records.SelectMany(r => r)];

    [Fact]
    public void Parses_records_by_type()
    {
        var p = Adl.ParseProfile(Profile(
            Record("AnisoDegree", Adl.TypeDword, BitConverter.GetBytes(16u)),
            Record("Tessellation_OPTION", Adl.TypeString, Encoding.Unicode.GetBytes("2\0")),
            Record("Blob", 0, [0x31, 0x00]))).ShouldNotBeNull();
        p["AnisoDegree"].ShouldBe((Adl.TypeDword, "16"));
        p["Tessellation_OPTION"].ShouldBe((Adl.TypeString, "2"));
        p["Blob"].ShouldBe((0, "1"));
    }

    [Fact]
    public void Truncated_or_hostile_buffer_is_unreadable()
    {
        var good = Profile(Record("AnisoDegree", Adl.TypeDword, BitConverter.GetBytes(16u)));
        Adl.ParseProfile(good[..^4]).ShouldBeNull();                        // cut short
        Adl.ParseProfile([.. BitConverter.GetBytes(5), .. good[4..]]).ShouldBeNull();   // claims 5 records
        var huge = (byte[])good.Clone();
        BitConverter.GetBytes(int.MaxValue).CopyTo(huge, 4 + 68);           // data size beyond the buffer
        Adl.ParseProfile(huge).ShouldBeNull();
        Adl.ParseProfile([]).ShouldBeNull();
    }

    [Fact]
    public void No_amd_driver_is_unavailable()
    {
        if (NativeLibrary.TryLoad("atiadlxx.dll", out var h)) { NativeLibrary.Free(h); Assert.Skip("This PC has AMD's ADL."); }
        using var p = AdlProfiles.Create(Path.Combine(Path.GetTempPath(), $"apexrig-adl-{Guid.NewGuid():N}.json"));
        p.IsAvailable.ShouldBeFalse();
        p.UnavailableReason.ShouldNotBeNullOrWhiteSpace();
        p.Profiles().ShouldBeEmpty();
    }
}

public sealed class AdlProfilesStoreTests : IDisposable
{
    private sealed class FakeCalls : IAdlCalls
    {
        public Dictionary<string, Dictionary<string, (int, string)>> Created = new();
        public Dictionary<string, string> Assigned = new();      // exe → profile
        public Dictionary<string, (int, string)>? Effective;
        public int FailCreates;
        public int Reloads;
        public Dictionary<string, (int Type, string Value)>? Search(string exe) => Effective;
        public bool Create(string name, IReadOnlyList<(string Name, int Type, string Value)> props)
        {
            if (FailCreates-- > 0 || Created.ContainsKey(name)) return false;
            Created[name] = props.ToDictionary(p => p.Name, p => (p.Type, p.Value));
            return true;
        }
        public bool Remove(string name) => Created.Remove(name);
        public bool Assign(string exe, string profile) { Assigned[exe] = profile; return true; }
        public bool Unassign(string exe) => Assigned.Remove(exe);
        public void Reload() => Reloads++;
        public void Dispose() { }
    }

    private readonly string _store = Path.Combine(Path.GetTempPath(), $"apexrig-adl-{Guid.NewGuid():N}.json");
    private readonly FakeCalls _calls = new();
    public void Dispose() => File.Delete(_store);
    private AdlProfiles Open() => new(_calls, null, _store);

    [Fact]
    public void Create_copies_the_effective_settings_and_assigns_the_exe()
    {
        _calls.Effective = new() { ["AnisoDegree"] = (Adl.TypeDword, "8") };
        using var p = Open();
        p.CreateProfile("ApexRig: game.exe", "game.exe");
        _calls.Created["ApexRig: game.exe"]["AnisoDegree"].ShouldBe((Adl.TypeDword, "8"));
        _calls.Assigned["game.exe"].ShouldBe("ApexRig: game.exe");
        _calls.Reloads.ShouldBe(1);
        p.ProfileFor("game.exe")!.Name.ShouldBe("ApexRig: game.exe");
        p.ReadProperty("ApexRig: game.exe", "AnisoDegree").ShouldBe("8");
        Should.Throw<InvalidOperationException>(() => p.CreateProfile("ApexRig: game.exe", "game.exe"));
    }

    [Fact]
    public void Write_and_remove_recreate_the_profile_and_survive_a_restart()
    {
        using (var p = Open())
        {
            p.CreateProfile("ApexRig: game.exe", "game.exe");
            p.WriteProperty("ApexRig: game.exe", "Tessellation_OPTION", "2");
            p.WriteProperty("ApexRig: game.exe", "AnisoDegree", "16");
            p.RemoveProperty("ApexRig: game.exe", "Tessellation_OPTION");
        }
        _calls.Created["ApexRig: game.exe"].ShouldBe(new Dictionary<string, (int, string)> { ["AnisoDegree"] = (Adl.TypeString, "16") });
        _calls.Assigned["game.exe"].ShouldBe("ApexRig: game.exe");
        using var again = Open();
        again.Profiles().Single().ShouldBe(new AmdAppProfile("ApexRig: game.exe", ["game.exe"], false), new AppProfileComparer());
        again.ReadProperty("ApexRig: game.exe", "AnisoDegree").ShouldBe("16");
        again.ReadProperty("ApexRig: game.exe", "Tessellation_OPTION").ShouldBeNull();
    }

    [Fact]
    public void Refused_write_puts_the_old_profile_back()
    {
        using var p = Open();
        p.CreateProfile("ApexRig: game.exe", "game.exe");
        p.WriteProperty("ApexRig: game.exe", "AnisoDegree", "4");
        _calls.FailCreates = 1;
        Should.Throw<InvalidOperationException>(() => p.WriteProperty("ApexRig: game.exe", "AnisoDegree", "16"));
        _calls.Created["ApexRig: game.exe"]["AnisoDegree"].ShouldBe((Adl.TypeString, "4"));
        _calls.Assigned["game.exe"].ShouldBe("ApexRig: game.exe");
        p.ReadProperty("ApexRig: game.exe", "AnisoDegree").ShouldBe("4");
    }

    [Fact]
    public void Delete_unassigns_and_forgets()
    {
        using var p = Open();
        p.CreateProfile("ApexRig: game.exe", "game.exe");
        p.DeleteProfile("ApexRig: game.exe");
        _calls.Created.ShouldBeEmpty();
        _calls.Assigned.ShouldBeEmpty();
        p.Profiles().ShouldBeEmpty();
        Should.Throw<InvalidOperationException>(() => p.WriteProperty("ApexRig: game.exe", "AnisoDegree", "4"));
        Should.Throw<InvalidOperationException>(() => p.DeleteProfile("ApexRig: game.exe"));
    }

    [Fact]
    public void Corrupt_store_starts_empty()
    {
        File.WriteAllText(_store, "{ not json");
        using var p = Open();
        p.Profiles().ShouldBeEmpty();
    }

    private sealed class AppProfileComparer : IEqualityComparer<AmdAppProfile>
    {
        public bool Equals(AmdAppProfile? a, AmdAppProfile? b) =>
            a!.Name == b!.Name && a.IsPredefined == b.IsPredefined && a.Executables.SequenceEqual(b.Executables);
        public int GetHashCode(AmdAppProfile p) => p.Name.GetHashCode();
    }
}
