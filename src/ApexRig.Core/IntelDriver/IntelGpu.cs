using System.Reflection;
using System.Text.RegularExpressions;

namespace ApexRig.Core.IntelDriver;

/// <summary>An Intel display device on this PC.</summary>
/// <param name="HardwareId">Upper-case <c>PCI\VEN_8086&amp;DEV_xxxx</c>.</param>
/// <param name="DriverVersion">Windows' driver numbering (e.g. <c>32.0.101.6629</c>), or null when none is installed.</param>
public sealed record IntelGpu(string Name, string HardwareId, string? DriverVersion);

/// <summary>The Intel display devices Windows reports (any driver, including Microsoft Basic Display Adapter).</summary>
public interface IIntelGpuInfo
{
    IReadOnlyList<IntelGpu> All();
}

public static class IntelGpus
{
    /// <summary><c>PCI\VEN_8086&amp;DEV_7D67&amp;SUBSYS…\3&amp;…</c> → <c>PCI\VEN_8086&amp;DEV_7D67</c>; null for anything else.</summary>
    public static string? HardwareIdFrom(string? pnpDeviceId)
    {
        var parts = (pnpDeviceId ?? "").Split('\\');
        if (parts.Length < 2 || !parts[0].Equals("PCI", StringComparison.OrdinalIgnoreCase)) return null;
        var tokens = parts[1].Split('&');
        if (tokens.Length < 2 || !tokens[0].Equals("VEN_8086", StringComparison.OrdinalIgnoreCase)
            || !tokens[1].StartsWith("DEV_", StringComparison.OrdinalIgnoreCase) || tokens[1].Length != 8) return null;
        return $@"PCI\VEN_8086&{tokens[1].ToUpperInvariant()}";
    }

    /// <summary>The GPU whose name matches the adapter IGCL drives (the one the Curated tab changes), else the first.</summary>
    public static IntelGpu? Choose(IReadOnlyList<IntelGpu> all, string? igclAdapterName)
    {
        var wanted = igclAdapterName?.Trim();
        return (string.IsNullOrEmpty(wanted) ? null : all.FirstOrDefault(g => g.Name.Trim().Equals(wanted, StringComparison.OrdinalIgnoreCase)))
               ?? all.FirstOrDefault();
    }
}

/// <summary>Intel's driver packages are split by GPU generation.</summary>
public enum IntelDriverFamily { ArcAndCoreUltra, Gen11To14, Other }

/// <summary>Which of Intel's download pages fits the GPU (intel.com can't be read by ApexRig, so the user's browser opens it).</summary>
public static partial class IntelDriverPages
{
    public static readonly Uri ArcAndCoreUltra = new("https://www.intel.com/content/www/us/en/download/785597/intel-arc-graphics-windows.html");
    public static readonly Uri Gen11To14 = new("https://www.intel.com/content/www/us/en/download/864990/intel-11th-14th-gen-processor-graphics-windows.html");
    public static readonly Uri Assistant = new("https://www.intel.com/content/www/us/en/support/detect.html");

    /// <param name="isArc">The GPU is an Arc discrete card.</param>
    /// <param name="cpuName">The processor's brand string; an integrated GPU's family follows the CPU.</param>
    public static IntelDriverFamily Family(bool isArc, string? cpuName)
    {
        if (isArc) return IntelDriverFamily.ArcAndCoreUltra;
        var name = cpuName ?? "";
        if (CoreUltra().IsMatch(name)) return IntelDriverFamily.ArcAndCoreUltra;
        return CoreGeneration(name) is >= 11 and <= 14 || CoreSeries().IsMatch(name)
            ? IntelDriverFamily.Gen11To14
            : IntelDriverFamily.Other;
    }

    public static Uri Page(IntelDriverFamily family) => family switch
    {
        IntelDriverFamily.ArcAndCoreUltra => ArcAndCoreUltra,
        IntelDriverFamily.Gen11To14 => Gen11To14,
        _ => Assistant,
    };

