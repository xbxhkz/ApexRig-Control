using System.Diagnostics;
using ApexRig.Core.NvidiaDriver;

namespace ApexRig.Windows.NvidiaDriver;

/// <summary>
/// Extracts Intel graphics driver packages with the bundled full 7-Zip console (7z.exe + 7z.dll 26.06, LGPL): Intel's
/// installer is a PE whose files only 7z.dll's PE handler can read, which the standalone 7za.exe lacks. Both files are
/// written to a "7zip" folder beside the package (the admin-only work folder) and their SHA-256 checked before every run,
/// so 7z.exe can only load the 7z.dll that was checked.
/// </summary>
public sealed class SevenZipFull : IPackageExtractor
{
    /// <summary>SHA-256 of 7z.exe and 7z.dll from the official 7z2606-x64.exe (sha256 9b697f65…42ec, ip7z/7zip release 26.06).</summary>
    public const string ExeSha256 = "dc0493429fe28136fcb177a0e77c9875cbb3b0bff5f2f8eeba4df302e98cef76";
    public const string DllSha256 = "500db9eb17f3c21b729ba41dd02ecfe1823da05028c7e4ba129084cc74cc364e";

    /// <returns>The path of 7z.exe.</returns>
    public static string WriteTo(string folder)
    {
        var dir = Path.Combine(folder, "7zip");
        Directory.CreateDirectory(dir);
        foreach (var name in new[] { "7z.exe", "7z.dll" })
        {
            using var res = typeof(SevenZipFull).Assembly.GetManifestResourceStream("tools/" + name)
                ?? throw new InvalidOperationException($"{name} is missing from this build.");
            using var f = File.Create(Path.Combine(dir, name));
            res.CopyTo(f);
        }
        return Path.Combine(dir, "7z.exe");
    }

    public async Task ExtractAsync(string package, string destination, CancellationToken ct)
    {
        var exe = WriteTo(Path.GetDirectoryName(Path.GetFullPath(package))!);
        if (SevenZip.Sha256Of(exe) != ExeSha256 || SevenZip.Sha256Of(Path.Combine(Path.GetDirectoryName(exe)!, "7z.dll")) != DllSha256)
            throw new InvalidOperationException("The bundled 7-Zip doesn't match its expected checksum.");
        Directory.CreateDirectory(destination);

        var psi = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in new[] { "x", package, "-o" + destination, "-y", "-bso0", "-bsp0" }) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("Couldn't start 7-Zip.");
        var stdout = p.StandardOutput.ReadToEndAsync(ct);
        var stderr = p.StandardError.ReadToEndAsync(ct);
        try { await p.WaitForExitAsync(ct); }
        catch (OperationCanceledException)
        {
            try { p.Kill(entireProcessTree: true); await p.WaitForExitAsync(CancellationToken.None); } catch (InvalidOperationException) { }
            throw;
        }
        await stdout;
        // Exit 1 is "warnings": Intel's PE reports a header checksum warning, yet every file extracts.
        if (p.ExitCode is not (0 or 1))
            throw new InvalidOperationException($"7-Zip couldn't extract the package (exit {p.ExitCode}): {(await stderr).Trim()}");
    }
}
