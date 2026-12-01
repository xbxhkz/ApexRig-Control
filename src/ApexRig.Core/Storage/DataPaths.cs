namespace ApexRig.Core.Storage;

public sealed record DataPaths(string Root, bool IsPortable)
{
    public const string PortableFolderName = "ApexRig-Data";
    public const string PortableFlagName = "portable.flag";
    public const string InstalledFolderName = "ApexRig-Control";

    public string JournalFile => Path.Combine(Root, "journal.jsonl");
    public string SettingsFile => Path.Combine(Root, "settings.json");

    /// <summary>Portable when ApexRig-Data\ or portable.flag exists beside the exe; otherwise %ProgramData%\ApexRig-Control.</summary>
    public static DataPaths Resolve(string exeDirectory, string programDataRoot)
    {
        var portableRoot = Path.Combine(exeDirectory, PortableFolderName);
        var portable = Directory.Exists(portableRoot) || File.Exists(Path.Combine(exeDirectory, PortableFlagName));
        return portable
            ? new DataPaths(portableRoot, true)
            : new DataPaths(Path.Combine(programDataRoot, InstalledFolderName), false);
    }
}
