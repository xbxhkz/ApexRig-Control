using System.Text.Json.Nodes;
using ApexRig.Core.NvidiaDriver.DeepClean;

namespace ApexRig.Core.Tests.NvidiaDriver;

public sealed class DeepCleanStateTests : IDisposable
{
    private readonly string _work = Path.Combine(Path.GetTempPath(), "apexrig-deep-" + Guid.NewGuid().ToString("N"));
    private readonly string _file;

    public DeepCleanStateTests()
    {
        Directory.CreateDirectory(_work);
        _file = Path.Combine(_work, DeepCleanStateFile.FileName);
    }

    public void Dispose()
    {
        if (Directory.Exists(_work)) Directory.Delete(_work, true);
    }

    private DeepCleanState State() => new(1, Guid.Parse("6f9619ff-8b86-d011-b42d-00cf4fc964ff"), "621.47",
        ["Display.Driver", "HDAudio"], _work, Path.Combine(_work, "621.47"), Path.Combine(_work, "ApexRig.exe"),
        DeepCleanStage.PackagesRemoved, true, "Removing packages", ["oem12.inf"],
        new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero));

    private DeepCleanState? Read(out string? error) => DeepCleanStateFile.Read(_file, out error);

    /// <summary>Writes the state, lets the test edit its JSON, and saves it back as someone else might.</summary>
    private void Tamper(Action<JsonObject> edit)
    {
        DeepCleanStateFile.Write(_file, State());
        var json = JsonNode.Parse(File.ReadAllText(_file))!.AsObject();
        edit(json);
        File.WriteAllText(_file, json.ToJsonString());
    }

    [Fact]
    public void State_round_trips()
    {
        var s = State();
        DeepCleanStateFile.Write(_file, s);

        var back = Read(out var error);

        error.ShouldBeNull();
        back.ShouldNotBeNull();
        back.ShouldBe(s with { Keep = back.Keep, NotRemoved = back.NotRemoved });
        back.Keep.ShouldBe(s.Keep);
        back.NotRemoved.ShouldBe(s.NotRemoved);
        File.Exists(_file + ".tmp").ShouldBeFalse();
    }

    [Fact]
    public void Write_replaces_an_existing_state()
    {
        DeepCleanStateFile.Write(_file, State());
        DeepCleanStateFile.Write(_file, State() with { Stage = DeepCleanStage.Installing });

        Read(out _)!.Stage.ShouldBe(DeepCleanStage.Installing);
    }

    [Fact]
    public void Tampered_state_is_rejected()
    {
        var outside = Path.Combine(Path.GetTempPath(), "elsewhere", "ApexRig.exe");
        var cases = new (string Name, Action<JsonObject> Edit)[]
        {
            ("unknown member", j => j["Command"] = "cmd.exe"),
            ("extracted outside", j => j["ExtractedPath"] = Path.Combine(Path.GetTempPath(), "elsewhere")),
            ("staged exe outside", j => j["StagedExe"] = outside),
            ("dot-dot escape", j => j["StagedExe"] = Path.Combine(_work, "..", "ApexRig.exe")),
            ("sibling prefix", j => j["ExtractedPath"] = _work + "-evil\\621.47"),
            ("other root", j => j["StagedExe"] = @"Z:\ApexRig.exe"),
            ("relative path", j => j["StagedExe"] = "ApexRig.exe"),
            ("network path", j => j["WorkFolder"] = @"\\server\share\work"),
            ("work folder itself", j => j["ExtractedPath"] = _work),
            ("wrong version", j => j["Version"] = 2),
            ("empty batch", j => j["BatchId"] = Guid.Empty.ToString()),
            ("unknown stage", j => j["Stage"] = "Reformat"),
            ("numeric stage", j => j["Stage"] = 3),
            ("missing member", j => j.Remove("Stage")),
            ("null list", j => j["Keep"] = null),
            ("null list item", j => j["NotRemoved"] = new JsonArray("oem1.inf", null)),
            ("null work folder", j => j["WorkFolder"] = null),
            ("nt prefix work folder", j => j["WorkFolder"] = @"\??\" + _work),
            ("nt prefix extracted", j => j["ExtractedPath"] = @"\??\" + Path.Combine(_work, "621.47")),
            ("nt prefix escape", j => j["StagedExe"] = @"\??\" + Path.Combine(_work, "..", "..", "Users", "Public", "x.exe")),
            ("device prefix", j => j["StagedExe"] = @"\\?\" + Path.Combine(_work, "ApexRig.exe")),
            ("leading separator", j => j["StagedExe"] = @"\" + Path.Combine(_work, "ApexRig.exe")[3..]),
            ("combined flags stage", j => j["Stage"] = "Failed, Done"),
        };

        foreach (var (name, edit) in cases)
        {
            Tamper(edit);
            Read(out var error).ShouldBeNull(name);
            error.ShouldNotBeNullOrWhiteSpace(name);
        }

        File.WriteAllText(_file, "{ not json");
        Read(out var bad).ShouldBeNull();
        bad.ShouldNotBeNullOrWhiteSpace();
    }

    [Fact]
    public void Work_folder_must_be_the_state_files_own_folder()
    {
        var other = Path.Combine(Path.GetTempPath(), "apexrig-public-" + Guid.NewGuid().ToString("N"));
        Tamper(j =>
        {
            j["WorkFolder"] = other;
            j["ExtractedPath"] = Path.Combine(other, "621.47");
            j["StagedExe"] = Path.Combine(other, "x.exe");
        });

        Read(out var error).ShouldBeNull();
        error.ShouldNotBeNullOrWhiteSpace();

        Tamper(j => j["WorkFolder"] = _work.ToUpperInvariant() + Path.DirectorySeparatorChar);
        Read(out var ok).ShouldNotBeNull(ok);
    }

    [Fact]
    public void Nt_prefixed_installed_exe_is_not_accepted()
    {
        var installed = Path.Combine(Path.GetTempPath(), "Program Files", "ApexRig", "ApexRig.exe");
        DeepCleanStateFile.Write(_file, State() with { StagedExe = @"\??\" + installed });

        DeepCleanStateFile.Read(_file, out _, installedExe: @"\??\" + installed).ShouldBeNull();
        DeepCleanStateFile.Read(_file, out _, installedExe: installed).ShouldBeNull();
    }

    [Fact]
    public void Installed_exe_outside_work_folder_is_allowed_only_when_named()
    {
        var installed = Path.Combine(Path.GetTempPath(), "Program Files", "ApexRig", "ApexRig.exe");
        DeepCleanStateFile.Write(_file, State() with { StagedExe = installed });

        DeepCleanStateFile.Read(_file, out _).ShouldBeNull();
        var ok = DeepCleanStateFile.Read(_file, out var error, installedExe: installed.ToUpperInvariant());

        error.ShouldBeNull();
        ok.ShouldNotBeNull().StagedExe.ShouldBe(installed);
    }

    [Fact]
    public void Missing_state_is_reported()
    {
        Read(out var error).ShouldBeNull();
        error.ShouldNotBeNullOrWhiteSpace();
    }

    [Fact]
    public void Oversized_state_is_rejected()
    {
        DeepCleanStateFile.Write(_file, State());
        var text = File.ReadAllText(_file);
        File.WriteAllText(_file, text + new string(' ', (int)DeepCleanStateFile.MaxBytes));

        Read(out var error).ShouldBeNull();
        error.ShouldNotBeNullOrWhiteSpace();

        var huge = State() with { NotRemoved = Enumerable.Range(0, 5000).Select(i => $"oem{i}.inf with a long reason").ToList() };
        Should.Throw<InvalidOperationException>(() => DeepCleanStateFile.Write(_file, huge));
    }
}
