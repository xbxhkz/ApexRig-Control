using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using ApexRig.Core.NvidiaDriver.DeepClean;

namespace ApexRig.Windows.NvidiaDriver.DeepClean;

/// <summary>
/// The driver store, through <c>pnputil</c>: <c>/enum-drivers /format xml</c> (Windows 11 24H2+) or its English text
/// output on older builds. Signers are read only for packages whose provider names NVIDIA (the only ones a deep clean
/// can delete).
/// </summary>
public sealed partial class DriverStore
{
    /// <summary>Most <c>.sys</c> files checked for a signature in one package.</summary>
    private const int MaxSysFiles = 64;

    [GeneratedRegex(@"^oem[0-9]+\.inf\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OemInf();

    /// <summary>Every package, with <see cref="StoreDriver.Signer"/> for the vendor's providers (NVIDIA when none is given).</summary>
    public IReadOnlyList<StoreDriver> List(DeepCleanVendor? vendor = null) =>
        ListRaw().Select(d => IsProvider(vendor, d.Provider) ? d with { Signer = Signer(d.PublishedName) } : d).ToList();

    /// <summary>NVIDIA: any provider starting "NVIDIA" (as before 0.10). Other vendors: exactly one of their provider names.</summary>
    public static bool IsProvider(DeepCleanVendor? vendor, string? provider) =>
        vendor is null || vendor.Kind == DeepCleanVendorKind.Nvidia
            ? IsNvidiaProvider(provider)
            : provider is not null && vendor.Providers.Contains(provider, StringComparer.OrdinalIgnoreCase);

    /// <summary>Every package, without signers (cheap).</summary>
    /// <exception cref="InvalidOperationException">pnputil couldn't list the store.</exception>
    public static IReadOnlyList<StoreDriver> ListRaw()
    {
        var xml = SystemTools.Run("pnputil.exe", Encoding.UTF8, "/enum-drivers", "/format", "xml");
        if (xml.ExitCode == 0 && ParseXml(xml.Output) is { } parsed) return parsed;
        var text = SystemTools.Run("pnputil.exe", "/enum-drivers");
        if (text.ExitCode != 0) throw new InvalidOperationException($"pnputil couldn't list the driver store (exit code {text.ExitCode}).");
        return ParseText(text.Output);
    }

    /// <summary>Deletes the package, uninstalling it from any device using it first.</summary>
    /// <returns>true when it's gone (including when it already was).</returns>
    public static bool Delete(string oemInf, DeepCleanVendor? vendor = null) =>
        Delete(oemInf, ListRaw, Signer, args => SystemTools.Run("pnputil.exe", args), vendor);

    /// <summary>
    /// Lists the store again and deletes <paramref name="oemInf"/> only if it is still a package a deep clean may delete
    /// for <paramref name="vendor"/> (<see cref="DeepCleanPlanner.IsDriver"/>: its provider, allowed class, its signer; NVIDIA
    /// when none is given). <c>oemNN.inf</c> names are reused: one an uninstaller freed may now be another vendor's package.
    /// </summary>
    /// <returns>true when it's gone; false when it couldn't be deleted or is no longer the vendor's.</returns>
    public static bool Delete(string oemInf, Func<IReadOnlyList<StoreDriver>> list, Func<string, string?> signer,
        Func<string[], ToolResult> pnputil, DeepCleanVendor? vendor = null)
    {
        if (!OemInf().IsMatch(oemInf)) return false;
        var current = list().FirstOrDefault(d => d.PublishedName.Equals(oemInf, StringComparison.OrdinalIgnoreCase));
        if (current is null) return true;
        if (!DeepCleanPlanner.IsDriver(vendor ?? DeepCleanVendor.Nvidia, current with { Signer = signer(oemInf) })) return false;
        var r = pnputil(["/delete-driver", oemInf, "/uninstall", "/force"]);
        if (r.ExitCode is 0 or 3010) return true;   // 3010: done, a restart completes it
        return !list().Any(d => d.PublishedName.Equals(oemInf, StringComparison.OrdinalIgnoreCase));
    }

    public static bool IsNvidiaProvider(string? provider) =>
        provider is not null && provider.StartsWith("NVIDIA", StringComparison.OrdinalIgnoreCase);

    /// <summary><c>pnputil /enum-drivers /format xml</c>; null when it isn't that format.</summary>
    public static IReadOnlyList<StoreDriver>? ParseXml(string output)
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
            return root.Elements("Driver")
                .Select(d => new StoreDriver((string?)d.Attribute("DriverName") ?? "", (string?)d.Element("ProviderName") ?? "",
                    (string?)d.Element("ClassName") ?? "", null))
                .Where(d => d.PublishedName.Length > 0)
                .ToList();
        }
        catch (XmlException) { return null; }
    }

