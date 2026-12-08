using System.ServiceProcess;
using System.Text.RegularExpressions;
using ApexRig.Core.NvidiaDriver.DeepClean;
using Microsoft.Win32;

namespace ApexRig.Windows.NvidiaDriver.DeepClean;

/// <summary>What <see cref="NvidiaLeftovers"/> does to the PC (a seam so its allowlist checks are testable).</summary>
public interface ILeftoverEffects
{
    /// <summary>The PC's user profiles (from <c>ProfileList</c>).</summary>
    IReadOnlyList<UserProfile> Profiles();
    bool ServiceExists(string name);
    /// <summary>The driver store lists packages, none of them a display driver of <paramref name="vendor"/>.</summary>
    bool NoDisplayPackageLeft(DeepCleanVendor vendor);
    /// <returns>true when it's gone or marked for deletion.</returns>
    bool DeleteService(string name);
    /// <returns>What was left (in use, locked, a link).</returns>
    IReadOnlyList<string> DeleteFolder(string folder);
    /// <param name="path">Below <c>HKLM</c> (64-bit view).</param>
    bool DeleteMachineKey(string path);
    /// <returns>null when the user's hive isn't loaded (never loaded for this).</returns>
    bool? DeleteUserKey(string sid, string path);
}

/// <summary>
/// A vendor's leftover services, folders and registry keys (NVIDIA's unless another <see cref="DeepCleanVendor"/> is
/// given). Every entry of the plan must be one the planner itself would list for this PC (the vendor's fixed allowlist,
/// over the PC's own profiles) before anything is deleted; folders are deleted without following links; locked files are
/// left and reported.
/// </summary>
public static partial class NvidiaLeftovers
{
    public const string DisplayService = "nvlddmkm";

    [GeneratedRegex(@"^HKU\\(?<sid>S-1-[0-9]+(-[0-9]+)+)\\(?<path>.+)\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex UserKey();

    /// <returns>What couldn't be removed or was left on purpose.</returns>
    public static IReadOnlyList<string> Remove(DeepCleanPlan plan, DeepCleanVendor? vendor = null) =>
        Remove(plan, new WindowsLeftoverEffects(), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), vendor);

    public static IReadOnlyList<string> Remove(DeepCleanPlan plan, ILeftoverEffects fx, string programFiles, string programFilesX86,
        string programData, DeepCleanVendor? vendor = null)
    {
        var v = vendor ?? DeepCleanVendor.Nvidia;
        var left = new List<string>();
        // What the planner lists for this PC's real profiles: the only folders and keys that may go.
        var allowed = DeepCleanPlanner.Plan(new DeepCleanInventory([], [], [], [], fx.Profiles()), programFiles, programFilesX86, programData, v);
        var allowedFolders = allowed.Folders.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var allowedKeys = allowed.RegistryKeys.ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var name in plan.Services.Where(s => v.Services.Contains(s, StringComparer.OrdinalIgnoreCase)))
            if (!fx.DeleteService(name)) left.Add($"Service {name}");

        // The display driver's own service key, only once none of the vendor's display packages is left (spec §5.2 step 5).
        if (v.KernelService is { } kernel && fx.ServiceExists(kernel) && fx.NoDisplayPackageLeft(v) && !fx.DeleteService(kernel))
            left.Add($"Service {kernel}");

        foreach (var folder in plan.Folders)
        {
            if (Full(folder) is not { } full || !allowedFolders.Contains(full))
            {
                left.Add($"{folder} (not on the allowlist, left alone)");
                continue;
            }
            var skipped = fx.DeleteFolder(full);
            if (skipped.Count > 0) left.Add($"{full} ({skipped.Count} item{(skipped.Count == 1 ? "" : "s")} in use, locked or a link)");
        }

        foreach (var key in plan.RegistryKeys)
        {
            if (!allowedKeys.Contains(key)) left.Add($"{key} (not on the allowlist, left alone)");
            else if (key.StartsWith(@"HKLM\", StringComparison.OrdinalIgnoreCase))
            {
                if (!fx.DeleteMachineKey(key[5..])) left.Add(key);
            }
            else if (UserKey().Match(key) is { Success: true } m && m.Groups["path"].Value.Equals(v.UserKey, StringComparison.OrdinalIgnoreCase))
            {
                switch (fx.DeleteUserKey(m.Groups["sid"].Value, m.Groups["path"].Value))
                {
                    case null: left.Add($"{key} (that user's {v.Name} settings were left in place: the user wasn't signed in)"); break;
                    case false: left.Add(key); break;
                }
            }
            else left.Add($"{key} (not on the allowlist, left alone)");
        }
        return left;
    }

    private static string? Full(string folder)
    {
        if (folder.Length < 3 || !char.IsAsciiLetter(folder[0]) || folder[1] != ':' || folder[2] != '\\') return null;
        try { return Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
    }
}

/// <summary>The real effects: <c>sc</c>, the driver store, link-safe folder deletion, the registry.</summary>
public sealed class WindowsLeftoverEffects : ILeftoverEffects
{
    private const string ProfileList = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList";
    private static readonly TimeSpan StopWait = TimeSpan.FromSeconds(30);

    public IReadOnlyList<UserProfile> Profiles()
    {
        using var profiles = Registry.LocalMachine.OpenSubKey(ProfileList);
        return (profiles?.GetSubKeyNames() ?? [])
            .Select(sid => ShaderCaches.ProfilePath(sid) is { } path ? new UserProfile(sid, path) : null)
            .OfType<UserProfile>()
            .ToList();
    }

    public bool ServiceExists(string name)
    {
        using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{name}");
        return key is not null;
    }

    public bool NoDisplayPackageLeft(DeepCleanVendor vendor)
    {
        IReadOnlyList<StoreDriver> all;
        try { all = DriverStore.ListRaw(); }
        catch (InvalidOperationException) { return false; }
        // An empty list means pnputil's output wasn't understood: never take that as "nothing left".
        return all.Count > 0 && !all.Any(d => DriverStore.IsProvider(vendor, d.Provider) && d.Class.Equals("Display", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Stops the service (waiting a little), then deletes it with <c>sc delete</c>.</summary>
    public bool DeleteService(string name)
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

    public IReadOnlyList<string> DeleteFolder(string folder)
    {
        var skipped = new List<string>();
        try { ShaderCaches.DeleteFolder(folder, skipped); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { skipped.Add(folder); }
        return skipped;
    }

    public bool DeleteMachineKey(string path)
    {
        using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        return DeleteTree(hklm, path);
    }

    public bool? DeleteUserKey(string sid, string path) => DeleteUserTree(Registry.Users, sid, path);

    /// <summary>Deletes <paramref name="path"/> in the user's hive under <paramref name="users"/>, if that hive is loaded.</summary>
    /// <returns>null when the hive isn't loaded; false when the delete failed.</returns>
    public static bool? DeleteUserTree(RegistryKey users, string sid, string path)
    {
        RegistryKey? hive;
        // Writable: DeleteSubKeyTree on a key opened read-only always throws.
        try { hive = users.OpenSubKey(sid, writable: true); }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return false; }
        if (hive is null) return null;
        using (hive) return DeleteTree(hive, path);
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
