namespace ApexRig.Core.NvidiaDriver;

public interface IDriverDownloader
{
    /// <exception cref="InvalidOperationException">non-NVIDIA final URL, or the package is larger than the cap.</exception>
    /// <remarks>A failed or cancelled download leaves no partial file behind.</remarks>
    Task DownloadAsync(Uri url, string file, IProgress<double> progress, CancellationToken ct);
}

public interface INvidiaSignature
{
    /// <summary>Valid Authenticode signature whose signer organisation is NVIDIA Corporation.</summary>
    bool IsSignedByNvidia(string file);
}

public interface IPackageExtractor
{
    Task ExtractAsync(string package, string destination, CancellationToken ct);
}

public interface IDriverInstaller
{
    /// <summary>Runs <c>setup.exe -s -n</c>, with <c>-clean</c> appended for NVIDIA's clean install (settings reset to defaults).</summary>
    /// <returns>setup.exe's exit code (0 success, 1 success with reboot needed).</returns>
    Task<int> InstallAsync(string root, bool clean, CancellationToken ct);

    /// <summary>NVIDIA package names installed on this PC (from NVIDIA's uninstall entries).</summary>
    IReadOnlyList<string> InstalledPackages();

    /// <returns>false when the package isn't installed, its uninstall entry isn't NVIDIA's, or uninstalling failed.</returns>
    Task<bool> UninstallAsync(string package, CancellationToken ct);

    /// <summary>Where NVIDIA's installer writes its logs (shown to the user on failure).</summary>
    string LogFolder { get; }
}

/// <summary>Resets every NVIDIA driver profile setting to the driver's defaults (NvAPI <c>DRS_RestoreAllDefaults</c>).</summary>
public interface INvidiaDefaults
{
    /// <returns>false when NVIDIA's driver API isn't available or the reset failed (never throws).</returns>
    bool RestoreAllDefaults();
}

public interface IDiskSpace
{
    long FreeBytes(string path);
    IReadOnlyList<string> FixedDrives();
}

/// <summary>
/// Validates NVIDIA uninstall strings before the elevated app runs one: only
/// "%windir%\SysWOW64\RunDll32.EXE" "%ProgramFiles%\NVIDIA Corporation\Installer2\...\NVI2.DLL",UninstallPackage &lt;package&gt;
/// for exactly the expected package is accepted.
/// </summary>
public static class UninstallCommand
{
    public static bool TryParse(string? uninstallString, string package, string windowsDir, string programFiles,
        out string exe, out string arguments)
    {
        exe = arguments = "";
        if (string.IsNullOrWhiteSpace(uninstallString)) return false;
        var m = System.Text.RegularExpressions.Regex.Match(uninstallString.Trim(),
            "^\"(?<exe>[^\"]+)\"\\s+\"(?<dll>[^\"]+)\",UninstallPackage (?<pkg>[A-Za-z0-9_.\\-]+)$");
        if (!m.Success) return false;

        var rundll = Path.GetFullPath(m.Groups["exe"].Value);
        var dll = Path.GetFullPath(m.Groups["dll"].Value);
        var expectedRundll = Path.GetFullPath(Path.Combine(windowsDir, "SysWOW64", "RunDll32.EXE"));
        var installerRoot = Path.GetFullPath(Path.Combine(programFiles, "NVIDIA Corporation", "Installer2")) + Path.DirectorySeparatorChar;

        if (!rundll.Equals(expectedRundll, StringComparison.OrdinalIgnoreCase)) return false;
        if (!dll.StartsWith(installerRoot, StringComparison.OrdinalIgnoreCase)) return false;
        if (!Path.GetFileName(dll).Equals("NVI2.DLL", StringComparison.OrdinalIgnoreCase)) return false;
        if (!m.Groups["pkg"].Value.Equals(package, StringComparison.Ordinal)) return false;

        exe = m.Groups["exe"].Value;
        arguments = $"\"{m.Groups["dll"].Value}\",UninstallPackage {package} -silent";
        return true;
    }
}

/// <summary>NVIDIA's driver lookup (implemented by <see cref="DriverCatalogClient"/>). Never throws for network problems.</summary>
public interface IDriverCatalog
{
    Task<int?> FindProductIdAsync(string gpuName, CancellationToken ct);
    Task<IReadOnlyList<DriverRelease>> ReleasesAsync(int pfid, DriverBranch branch, CancellationToken ct);
}

/// <param name="DriverVersion">NVIDIA's numbering (e.g. "591.47"), or null when Windows doesn't report one.</param>
public sealed record NvidiaGpu(string Name, string? DriverVersion);

public interface IGpuInfo
{
    /// <returns>The first NVIDIA display adapter, or null when there is none (or it can't be read).</returns>
    NvidiaGpu? Find();
}

public static class NvidiaVersion
{
    /// <summary>
    /// Windows reports NVIDIA drivers as e.g. "32.0.15.9147"; NVIDIA's own number is the last five digits of the
    /// last two parts: 1[5 9147] → "591.47".
    /// </summary>
    public static string? FromWindows(string? windowsVersion)
    {
        var parts = windowsVersion?.Split('.');
        if (parts is not { Length: 4 } || !parts.All(p => p.Length > 0 && p.All(char.IsAsciiDigit))) return null;
        var digits = parts[2] + parts[3].PadLeft(4, '0');
        if (digits.Length < 5) return null;
        var d = digits[^5..];
        var major = int.Parse(d[..3], System.Globalization.CultureInfo.InvariantCulture);
        return major < 100 ? null : $"{major}.{d[3..]}";   // NVIDIA's numbering has been 3 digits since 2008
    }
}
