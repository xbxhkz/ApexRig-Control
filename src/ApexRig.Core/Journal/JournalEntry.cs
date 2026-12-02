using ApexRig.Core.Engine;

namespace ApexRig.Core.Journal;

public enum JournalKind { BatchStarted, Before, Applied, Failed, Reverted, BatchCompleted, RestorePoint, OwnBackupAcknowledged,
    /// <summary>A change made outside the tweak engine (e.g. an NVIDIA driver install): shown in History, never revertible.</summary>
    Note }

/// <param name="Target">"machine" or the user SID the change targets.</param>
/// <param name="Detail">
/// Error text, restore-point outcome, etc. For <see cref="JournalKind.Reverted"/> it holds the id of the
/// batch whose Before entries were undone (or "default" when no journal entry existed).
/// </param>
public sealed record JournalEntry(
    Guid BatchId, DateTimeOffset At, JournalKind Kind, string? TweakId, string Target,
    int? ActionIndex, ActionSnapshot? Snapshot, string? Detail)
{
    public const string MachineTarget = "machine";
    public const string DefaultRevert = "default";
}

public interface IJournal
{
    void Append(JournalEntry e);
    JournalReadResult ReadAll();
}

public sealed record JournalReadResult(IReadOnlyList<JournalEntry> Entries, int CorruptLinesSkipped);
