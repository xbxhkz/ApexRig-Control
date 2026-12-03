using System.Diagnostics;
using ApexRig.Core.NvidiaDriver;
using Microsoft.Win32;

namespace ApexRig.Windows.NvidiaDriver;

/// <summary>Runs NVIDIA's installer silently and NVIDIA's own per-package uninstallers (validated before running).</summary>
public sealed class DriverInstaller : IDriverInstaller
{
    public const string NvidiaUninstallPrefix = "{B2FE1952-0186-46C3-BAEC-A80AA35AC5B8}_";
    private const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";

    public string LogFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "NVIDIA");

    public async Task<int> InstallAsync(string root, bool clean, CancellationToken ct)
    {
        var setup = Path.Combine(root, "setup.exe");
        var psi = new ProcessStartInfo(setup) { UseShellExecute = false, WorkingDirectory = root };
        psi.ArgumentList.Add("-s");   // silent
        psi.ArgumentList.Add("-n");   // don't reboot
        if (clean) psi.ArgumentList.Add("-clean");   // NVIDIA's clean install: driver settings back to defaults
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("Couldn't start NVIDIA's installer.");
        // Never kill the installer mid-way: cancelling only stops waiting for it.
        await p.WaitForExitAsync(ct);
        return p.ExitCode;
    }

    public IReadOnlyList<string> InstalledPackages()
    {
        using var key = Registry.LocalMachine.OpenSubKey(UninstallKey);
        return key?.GetSubKeyNames()
            .Where(n => n.StartsWith(NvidiaUninstallPrefix, StringComparison.OrdinalIgnoreCase))
            .Select(n => n[NvidiaUninstallPrefix.Length..])
            .ToList() ?? [];
    }

    public async Task<bool> UninstallAsync(string package, CancellationToken ct)
    {
        using var key = Registry.LocalMachine.OpenSubKey($@"{UninstallKey}\{NvidiaUninstallPrefix}{package}");
        if (key?.GetValue("UninstallString") is not string command) return false;
        if (!UninstallCommand.TryParse(command, package, Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), out var exe, out var args))
            return false;
        using var p = Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = false });
        if (p is null) return false;
        await p.WaitForExitAsync(ct);
        return p.ExitCode == 0;
    }
}

/// <summary>Free space and fixed drives.</summary>
public sealed class DiskSpace : IDiskSpace
{
    public long FreeBytes(string path) => new DriveInfo(Path.GetPathRoot(Path.GetFullPath(path))!).AvailableFreeSpace;

    public IReadOnlyList<string> FixedDrives() =>
        DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady).Select(d => d.RootDirectory.FullName).ToList();
}
