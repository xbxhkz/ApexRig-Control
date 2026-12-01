using ApexRig.Core.Catalog;
using ApexRig.Core.Platform;

namespace ApexRig.Core.Tests.Fakes;

public sealed class FakeWindowsInfo : IWindowsInfo
{
    public int Build { get; set; } = 26100;
    public WindowsEdition Edition { get; set; } = WindowsEdition.Pro;
}

/// <summary>Conditions default to false; unknown ids throw like the real implementation.</summary>
public sealed class FakeConditions : ILiveConditions
{
    private readonly Dictionary<string, bool> _values = KnownConditions.All.ToDictionary(c => c, _ => false);

    public void Set(string id, bool value) => _values[id] = value;

    public bool IsTrue(string conditionId) =>
        _values.TryGetValue(conditionId, out var v) ? v : throw new ArgumentException($"unknown condition {conditionId}");
}
