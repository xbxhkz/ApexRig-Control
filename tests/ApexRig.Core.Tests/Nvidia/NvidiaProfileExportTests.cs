using System.Text;
using ApexRig.Core.Nvidia;
using ApexRig.Core.Platform;

namespace ApexRig.Core.Tests.Nvidia;

public class NvidiaProfileExportTests
{
    private static bool Known(uint id) => id is 0x10835002 or 0x1057EB71;

    private static NvidiaSetting Dword(uint id, uint v) => new(id, null, NvidiaSettingType.Dword, v, 0, true, NvidiaValueSource.Profile);

    [Fact]
    public void Export_import_roundtrip()
    {
        var json = NvidiaProfileExport.Export("Cyberpunk 2077",
            [Dword(0x10835002, 60), Dword(0x1057EB71, 1), new NvidiaSetting(0x2, null, NvidiaSettingType.String, null, null, true, NvidiaValueSource.Profile)]);
        json.ShouldContain("\"format\": \"apexrig-nvidia-profile\"");
        json.ShouldContain("\"0x10835002\"");

        var r = NvidiaProfileExport.Import(json, Known);
        r.Error.ShouldBeNull();
        r.Profile.ShouldBe("Cyberpunk 2077");
        r.Settings.ShouldBe([(0x10835002u, 60u), (0x1057EB71u, 1u)]);
        r.Skipped.ShouldBe(0);
    }

    [Fact]
    public void Import_rejects_oversized_and_too_many()
    {
        var big = "{\"format\":\"apexrig-nvidia-profile\",\"version\":1,\"profile\":\"x\",\"settings\":[],\"pad\":\"" + new string('a', 2_000_000) + "\"}";
        NvidiaProfileExport.Import(big, Known).Error.ShouldNotBeNull();

        var sb = new StringBuilder("{\"format\":\"apexrig-nvidia-profile\",\"version\":1,\"profile\":\"x\",\"settings\":[");
        for (var i = 0; i < 10_000; i++) sb.Append(i == 0 ? "" : ",").Append("{\"id\":\"0x10835002\",\"value\":1}");
        sb.Append("]}");
        var many = NvidiaProfileExport.Import(sb.ToString(), Known);
        many.Error.ShouldNotBeNull();
        many.Error.ShouldContain("500");
        many.Settings.ShouldBeEmpty();
    }

    [Fact]
    public void Import_skips_unknown_and_non_dword_ids_with_count()
    {
        var r = NvidiaProfileExport.Import("""
            {"format":"apexrig-nvidia-profile","version":1,"profile":"Base Profile",
             "settings":[{"id":"0x10835002","value":30},{"id":"0x7EADBEEF","value":1},{"id":"0x00000002","value":1}]}
            """, Known);
        r.Error.ShouldBeNull();
        r.Settings.ShouldBe([(0x10835002u, 30u)]);
        r.Skipped.ShouldBe(2);
    }

    [Theory]
    [InlineData("""{"format":"apexrig-nvidia-profile","version":1,"profile":"x","settings":[{"id":"0x10835002","value":"60"}]}""")]
    [InlineData("""{"format":"apexrig-nvidia-profile","version":1,"profile":"x","settings":[{"id":10835002,"value":60}]}""")]
    [InlineData("""{"format":"apexrig-nvidia-profile","version":1,"profile":"x","settings":[],"extra":1}""")]
    [InlineData("""{"format":"something-else","version":1,"profile":"x","settings":[]}""")]
    [InlineData("""{"format":"apexrig-nvidia-profile","version":2,"profile":"x","settings":[]}""")]
    [InlineData("""{"format":"apexrig-nvidia-profile","version":1,"profile":"","settings":[]}""")]
    [InlineData("""{"format":"apexrig-nvidia-profile","version":1,"profile":"x","settings":[{"id":"0x10835002","value":-1}]}""")]
    [InlineData("not json")]
    [InlineData("[]")]
    public void Import_rejects_wrong_types_and_unknown_properties(string json)
    {
        var r = NvidiaProfileExport.Import(json, Known);
        r.Error.ShouldNotBeNull();
        r.Settings.ShouldBeEmpty();
    }
}
