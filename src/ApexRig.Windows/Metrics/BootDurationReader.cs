using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.Xml.Linq;

namespace ApexRig.Windows.Metrics;

/// <summary>Last boot duration from Windows' own boot performance log (event 100, BootTime in ms).</summary>
public sealed class BootDurationReader
{
    private const string Log = "Microsoft-Windows-Diagnostics-Performance/Operational";

    public double? LastBootSeconds(out string? reason)
    {
        try
        {
            var query = new EventLogQuery(Log, PathType.LogName, "*[System[(EventID=100)]]") { ReverseDirection = true };
            using var reader = new EventLogReader(query);
            using var record = reader.ReadEvent();
            if (record is null)
            {
                reason = "Windows hasn't recorded a boot time yet.";
                return null;
            }
            XNamespace ns = "http://schemas.microsoft.com/win/2004/08/events/event";
            var bootTime = XDocument.Parse(record.ToXml()).Descendants(ns + "Data")
                .FirstOrDefault(d => (string?)d.Attribute("Name") == "BootTime")?.Value;
            if (bootTime is null || !double.TryParse(bootTime, NumberStyles.Float, CultureInfo.InvariantCulture, out var ms))
            {
                reason = "The boot record didn't include a boot time.";
                return null;
            }
            reason = null;
            return ms / 1000.0;
        }
        catch (Exception ex) when (ex is EventLogException or UnauthorizedAccessException or System.Xml.XmlException)
        {
            reason = $"The boot performance log couldn't be read ({ex.Message}).";
            return null;
        }
    }
}
