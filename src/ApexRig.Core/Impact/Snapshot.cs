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

    /// <summary>
    /// Loads entry by entry: a bad entry (null, no metrics, a duplicate or unknown metric) is skipped and the
    /// load is flagged, so one damaged snapshot can't take the others — or the Impact page — down with it.
    /// </summary>
    public SnapshotLoad Load()
    {
        if (!File.Exists(filePath)) return new([], false);
        JsonDocument doc;
        try { doc = JsonDocument.Parse(File.ReadAllText(filePath)); }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { return new([], true); }

        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return new([], true);
            var good = new List<Snapshot>();
            var skipped = false;
            foreach (var el in doc.RootElement.EnumerateArray())
            {
                if (TryRead(el) is { } s) good.Add(s);
                else skipped = true;
            }
            return new(good, skipped);
        }
    }

    private static Snapshot? TryRead(JsonElement el)
    {
        try
        {
            var s = el.Deserialize<Snapshot>(Json);
            if (s is null || s.Metrics is null || s.AppliedTweakIds is null || s.Label is null) return null;
            if (s.Metrics.Any(m => m is null || !Enum.IsDefined(m.Id))) return null;
            if (s.Metrics.GroupBy(m => m.Id).Any(g => g.Count() > 1)) return null;
            return s;
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    public void Add(Snapshot s)
    {
        var current = Load();
        if (current.WasCorrupt && current.Snapshots.Count == 0 && File.Exists(filePath))
            File.Copy(filePath, filePath + ".bad", overwrite: true); // keep the unreadable file for inspection
        Write([.. current.Snapshots, s]);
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
