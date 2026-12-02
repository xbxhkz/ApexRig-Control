using System.Text.Json;
using System.Text.Json.Serialization;

namespace ApexRig.Core.Impact;

/// <summary>One 60-second idle measurement, with the tweaks that were applied when it was taken.</summary>
public sealed record Snapshot(Guid Id, string Label, DateTimeOffset At, IReadOnlyList<string> AppliedTweakIds, IReadOnlyList<MetricValue> Metrics);

public sealed record SnapshotLoad(IReadOnlyList<Snapshot> Snapshots, bool WasCorrupt);

/// <summary>Snapshots in &lt;data root&gt;\snapshots.json. A damaged file loads as empty with a flag, never a crash.</summary>
public sealed class SnapshotStore(string filePath)
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

    public SnapshotLoad Load()
    {
        if (!File.Exists(filePath)) return new([], false);
        try
        {
            var list = JsonSerializer.Deserialize<List<Snapshot>>(File.ReadAllText(filePath), Json);
            return list is null ? new([], true) : new(list, false);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or IOException or ArgumentException)
        {
            return new([], true);
        }
    }

    public void Add(Snapshot s)
    {
        var current = Load();
        Write([.. current.Snapshots, s]); // a corrupt file is replaced by the good data we have
    }

    public void Delete(Guid id) => Write(Load().Snapshots.Where(s => s.Id != id).ToList());

    private void Write(IReadOnlyList<Snapshot> all)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(filePath))!);
        var tmp = filePath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(all, Json));
        File.Move(tmp, filePath, overwrite: true);
    }
}

public sealed class SnapshotEngine(IMetricCollector collector, TimeProvider time)
{
    public static readonly TimeSpan SampleDuration = TimeSpan.FromSeconds(60);

    public async Task<Snapshot> TakeAsync(string label, IReadOnlyList<string> appliedTweakIds, IProgress<double>? progress, CancellationToken ct)
    {
        var metrics = await collector.CollectAsync(SampleDuration, progress, ct);
        return new Snapshot(Guid.NewGuid(), label, time.GetUtcNow(), appliedTweakIds, metrics);
    }
}
