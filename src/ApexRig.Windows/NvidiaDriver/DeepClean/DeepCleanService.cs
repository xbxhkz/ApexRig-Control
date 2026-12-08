using System.ComponentModel;
using System.Runtime.InteropServices;
using ApexRig.Core.NvidiaDriver.DeepClean;
using Microsoft.Win32;

namespace ApexRig.Windows.NvidiaDriver.DeepClean;

/// <summary>
/// The temporary <c>ApexRigDeepClean</c> service: own process, automatic start, LocalSystem, binary
/// <c>"&lt;staged exe&gt;" --driver-deep-clean-service "&lt;state file&gt;"</c>, plus its
/// <c>SafeBoot\Minimal</c> entry so it also starts in Safe Mode. Registered through the Service Control Manager API
/// (no command line to quote).
/// </summary>
public sealed partial class DeepCleanService : IDeepCleanService
{
    public const string Name = "ApexRigDeepClean";
    public const string DisplayName = "ApexRig-Control deep clean";
    public const string Switch = "--driver-deep-clean-service";
    public const string SafeBootKey = @"SYSTEM\CurrentControlSet\Control\SafeBoot\Minimal\" + Name;

    /// <summary>The service's command line.</summary>
    /// <exception cref="ArgumentException">A path isn't a full path, or contains a quote.</exception>
    public static string BinaryPath(string stagedExe, string statePath)
    {
        foreach (var p in new[] { stagedExe, statePath })
            if (!Path.IsPathFullyQualified(p) || p.Contains('"')) throw new ArgumentException($"Not a full path: {p}");
        return $"\"{stagedExe}\" {Switch} \"{statePath}\"";
    }

    /// <summary>
    /// Why the service mustn't run these files as LocalSystem, or null when it may: the state file's folder must be a
    /// trusted admin-only folder (<see cref="SecureDirectory.IsTrusted"/>) and the exe must sit in it (the portable copy),
    /// or be ApexRig's own installed exe under Program Files.
    /// </summary>
    public static string? TrustProblem(string stagedExe, string statePath, string? installedExe, string programFiles,
        Func<string, bool> isTrustedFolder)
    {
        if (!Path.IsPathFullyQualified(stagedExe) || !Path.IsPathFullyQualified(statePath)) return "The deep-clean paths aren't full paths.";
        var exe = Path.GetFullPath(stagedExe);
        var stateDir = Path.GetDirectoryName(Path.GetFullPath(statePath));
        if (stateDir is null || !isTrustedFolder(stateDir)) return "The deep-clean work folder isn't an admin-only folder.";
        if (string.Equals(Path.GetDirectoryName(exe), stateDir, StringComparison.OrdinalIgnoreCase)) return null;
        var pf = Path.TrimEndingDirectorySeparator(Path.GetFullPath(programFiles)) + Path.DirectorySeparatorChar;
        if (installedExe is not null && exe.Equals(Path.GetFullPath(installedExe), StringComparison.OrdinalIgnoreCase)
            && exe.StartsWith(pf, StringComparison.OrdinalIgnoreCase))
            return null;
        return "ApexRig's exe for the deep clean is neither in the admin-only work folder nor the installed copy in Program Files.";
    }

    public void Register(string stagedExe, string statePath)
    {
        var binary = BinaryPath(stagedExe, statePath);
        if (TrustProblem(stagedExe, statePath, Environment.ProcessPath, Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                d => Directory.Exists(d) && SecureDirectory.IsTrusted(new DirectoryInfo(d))) is { } problem)
            throw new InvalidOperationException(problem);
        var scm = OpenSCManager(null, null, ScManagerConnect | ScManagerCreateService);
        if (scm == 0) throw Fail("open the Service Control Manager");
        try
        {
            var svc = CreateService(scm, Name, DisplayName, ServiceQueryConfig, ServiceWin32OwnProcess, ServiceAutoStart, ServiceErrorNormal,
                binary, null, 0, null, null /* LocalSystem */, null);
            if (svc == 0)
            {
                if (Marshal.GetLastPInvokeError() != ErrorServiceExists) throw Fail("create the deep-clean service");
                // Left by an earlier attempt: point it at this run.
                svc = OpenService(scm, Name, ServiceChangeConfig);
                if (svc == 0) throw Fail("open the existing deep-clean service");
                try
                {
                    if (!ChangeServiceConfig(svc, ServiceWin32OwnProcess, ServiceAutoStart, ServiceErrorNormal, binary, null, 0, null,
                            "LocalSystem", null, DisplayName))
                        throw Fail("update the deep-clean service");
                }
                finally { CloseServiceHandle(svc); }
            }
            else CloseServiceHandle(svc);
        }
        finally { CloseServiceHandle(scm); }

        try
        {
            using var key = Registry.LocalMachine.CreateSubKey(SafeBootKey, writable: true);
            key.SetValue("", "Service", RegistryValueKind.String);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            throw new InvalidOperationException($"The deep-clean service couldn't be allowed in Safe Mode: {ex.Message}", ex);
        }
    }

