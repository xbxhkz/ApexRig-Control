using System.Text.RegularExpressions;

namespace ApexRig.Core.Cpu;

/// <summary>Where a CPU stands on Intel's 13th/14th Gen desktop Vmin Shift Instability issue.</summary>
public enum RaptorLakeVmin
{
    /// <summary>Not a 13th/14th Gen Core desktop processor: the issue doesn't concern it.</summary>
    NotRaptorLakeDesktop,
    /// <summary>13th/14th Gen desktop i5 non-K or i3, which Intel lists as not affected.</summary>
    Unaffected,
    /// <summary>13th/14th Gen desktop i5 K/KF/KS, i7 or i9: Intel's microcode fix applies.</summary>
    Affected,
}

/// <summary>Pure parsing of the processor name, vendor id and microcode revision Windows reports.</summary>
public static partial class CpuModel
{
    public static CpuVendor VendorFrom(string? vendorIdentifier) => vendorIdentifier switch
    {
        "GenuineIntel" => CpuVendor.Intel,
        "AuthenticAMD" => CpuVendor.Amd,
        _ => CpuVendor.Unknown,
    };

    /// <returns>The Core i-series model number with suffix (e.g. "14900K"), or null for other processors.</returns>
    public static string? IntelCoreModel(string name) => IntelCore().Match(name) is { Success: true } m ? m.Groups["model"].Value : null;

    /// <summary>13th/14th Gen Core desktop: a five-digit model starting 13 or 14 with a desktop suffix.</summary>
    public static bool IsRaptorLakeDesktop(string name) => RaptorLakeDesktop(name) is not null;

    /// <summary>
    /// Intel's rules for the Vmin Shift Instability issue (community.intel.com, "Intel Core 13th/14th Gen Instability
    /// Update", 2024-08-30, "Unaffected Products List"): 13th/14th Gen i5 non-K and i3 desktop processors, all mobile
    /// processors (including HX), 12th Gen and Core Ultra are not affected. The other 13th/14th Gen desktop i5/i7/i9
    /// processors are, and Intel's fix is microcode 0x12F or later (intel.com support article 000102331).
    /// </summary>
    public static RaptorLakeVmin VminClass(string name)
    {
        if (RaptorLakeDesktop(name) is not { } m) return RaptorLakeVmin.NotRaptorLakeDesktop;
        var tier = m.Groups["tier"].Value;
        var suffix = m.Groups["suffix"].Value;
        return tier == "3" || (tier == "5" && !suffix.StartsWith('K')) ? RaptorLakeVmin.Unaffected : RaptorLakeVmin.Affected;
    }

    /// <returns>The Ryzen model number with suffix (e.g. "9950X3D"), or null for other processors.</returns>
    public static string? AmdModel(string name) => Ryzen().Match(name) is { Success: true } m ? m.Groups["model"].Value : null;

    /// <summary>
    /// The microcode revision from <c>CentralProcessor\0\Update Revision</c>. Current Windows stores 4 bytes (the revision
    /// as a little-endian DWORD; 1A010000 = 0x11A on the owner's Core Ultra 9 275HX); older builds stored 8 bytes with
    /// the revision in the high DWORD.
    /// </summary>
    /// <returns>Null when the value is missing, has another length, or is zero.</returns>
    public static uint? MicrocodeFrom(byte[]? updateRevision)
    {
        uint value = updateRevision?.Length switch
        {
            4 => BitConverter.ToUInt32(updateRevision, 0),
            8 => BitConverter.ToUInt32(updateRevision, 4),
            _ => 0,
        };
        return value == 0 ? null : value;
    }

    private static Match? RaptorLakeDesktop(string name)
    {
        var m = IntelCore().Match(name);
        return m.Success && m.Groups["gen"].Value is "13" or "14" && m.Groups["digits"].Length == 5
               && m.Groups["suffix"].Value is "" or "K" or "KF" or "KS" or "F" or "T"
            ? m : null;
    }

    [GeneratedRegex(@"\bi(?<tier>[3579])-(?<model>(?<digits>(?<gen>\d{2})\d{2,3})(?<suffix>[A-Z]{0,2}))\b")]
    private static partial Regex IntelCore();

    [GeneratedRegex(@"\bRyzen\s+\d+\s+(?:PRO\s+)?(?<model>\d{4}[A-Z0-9]*)\b")]
    private static partial Regex Ryzen();
}
