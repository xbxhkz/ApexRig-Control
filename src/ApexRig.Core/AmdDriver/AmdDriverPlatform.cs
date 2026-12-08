using ApexRig.Core.NvidiaDriver.DeepClean;

namespace ApexRig.Core.AmdDriver;

/// <summary>Downloads an AMD driver package from amd.com hosts only.</summary>
public interface IAmdDownloader
{
    /// <exception cref="InvalidOperationException">AMD refused (off-amd.com host or redirect, an HTML page, a tiny file) or the file is over 3 GB.</exception>
    Task DownloadAsync(Uri url, string file, IProgress<double> progress, CancellationToken ct);
}

/// <summary>Authenticode check plus "the signer is Advanced Micro Devices, Inc.".</summary>
public interface IAmdSignature
{
    bool IsSignedByAmd(string file);

    /// <summary>A driver catalog (.cat) validly signed by AMD or by Microsoft's hardware publisher (WHQL catalogs are Microsoft's).</summary>
    bool IsDriverCatalogTrusted(string cat);
}

/// <summary>pnputil.exe: exit code 0 is done, 3010 is done after a restart.</summary>
public interface IPnpUtil
{
    /// <summary><c>/add-driver "&lt;inf&gt;" /install</c>.</summary>
    int AddDriver(string inf);

    /// <summary><c>/delete-driver oemNN.inf /uninstall</c>.</summary>
    /// <exception cref="ArgumentException"><paramref name="oemInf"/> isn't an <c>oemNN.inf</c> name.</exception>
    int DeleteDriver(string oemInf);

    IReadOnlyList<StoreDriver> EnumDrivers();
}

/// <summary>AMD-signed display packages in the driver store, with the hardware ids of the present devices using each.</summary>
public interface IAmdDriverStore
{
    IReadOnlyList<(string OemInf, IReadOnlyList<string> BoundHardwareIds)> AmdDisplayPackages();
}

public static class AmdDriverMessages
{
    public const string Refused = "AMD's site refused the download — try 'Use a file I downloaded'";
    public const string TooLarge = "The package is larger than 3 GB, which isn't a driver package.";
}