    public void Unregister()
    {
        try { Registry.LocalMachine.DeleteSubKeyTree(SafeBootKey, throwOnMissingSubKey: false); }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            throw new InvalidOperationException($"The deep-clean service's Safe Mode entry couldn't be removed: {ex.Message}", ex);
        }

        var scm = OpenSCManager(null, null, ScManagerConnect);
        if (scm == 0) throw Fail("open the Service Control Manager");
        try
        {
            var svc = OpenService(scm, Name, Delete);
            if (svc == 0)
            {
                if (Marshal.GetLastPInvokeError() == ErrorServiceDoesNotExist) return;
                throw Fail("open the deep-clean service");
            }
            try
            {
                // A running service (this one, when it removes itself) goes once it stops.
                if (!DeleteService(svc) && Marshal.GetLastPInvokeError() != ErrorServiceMarkedForDelete) throw Fail("delete the deep-clean service");
            }
            finally { CloseServiceHandle(svc); }
        }
        finally { CloseServiceHandle(scm); }
    }

    /// <summary>Whether the service is registered (read-only).</summary>
    public static bool IsRegistered()
    {
        var scm = OpenSCManager(null, null, ScManagerConnect);
        if (scm == 0) throw Fail("open the Service Control Manager");
        try
        {
            var svc = OpenService(scm, Name, ServiceQueryConfig);
            if (svc == 0) return Marshal.GetLastPInvokeError() != ErrorServiceDoesNotExist;
            CloseServiceHandle(svc);
            return true;
        }
        finally { CloseServiceHandle(scm); }
    }

    private static InvalidOperationException Fail(string what)
    {
        var error = new Win32Exception(Marshal.GetLastPInvokeError());
        return new InvalidOperationException($"Couldn't {what}: {error.Message}", error);
    }

    private const uint ScManagerConnect = 0x0001;
    private const uint ScManagerCreateService = 0x0002;
    private const uint ServiceQueryConfig = 0x0001;
    private const uint ServiceChangeConfig = 0x0002;
    private const uint Delete = 0x00010000;
    private const uint ServiceWin32OwnProcess = 0x10;
    private const uint ServiceAutoStart = 2;
    private const uint ServiceErrorNormal = 1;
    private const int ErrorServiceExists = 1073;
    private const int ErrorServiceDoesNotExist = 1060;
    private const int ErrorServiceMarkedForDelete = 1072;

    [LibraryImport("advapi32.dll", EntryPoint = "OpenSCManagerW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint OpenSCManager(string? machine, string? database, uint access);

    [LibraryImport("advapi32.dll", EntryPoint = "CreateServiceW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint CreateService(nint scm, string name, string displayName, uint access, uint type, uint start, uint errorControl,
        string binaryPath, string? loadOrderGroup, nint tagId, string? dependencies, string? account, string? password);

    [LibraryImport("advapi32.dll", EntryPoint = "OpenServiceW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint OpenService(nint scm, string name, uint access);

    [LibraryImport("advapi32.dll", EntryPoint = "ChangeServiceConfigW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ChangeServiceConfig(nint service, uint type, uint start, uint errorControl, string binaryPath,
        string? loadOrderGroup, nint tagId, string? dependencies, string? account, string? password, string displayName);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeleteService(nint service);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseServiceHandle(nint handle);
}
