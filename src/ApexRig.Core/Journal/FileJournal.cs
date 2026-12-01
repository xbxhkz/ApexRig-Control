using System.Text;
using System.Text.Json;
using ApexRig.Core.Engine;

namespace ApexRig.Core.Journal;

/// <summary>
/// Append-only JSON Lines file. Each append is flushed to disk before returning, so an entry written
/// before a system change survives a crash or power cut during that change.
/// </summary>
public sealed class FileJournal(string filePath) : IJournal
{
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);
    private readonly Lock _gate = new();

    public void Append(JournalEntry e)
    {
        var line = JsonSerializer.Serialize(e, SnapshotJson.Options);
        lock (_gate)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(filePath))!);
            using var fs = new FileStream(filePath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read);
            // A previous write may have been cut off mid-line; never glue a new entry onto it.
            if (fs.Length > 0)
            {
                fs.Seek(-1, SeekOrigin.End);
                if (fs.ReadByte() != '\n') fs.WriteByte((byte)'\n');
            }
            fs.Seek(0, SeekOrigin.End);
            fs.Write(Utf8.GetBytes(line + "\n"));
            fs.Flush(flushToDisk: true);
        }
    }

    public JournalReadResult ReadAll()
    {
        if (!File.Exists(filePath)) return new([], 0);
        string[] lines;
        lock (_gate) lines = File.ReadAllLines(filePath, Utf8);

        var entries = new List<JournalEntry>(lines.Length);
        var corrupt = 0;
        foreach (var line in lines)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            try
            {
                entries.Add(JsonSerializer.Deserialize<JournalEntry>(line, SnapshotJson.Options)
                            ?? throw new JsonException("null entry"));
            }
            // Any line that doesn't decode into a well-formed entry is damage, not a reason to crash at startup.
            catch (Exception ex) when (ex is JsonException or ArgumentException or FormatException
                                           or InvalidOperationException or KeyNotFoundException or NotSupportedException)
            {
                corrupt++;
            }
        }
        return new(entries, corrupt);
    }
}
