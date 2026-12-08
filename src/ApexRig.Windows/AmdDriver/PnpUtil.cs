using System.Text.RegularExpressions;
using ApexRig.Core.AmdDriver;
using ApexRig.Core.NvidiaDriver.DeepClean;
using ApexRig.Windows.NvidiaDriver.DeepClean;

namespace ApexRig.Windows.AmdDriver;

/// <summary>pnputil.exe from System32. Arguments are validated before any process starts.</summary>
public sealed partial class PnpUtil : IPnpUtil
{
    [GeneratedRegex(@"^oem[0-9]+\.inf\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OemInf();

    public int AddDriver(string inf)
    {
        if (!Path.IsPathFullyQualified(inf) || !inf.EndsWith(".inf", StringComparison.OrdinalIgnoreCase) || !File.Exists(inf))
            throw new ArgumentException($"Not a driver INF file: {inf}", nameof(inf));
        return SystemTools.Run("pnputil.exe", "/add-driver", inf, "/install").ExitCode;
    }

    public int DeleteDriver(string oemInf)
    {
        if (!OemInf().IsMatch(oemInf)) throw new ArgumentException($"Not a driver store package name: {oemInf}", nameof(oemInf));
        return SystemTools.Run("pnputil.exe", "/delete-driver", oemInf, "/uninstall").ExitCode;
    }

    public IReadOnlyList<StoreDriver> EnumDrivers() => DriverStore.ListRaw();
}
