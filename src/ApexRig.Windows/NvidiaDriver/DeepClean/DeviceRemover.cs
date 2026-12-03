using System.Text;
using System.Xml;
using System.Xml.Linq;
using ApexRig.Core.NvidiaDriver.DeepClean;

namespace ApexRig.Windows.NvidiaDriver.DeepClean;

/// <summary>Present devices and <c>pnputil /remove-device</c>.</summary>
public static class DeviceRemover
{
    /// <summary>Present (connected) devices with their setup class.</summary>
    /// <exception cref="InvalidOperationException">pnputil couldn't list the devices.</exception>
    public static IReadOnlyList<PnpDevice> List()
    {
        var xml = SystemTools.Run("pnputil.exe", Encoding.UTF8, "/enum-devices", "/connected", "/format", "xml");
        if (xml.ExitCode == 0 && ParseXml(xml.Output) is { } parsed) return parsed;
        var text = SystemTools.Run("pnputil.exe", "/enum-devices", "/connected");
        if (text.ExitCode != 0) throw new InvalidOperationException($"pnputil couldn't list the devices (exit code {text.ExitCode}).");
        return ParseText(text.Output);
    }

    /// <returns>true when the device is gone (including when it already was).</returns>
    public static bool Remove(string instanceId)
    {
        if (string.IsNullOrWhiteSpace(instanceId) || instanceId.Contains('"') || instanceId.StartsWith('/')) return false;
        var r = SystemTools.Run("pnputil.exe", "/remove-device", instanceId);
        if (r.ExitCode is 0 or 3010) return true;
        return !List().Any(d => d.InstanceId.Equals(instanceId, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary><c>pnputil /enum-devices /format xml</c>; null when it isn't that format.</summary>
    public static IReadOnlyList<PnpDevice>? ParseXml(string output)
    {
        var start = output.IndexOf("<?xml", StringComparison.Ordinal);
        if (start < 0) start = output.IndexOf("<PnpUtil", StringComparison.Ordinal);
        if (start < 0) return null;
        try
        {
            using var reader = XmlReader.Create(new StringReader(output[start..]),
                new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            var root = XDocument.Load(reader).Root;
            if (root?.Name.LocalName != "PnpUtil") return null;
            return root.Elements("Device")
                .Select(d => new PnpDevice((string?)d.Attribute("InstanceId") ?? "", (string?)d.Element("ClassName") ?? ""))
                .Where(d => d.InstanceId.Length > 0)
                .ToList();
        }
        catch (XmlException) { return null; }
    }

    /// <summary>pnputil's English text output.</summary>
    public static IReadOnlyList<PnpDevice> ParseText(string output) =>
        PnpText.Blocks(output)
            .Where(b => b.ContainsKey("Instance ID"))
            .Select(b => new PnpDevice(b["Instance ID"], b.GetValueOrDefault("Class Name", "")))
            .ToList();
}
