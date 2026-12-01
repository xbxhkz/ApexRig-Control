using ApexRig.Core.Journal;
using ApexRig.Core.Platform;

namespace ApexRig.Core.Tests.Fakes;

public sealed class FakeRestorePoints : IRestorePoints
{
    public Queue<RestorePointOutcome> Outcomes { get; } = new();
    public RestorePointOutcome DefaultOutcome { get; set; } = RestorePointOutcome.Created;
    public bool ThrowOnCreate { get; set; }
    public int? Frequency { get; set; }
    public List<string> Calls { get; } = [];

    public RestorePointResult TryCreate(string description)
    {
        Calls.Add($"create(freq={Frequency?.ToString() ?? "absent"})");
        if (ThrowOnCreate) throw new InvalidOperationException("VSS failed");
        return new(Outcomes.Count > 0 ? Outcomes.Dequeue() : DefaultOutcome, null);
    }

    public void EnableOnSystemDrive()
    {
        Calls.Add("enable");
        DefaultOutcome = RestorePointOutcome.Created;
    }

    public int? GetCreationFrequencyMinutes() => Frequency;

    public void SetCreationFrequencyMinutes(int? minutes)
    {
        Calls.Add($"setFreq({minutes?.ToString() ?? "absent"})");
        Frequency = minutes;
    }
}

public sealed class MemoryJournal : IJournal
{
    public List<JournalEntry> Entries { get; } = [];
    public void Append(JournalEntry e) => Entries.Add(e);
    public JournalReadResult ReadAll() => new(Entries.ToList(), 0);
}
