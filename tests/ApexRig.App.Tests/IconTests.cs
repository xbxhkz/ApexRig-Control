namespace ApexRig.App.Tests;

public class IconTests
{
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ApexRig.sln")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Repo root (ApexRig.sln) not found.");
    }

    private static string Read(params string[] parts) => File.ReadAllText(Path.Combine([RepoRoot(), .. parts]));

    [Fact]
    public void Icon_contains_every_size()
    {
        var bytes = File.ReadAllBytes(Path.Combine(RepoRoot(), "src", "ApexRig.App", "Resources", "ApexRig.ico"));
        BitConverter.ToUInt16(bytes, 0).ShouldBe((ushort)0);
        BitConverter.ToUInt16(bytes, 2).ShouldBe((ushort)1);
        int count = BitConverter.ToUInt16(bytes, 4);
        var sizes = new List<int>();
        for (var i = 0; i < count; i++)
        {
            int w = bytes[6 + i * 16];
            sizes.Add(w == 0 ? 256 : w);
        }
        sizes.OrderBy(s => s).ShouldBe([16, 20, 24, 32, 40, 48, 64, 96, 128, 256]);
    }

    [Fact]
    public void Exe_and_window_use_icon()
    {
        Read("src", "ApexRig.App", "ApexRig.App.csproj").ShouldContain("ApplicationIcon");
        Read("src", "ApexRig.App", "Shell", "MainWindow.xaml").ShouldContain("ApexRig.ico");
    }

    [Fact]
    public void Installer_uses_icon() =>
        Read("installer", "ApexRig-Control.iss").ShouldContain("SetupIconFile=");
}
