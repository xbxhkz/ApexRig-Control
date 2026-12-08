using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using ApexRig.Core.NvidiaDriver;
using ApexRig.Core.Platform;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace ApexRig.Windows.NvidiaDriver;

/// <summary>
/// Clears NVIDIA's shader caches for the signed-in user (not the elevated account) or every profile, plus the
/// machine-wide cache. The app is elevated and these folders are user-writable, so every delete goes through a handle
/// opened without following links whose real path is checked to be inside the cache folder first: a folder swapped for
/// a junction after it was listed is never followed.
/// </summary>
public sealed unsafe partial class ShaderCaches(IInteractiveUserResolver users) : IShaderCaches
{
    public static readonly IReadOnlyList<string> UserCacheFolders = ["DXCache", "GLCache", "OptixCache"];
    private const string ProfileList = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList";

    public CacheClearResult Clear(bool allUsers)
    {
        var (folders, userSkipped) = Folders(allUsers);
        return ClearFolders(folders) with { UserCachesSkipped = userSkipped };
    }

    /// <summary>Clears what's inside each of <paramref name="folders"/> the link-safe way <see cref="Clear"/> does (tests
    /// point it at temp folders; the real cache folders come only from <see cref="Folders"/>).</summary>
    internal static CacheClearResult ClearFolders(IEnumerable<string> folders)
    {
        var skipped = new List<string>();
        var removed = folders.Sum(f => ClearFolder(f, skipped));
        return new CacheClearResult(removed, skipped, false);
    }

