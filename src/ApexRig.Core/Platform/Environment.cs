using ApexRig.Core.Catalog;

namespace ApexRig.Core.Platform;

public interface IWindowsInfo
{
    int Build { get; }
    WindowsEdition Edition { get; }
}

public interface ILiveConditions
{
    /// <exception cref="ArgumentException">for ids not in KnownConditions.All.</exception>
    bool IsTrue(string conditionId);
}

/// <summary>The signed-in user per-user tweaks target (not necessarily the elevated account).</summary>
public sealed record InteractiveUser(string Sid, string AccountName, int SessionId);

public interface IInteractiveUserResolver
{
    InteractiveUser? Resolve();
}
