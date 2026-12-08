namespace ApexRig.Core.AmdDriver;

/// <summary>An AMD display device on this PC.</summary>
/// <param name="HardwareId">Upper-case <c>PCI\VEN_1002&amp;DEV_xxxx</c>.</param>
/// <param name="DriverVersion">Windows' driver numbering (e.g. <c>32.0.21001.9</c>), or null when none is installed.</param>
public sealed record AmdCard(string Name, string HardwareId, string? DriverVersion);

/// <summary>The AMD display devices Windows reports (any driver, including Microsoft Basic Display Adapter).</summary>
public interface IAmdCardInfo
{
    IReadOnlyList<AmdCard> All();
}

public static class AmdCards
{
    /// <summary><c>PCI\VEN_1002&amp;DEV_7550&amp;SUBSYS…\4&amp;…</c> → <c>PCI\VEN_1002&amp;DEV_7550</c>; null unless the device-id part
    /// starts with an AMD vendor and a device token.</summary>
    public static string? HardwareIdFrom(string? pnpDeviceId)
    {
        var parts = (pnpDeviceId ?? "").Split('\\');
        if (parts.Length < 2 || !parts[0].Equals("PCI", StringComparison.OrdinalIgnoreCase)) return null;
        var tokens = parts[1].Split('&');
        if (tokens.Length < 2 || !tokens[0].Equals("VEN_1002", StringComparison.OrdinalIgnoreCase)
            || !tokens[1].StartsWith("DEV_", StringComparison.OrdinalIgnoreCase) || tokens[1].Length != 8) return null;
        return $@"PCI\VEN_1002&{tokens[1].ToUpperInvariant()}";
    }

    /// <summary>The card whose name matches the GPU ADLX picked (its discrete GPU), else the first.</summary>
    public static AmdCard? Choose(IReadOnlyList<AmdCard> all, string? adlxGpuName)
    {
        var wanted = adlxGpuName?.Trim();
        return (string.IsNullOrEmpty(wanted) ? null : all.FirstOrDefault(c => c.Name.Trim().Equals(wanted, StringComparison.OrdinalIgnoreCase)))
               ?? all.FirstOrDefault();
    }
}