    /// <summary>pnputil's English text output (labels are localised elsewhere: then nothing is found, and nothing deleted).</summary>
    public static IReadOnlyList<StoreDriver> ParseText(string output) =>
        PnpText.Blocks(output)
            .Where(b => b.ContainsKey("Published Name"))
            .Select(b => new StoreDriver(b["Published Name"], b.GetValueOrDefault("Provider Name", ""), b.GetValueOrDefault("Class Name", ""), null))
            .ToList();

    /// <summary>
    /// Who signed the package: the embedded Authenticode signer of its own <c>.sys</c> files in the driver store
    /// (NVIDIA signs its binaries even when the catalog is Microsoft's WHQL signature), else its catalog's signer.
    /// </summary>
    public static string? Signer(string oemInf)
    {
        if (StoreFolder(oemInf) is not { } folder) return null;
        try
        {
            var sys = Directory.EnumerateFiles(folder, "*.sys", new EnumerationOptions
                {
                    RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true,
                })
                .Order(StringComparer.OrdinalIgnoreCase).Take(MaxSysFiles);
            foreach (var f in sys)
                if (NvidiaSignature.SignerSubject(f) is { } subject) return subject;
            foreach (var cat in Directory.EnumerateFiles(folder, "*.cat").Order(StringComparer.OrdinalIgnoreCase))
                if (NvidiaSignature.SignerSubject(cat) is { } subject) return subject;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return null;
    }

    /// <summary>The package's folder under <c>System32\DriverStore\FileRepository</c>, or null.</summary>
    public static unsafe string? StoreFolder(string oemInf)
    {
        if (!OemInf().IsMatch(oemInf)) return null;
        var buffer = stackalloc char[1024];
        if (!SetupGetInfDriverStoreLocation(oemInf, 0, 0, buffer, 1024, out var needed) || needed is <= 1 or > 1024) return null;
        var inf = new string(buffer, 0, needed - 1);
        var repository = Path.Combine(Environment.SystemDirectory, "DriverStore", "FileRepository") + Path.DirectorySeparatorChar;
        var folder = Path.GetDirectoryName(Path.GetFullPath(inf));
        return folder is not null && folder.StartsWith(repository, StringComparison.OrdinalIgnoreCase) ? folder : null;
    }

    [LibraryImport("setupapi.dll", EntryPoint = "SetupGetInfDriverStoreLocationW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool SetupGetInfDriverStoreLocation(string fileName, nint alternatePlatform, nint localeName, char* buffer,
        int bufferSize, out int requiredSize);
}

/// <summary>pnputil's text output: blank-line separated blocks of <c>Label:   value</c> lines.</summary>
internal static class PnpText
{
    public static IEnumerable<Dictionary<string, string>> Blocks(string output)
    {
        var block = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.Trim().Length == 0)
            {
                if (block.Count > 0) yield return block;
                block = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                continue;
            }
            var colon = line.IndexOf(':');
            if (colon <= 0) continue;
            block.TryAdd(line[..colon].Trim(), line[(colon + 1)..].Trim());
        }
        if (block.Count > 0) yield return block;
    }
}
