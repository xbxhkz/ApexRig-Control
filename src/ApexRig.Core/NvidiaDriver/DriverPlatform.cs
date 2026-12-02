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
    /// <returns>setup.exe's exit code (0 success, 1 success with reboot needed).</returns>
    Task<int> InstallAsync(string root, CancellationToken ct);

    /// <summary>NVIDIA package names installed on this PC (from NVIDIA's uninstall entries).</summary>
    IReadOnlyList<string> InstalledPackages();

    /// <returns>false when the package isn't installed, its uninstall entry isn't NVIDIA's, or uninstalling failed.</returns>
    Task<bool> UninstallAsync(string package, CancellationToken ct);

    /// <summary>Where NVIDIA's installer writes its logs (shown to the user on failure).</summary>
    string LogFolder { get; }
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
