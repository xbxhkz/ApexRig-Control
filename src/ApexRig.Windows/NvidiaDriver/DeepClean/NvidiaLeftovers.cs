using System.ServiceProcess;
using System.Text.RegularExpressions;
using ApexRig.Core.NvidiaDriver.DeepClean;
using Microsoft.Win32;

namespace ApexRig.Windows.NvidiaDriver.DeepClean;

/// <summary>
/// NVIDIA's leftover services, folders and registry keys. Every entry of the plan is checked against the fixed
/// allowlist again before anything is deleted; folders are deleted without following links; locked files are left and
/// reported.
/// </summary>
public static partial class NvidiaLeftovers
{
    public const string DisplayService = "nvlddmkm";
    private static readonly TimeSpan StopWait = TimeSpan.FromSeconds(30);

    private static readonly string[] MachineKeys = [@"SOFTWARE\NVIDIA Corporation", @"SOFTWARE\WOW6432Node\NVIDIA Corporation"];

    [GeneratedRegex(@"^HKU\\(?<sid>S-1-[0-9]+(-[0-9]+)+)\\Software\\NVIDIA Corporation\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex UserKey();

    /// <returns>What couldn't be removed.</returns>
    public static IReadOnlyList<string> Remove(DeepCleanPlan plan)
    {
        var left = new List<string>();

        foreach (var name in plan.Services.Where(s => DeepCleanPlanner.AllowedServices.Contains(s, StringComparer.OrdinalIgnoreCase)))
            if (!DeleteService(name)) left.Add($"Service {name}");

        // The display driver's own service key, only once no NVIDIA display driver package is left (spec §5.2 step 5).
        if (ServiceExists(DisplayService) && NoNvidiaDisplayPackageLeft() && !DeleteService(DisplayService)) left.Add($"Service {DisplayService}");

        var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var pfx86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        var pd = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        foreach (var folder in plan.Folders)
        {
            if (!IsAllowedFolder(folder, pf, pfx86, pd))
            {
                left.Add($"{folder} (not on the allowlist, left alone)");
                continue;
            }
            var skipped = new List<string>();
            try { ShaderCaches.DeleteFolder(folder, skipped); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { skipped.Add(folder); }
            if (skipped.Count > 0) left.Add($"{folder} ({skipped.Count} item{(skipped.Count == 1 ? "" : "s")} in use, locked or a link)");
        }

        using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        foreach (var key in plan.RegistryKeys)
        {
            if (key.StartsWith(@"HKLM\", StringComparison.OrdinalIgnoreCase)
                && MachineKeys.FirstOrDefault(k => k.Equals(key[5..], StringComparison.OrdinalIgnoreCase)) is { } machine)
            {
                if (!DeleteTree(hklm, machine)) left.Add(key);
            }
            else if (UserKey().Match(key) is { Success: true } m)
            {
                // Only hives that are loaded now (a signed-in user's); hives are never loaded for this.
                using var hive = Registry.Users.OpenSubKey(m.Groups["sid"].Value);
                if (hive is not null && !DeleteTree(hive, @"Software\NVIDIA Corporation")) left.Add(key);
            }
            else left.Add($"{key} (not on the allowlist, left alone)");
        }
        return left;
    }

    /// <summary>A folder the planner may name: <c>NVIDIA Corporation</c> under Program Files (x86) / ProgramData,
    /// <c>NVIDIA</c> under ProgramData, or either under a profile's <c>AppData\Local</c>.</summary>
    public static bool IsAllowedFolder(string folder, string programFiles, string programFilesX86, string programData)
    {
        if (!Path.IsPathFullyQualified(folder) || folder.StartsWith(@"\\", StringComparison.Ordinal)) return false;
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        var name = Path.GetFileName(full);
        var parent = Path.GetDirectoryName(full);
        if (parent is null) return false;
        bool Is(string a, string b) => Path.TrimEndingDirectorySeparator(a).Equals(Path.TrimEndingDirectorySeparator(b), StringComparison.OrdinalIgnoreCase);

        if (name.Equals("NVIDIA Corporation", StringComparison.OrdinalIgnoreCase)
            && (Is(parent, programFiles) || Is(parent, programFilesX86) || Is(parent, programData)))
            return true;
        if (name.Equals("NVIDIA", StringComparison.OrdinalIgnoreCase) && Is(parent, programData)) return true;
        return (name.Equals("NVIDIA", StringComparison.OrdinalIgnoreCase) || name.Equals("NVIDIA Corporation", StringComparison.OrdinalIgnoreCase))
               && parent.EndsWith(@"\AppData\Local", StringComparison.OrdinalIgnoreCase);
    }

    private static bool NoNvidiaDisplayPackageLeft()
    {
        IReadOnlyList<StoreDriver> all;
        try { all = DriverStore.ListRaw(); }
        catch (InvalidOperationException) { return false; }
        // An empty list means pnputil's output wasn't understood: never take that as "nothing left".
        return all.Count > 0 && !all.Any(d => DriverStore.IsNvidiaProvider(d.Provider) && d.Class.Equals("Display", StringComparison.OrdinalIgnoreCase));
    }

    private static bool ServiceExists(string name)
    {
        using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{name}");
        return key is not null;
    }

    /// <summary>Stops the service (waiting a little), then deletes it with <c>sc delete</c>.</summary>
    /// <returns>true when it's gone or marked for deletion.</returns>
    private static bool DeleteService(string name)
    {
        try
        {
            using var sc = new ServiceController(name);
            if (sc.Status is not (ServiceControllerStatus.Stopped or ServiceControllerStatus.StopPending) && sc.CanStop) sc.Stop();
            sc.WaitForStatus(ServiceControllerStatus.Stopped, StopWait);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ServiceProcess.TimeoutException or System.ComponentModel.Win32Exception)
        {
            // Not installed, can't stop or slow to stop: deleting still marks it, and it goes at the next restart.
        }
        var r = SystemTools.Run("sc.exe", "delete", name);
        return r.ExitCode is 0 or 1060 /* doesn't exist */ or 1072 /* already marked for deletion */;
    }

    private static bool DeleteTree(RegistryKey root, string path)
    {
        try
        {
            root.DeleteSubKeyTree(path, throwOnMissingSubKey: false);
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException or ArgumentException)
        {
            return false;
        }
    }
}
