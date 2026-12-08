using System.Diagnostics;
using ApexRig.Windows.NvidiaDriver;

namespace ApexRig.Integration;

/// <summary>
/// The link-safe delete behind clearing NVIDIA's shader caches, on cache folders made in a temp folder (never the real
/// caches). Not gated: needs no admin and touches nothing outside its own temp folder.
/// </summary>
public sealed class ShaderCachesTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("apexrig-cache").FullName;
    private readonly List<string> _links = [];

    public void Dispose()
    {
        foreach (var link in _links) if (Directory.Exists(link)) Directory.Delete(link);   // the junction only, never its target
        Directory.Delete(_dir, true);
    }

    private string Folder(params string[] parts)
    {
        var path = Path.Combine([_dir, .. parts]);
        Directory.CreateDirectory(path);
        return path;
    }

    private static string FileIn(string folder, string name)
    {
        var path = Path.Combine(folder, name);
        File.WriteAllText(path, "cache");
        return path;
    }

    /// <summary>A directory junction (needs no admin, unlike a symbolic link).</summary>
    private string Junction(string link, string target)
    {
        using var p = Process.Start(new ProcessStartInfo("cmd.exe", ["/c", "mklink", "/J", link, target])
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true })!;
        p.WaitForExit();
        p.ExitCode.ShouldBe(0, p.StandardError.ReadToEnd());
        _links.Add(link);
        return link;
    }

    [Fact]
    public void Cache_files_and_subfolders_are_deleted_and_the_cache_folder_stays()
    {
        var cache = Folder("DXCache");
        FileIn(cache, "a.bin");
        FileIn(cache, "b.bin");
        var sub = Folder("DXCache", "sub");
        FileIn(sub, "c.bin");

        var r = ShaderCaches.ClearFolders([cache, Path.Combine(_dir, "GLCache-missing")]);

        r.Removed.ShouldBe(3);
        r.Skipped.ShouldBeEmpty();
        Directory.Exists(cache).ShouldBeTrue();
        Directory.EnumerateFileSystemEntries(cache).ShouldBeEmpty();
    }

    [Fact]
    public void Junction_inside_the_cache_is_skipped_and_its_target_untouched()
    {
        var outside = Folder("outside");
        var precious = FileIn(outside, "precious.txt");
        var cache = Folder("GLCache");
        FileIn(cache, "a.bin");
        var link = Junction(Path.Combine(cache, "link"), outside);

        var r = ShaderCaches.ClearFolders([cache]);

        r.Removed.ShouldBe(1);
        r.Skipped.ShouldBe([link]);
        File.Exists(precious).ShouldBeTrue();
        Directory.Exists(link).ShouldBeTrue();
    }

    [Fact]
    public void Cache_root_that_is_a_junction_is_skipped_whole()
    {
        var outside = Folder("outside");
        var precious = FileIn(outside, "precious.txt");
        var root = Junction(Path.Combine(_dir, "NV_Cache"), outside);

        var r = ShaderCaches.ClearFolders([root]);

        r.Removed.ShouldBe(0);
        r.Skipped.ShouldBe([root]);
        File.Exists(precious).ShouldBeTrue();
    }

    [Fact]
    public void Locked_file_is_reported_and_the_rest_deleted()
    {
        var cache = Folder("OptixCache");
        var locked = FileIn(cache, "locked.bin");
        FileIn(cache, "free.bin");

        WhileLocked(locked, () =>
        {
            var r = ShaderCaches.ClearFolders([cache]);
            r.Removed.ShouldBe(1);
            r.Skipped.ShouldBe([locked]);
        });
        File.Exists(locked).ShouldBeTrue();
    }

    /// <summary>Runs <paramref name="test"/> while <paramref name="file"/> is open without any sharing (as a game holds it).</summary>
    private static void WhileLocked(string file, Action test)
    {
        using var held = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        test();
    }
}