    public static string Describe(IntelDriverFamily family) => family switch
    {
        IntelDriverFamily.ArcAndCoreUltra => "Intel Arc & Core Ultra graphics driver",
        IntelDriverFamily.Gen11To14 => "Intel 11th–14th Gen processor graphics driver",
        _ => "Intel's Driver & Support Assistant (finds the right driver for older Intel graphics)",
    };

    /// <summary>i3/i5/i7/i9 generation: five digits → the first two (12700H → 12); four → 11 only for 11xx (1165G7),
    /// else the first digit (8700K → 8, 1065G7 → 10).</summary>
    internal static int? CoreGeneration(string cpuName)
    {
        if (CoreI().Match(cpuName) is not { Success: true } m) return null;
        var d = m.Groups["d"].Value;
        if (d.Length == 5) return int.Parse(d[..2], System.Globalization.CultureInfo.InvariantCulture);
        return d.StartsWith("11", StringComparison.Ordinal) ? 11 : d.StartsWith("10", StringComparison.Ordinal) ? 10 : d[0] - '0';
    }

    [GeneratedRegex(@"\bi[3579]-(?<d>\d{4,5})(?!\d)", RegexOptions.IgnoreCase)]
    private static partial Regex CoreI();

    // "Intel(R) Core(TM) Ultra 9 275HX"
    [GeneratedRegex(@"\bCore\S*\s+Ultra\b", RegexOptions.IgnoreCase)]
    private static partial Regex CoreUltra();

    // Core 3/5/7 series 1 and 2 ("Intel(R) Core(TM) 7 150U"): Raptor Lake graphics, the 11th–14th Gen driver.
    [GeneratedRegex(@"\bCore\S*\s+[357]\s+\d{3}[A-Z]{0,2}\b", RegexOptions.IgnoreCase)]
    private static partial Regex CoreSeries();
}

/// <summary>Reads which Intel GPUs a display INF lists (version and comparison: <see cref="AmdDriver.AmdInf"/>).</summary>
public static partial class IntelInf
{
    public const string WrongGpu =
        "This driver doesn't support your Intel graphics — Intel publishes a separate driver for it. Use 'Open Intel's download page' " +
        "to get the right one.";

    /// <summary>Every PCI\VEN_8086&amp;DEV_xxxx named on a model line (one with '='), upper-case; ';' comments ignored.</summary>
    public static IReadOnlySet<string> SupportedIds(string infText)
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in infText.Split('\n'))
        {
            var semi = raw.IndexOf(';');
            var line = semi >= 0 ? raw[..semi] : raw;
            if (!line.Contains('=')) continue;
            foreach (Match m in DeviceId().Matches(line)) ids.Add(m.Value.ToUpperInvariant());
        }
        return ids;
    }

    [GeneratedRegex(@"PCI\\VEN_8086&DEV_[0-9A-F]{4}", RegexOptions.IgnoreCase)]
    private static partial Regex DeviceId();
}

/// <summary>
/// Build switch: ApexRig installing Intel drivers itself (pnputil) stays off until tested on Intel hardware. Until then only
/// Intel's own installer is offered, after ApexRig's checks.
/// </summary>
public static class IntelDriverSwitch
{
    public const string OffMessage =
        "Installing the driver only isn't switched on yet: ApexRig hasn't been tested doing it on Intel graphics. Until it is, " +
        "use Intel's installer below — ApexRig has already checked it's Intel's and fits your graphics.";

    /// <summary>From the MSBuild property IntelDriverInstallEnabled (default false).</summary>
    public static bool InstallEnabled { get; } = string.Equals(
        typeof(IntelDriverSwitch).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "ApexRig.IntelDriverInstallEnabled")?.Value, "true", StringComparison.OrdinalIgnoreCase);
}

/// <summary>Authenticode check plus "the signer is Intel Corporation".</summary>
public interface IIntelSignature
{
    bool IsSignedByIntel(string file);

    /// <summary>A driver catalog (.cat) validly signed by Intel or by Microsoft's hardware publisher (WHQL).</summary>
    bool IsDriverCatalogTrusted(string cat);
}