    /// <summary>The cache folders <see cref="Clear"/> works on (they may not exist).</summary>
    /// <returns>UserCachesSkipped when no signed-in user (or their profile folder) could be found.</returns>
    public (IReadOnlyList<string> Folders, bool UserCachesSkipped) Folders(bool allUsers)
    {
        var profiles = new List<string>();
        var userSkipped = false;
        if (allUsers) profiles.AddRange(AllProfiles());
        else if (users.Resolve() is { } user && ProfilePath(user.Sid) is { } path) profiles.Add(path);
        else userSkipped = true;   // never fall back to the elevated account's own %LOCALAPPDATA%

        var folders = profiles
            .SelectMany(p => UserCacheFolders.Select(f => Path.Combine(p, "AppData", "Local", "NVIDIA", f)))
            .ToList();
        folders.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "NVIDIA Corporation", "NV_Cache"));
        return (folders, userSkipped);
    }

    /// <summary>The profile folder Windows records for a user (<c>ProfileList\&lt;sid&gt;\ProfileImagePath</c>).</summary>
    public static string? ProfilePath(string sid)
    {
        if (!SidPattern().IsMatch(sid)) return null;   // used as a registry key name
        using var key = Registry.LocalMachine.OpenSubKey($@"{ProfileList}\{sid}");
        return key?.GetValue("ProfileImagePath") is string p && Path.IsPathFullyQualified(p) ? p : null;
    }

    private static IEnumerable<string> AllProfiles()
    {
        using var key = Registry.LocalMachine.OpenSubKey(ProfileList);
        return (key?.GetSubKeyNames() ?? [])
            .Select(ProfilePath)
            .OfType<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>Deletes what's inside a cache folder (the folder itself stays).</summary>
    private static int ClearFolder(string folder, List<string> skipped)
    {
        if (!Directory.Exists(folder)) return 0;
        var root = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar);
        // The folder must be exactly where it's expected: neither it nor any folder above it may be a link.
        using (var h = Open(root, access: FileReadAttributes))
        {
            if (h.IsInvalid || IsReparsePoint(h) || !string.Equals(FinalPath(h), root, StringComparison.OrdinalIgnoreCase))
            {
                skipped.Add(folder);
                return 0;
            }
        }
        return ClearInside(root, root + Path.DirectorySeparatorChar, skipped);
    }

    /// <summary>
    /// Deletes a folder and everything in it the same link-safe way (deep clean's NVIDIA folders): the folder itself goes
    /// only when everything inside it did.
    /// </summary>
    /// <returns>Files deleted; what was left is added to <paramref name="skipped"/>.</returns>
    internal static int DeleteFolder(string folder, List<string> skipped)
    {
        if (!Directory.Exists(folder)) return 0;
        var before = skipped.Count;
        var removed = ClearFolder(folder, skipped);
        if (skipped.Count != before) return removed;
        var root = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar);
        if (!Delete(root, Path.GetDirectoryName(root)!.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar)) skipped.Add(folder);
        return removed;
    }

    private static int ClearInside(string dir, string rootPrefix, List<string> skipped)
    {
        List<string> entries;
        try { entries = Directory.EnumerateFileSystemEntries(dir).ToList(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { skipped.Add(dir); return 0; }

        var removed = 0;
        foreach (var entry in entries)
        {
            FileAttributes attributes;
            try { attributes = File.GetAttributes(entry); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { skipped.Add(entry); continue; }

            if ((attributes & FileAttributes.ReparsePoint) != 0) { skipped.Add(entry); continue; }   // never followed
            if ((attributes & FileAttributes.Directory) != 0)
            {
                var before = skipped.Count;
                removed += ClearInside(entry, rootPrefix, skipped);
                if (skipped.Count == before && !Delete(entry, rootPrefix)) skipped.Add(entry);
            }
            else if (Delete(entry, rootPrefix)) removed++;
            else skipped.Add(entry);
        }
        return removed;
    }

    /// <summary>Deletes a file or empty folder through a handle that doesn't follow links, if it really is inside the cache.</summary>
    private static bool Delete(string path, string rootPrefix)
    {
        using var h = Open(path, access: Delete_ | FileReadAttributes);
        if (h.IsInvalid) return false;   // in use (no delete sharing), access denied or gone
        if (IsReparsePoint(h)) return false;
        if (FinalPath(h) is not { } final || !final.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase)) return false;

        var ex = new FileDispositionInfoEx { Flags = DispositionDelete | DispositionPosixSemantics | DispositionIgnoreReadOnly };
        if (SetFileInformationByHandle(h, FileDispositionInfoExClass, &ex, (uint)sizeof(FileDispositionInfoEx))) return true;
        var basic = new FileDispositionInfo { DeleteFile = 1 };   // older Windows 10 without the Ex class
        return SetFileInformationByHandle(h, FileDispositionInfoClass, &basic, (uint)sizeof(FileDispositionInfo));
    }

    private static SafeFileHandle Open(string path, uint access) =>
        CreateFile(path, access, FileShareAll, 0, OpenExisting, FlagOpenReparsePoint | FlagBackupSemantics, 0);

    private static bool IsReparsePoint(SafeFileHandle h)
    {
        FileBasicInfo info;
        return !GetFileInformationByHandleEx(h, FileBasicInfoClass, &info, (uint)sizeof(FileBasicInfo))
               || (info.FileAttributes & (uint)FileAttributes.ReparsePoint) != 0;
    }

    /// <returns>The handle's real path without the <c>\\?\</c> prefix, or null.</returns>
    private static string? FinalPath(SafeFileHandle h)
    {
        var buffer = stackalloc char[1024];
        var n = GetFinalPathNameByHandle(h, buffer, 1024, 0);
        if (n == 0 || n >= 1024) return null;
        var path = new string(buffer, 0, (int)n);
        if (path.StartsWith(@"\\?\UNC\", StringComparison.Ordinal)) return @"\\" + path[8..];
        return path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path[4..] : path;
    }

    [GeneratedRegex(@"^S-1-[0-9]+(-[0-9]+)+$")]
    private static partial Regex SidPattern();

    private const uint Delete_ = 0x00010000;
    private const uint FileReadAttributes = 0x80;
    private const uint FileShareAll = 0x1 | 0x2 | 0x4;
    private const uint OpenExisting = 3;
    private const uint FlagOpenReparsePoint = 0x00200000;
    private const uint FlagBackupSemantics = 0x02000000;
    private const int FileBasicInfoClass = 0;
    private const int FileDispositionInfoClass = 4;
    private const int FileDispositionInfoExClass = 21;
    private const uint DispositionDelete = 0x1;
    private const uint DispositionPosixSemantics = 0x2;
    private const uint DispositionIgnoreReadOnly = 0x10;

    [StructLayout(LayoutKind.Sequential)]
    private struct FileBasicInfo
    {
        public long CreationTime, LastAccessTime, LastWriteTime, ChangeTime;
        public uint FileAttributes;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileDispositionInfo { public byte DeleteFile; }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileDispositionInfoEx { public uint Flags; }

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle CreateFile(string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);

    [LibraryImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", SetLastError = true)]
    private static partial uint GetFinalPathNameByHandle(SafeFileHandle h, char* buffer, uint length, uint flags);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetFileInformationByHandleEx(SafeFileHandle h, int infoClass, void* info, uint size);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetFileInformationByHandle(SafeFileHandle h, int infoClass, void* info, uint size);
}
