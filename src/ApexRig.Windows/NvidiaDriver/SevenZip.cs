using System.Diagnostics;
using System.Security.Cryptography;
using ApexRig.Core.NvidiaDriver;

namespace ApexRig.Windows.NvidiaDriver;

/// <summary>
/// Extracts NVIDIA's self-extracting packages with the bundled 7-Zip console (7za.exe 26.06, LGPL). The exe is written
/// next to the package (the admin-only work folder) and its SHA-256 is checked against <see cref="ExpectedSha256"/>
/// before every run.
/// </summary>
public sealed class SevenZip : IPackageExtractor
{
    /// <summary>SHA-256 of 7za.exe from the official 7z2606-extra.7z (archive sha256 396c180f…e104, ip7z/7zip release 26.06).</summary>
    public const string ExpectedSha256 = "dd3757f31c97e33776f2590317d4fb12f2da075db3dbb1e3f94d0f2a01d84ffa";

    public static string WriteTo(string folder)
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, "7za.exe");
        using var res = typeof(SevenZip).Assembly.GetManifestResourceStream("tools/7za.exe")
            ?? throw new InvalidOperationException("7za.exe is missing from this build.");
        using (var f = File.Create(path)) res.CopyTo(f);
        return path;
    }

    public static string Sha256Of(string file)
    {
        using var s = File.OpenRead(file);
        return Convert.ToHexStringLower(SHA256.HashData(s));
    }

    public async Task ExtractAsync(string package, string destination, CancellationToken ct)
    {
        var exe = WriteTo(Path.GetDirectoryName(Path.GetFullPath(package))!);
        if (Sha256Of(exe) != ExpectedSha256) throw new InvalidOperationException("The bundled 7-Zip doesn't match its expected checksum.");
        Directory.CreateDirectory(destination);

        var psi = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in new[] { "x", package, "-o" + destination, "-y", "-bso0", "-bsp0" }) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("Couldn't start 7-Zip.");
        var stderr = p.StandardError.ReadToEndAsync(ct);
        try { await p.WaitForExitAsync(ct); }
        catch (OperationCanceledException)
        {
            try { p.Kill(entireProcessTree: true); await p.WaitForExitAsync(CancellationToken.None); } catch (InvalidOperationException) { }
            throw;
        }
        if (p.ExitCode != 0)
            throw new InvalidOperationException($"7-Zip couldn't extract the package (exit {p.ExitCode}): {(await stderr).Trim()}");
    }
}
