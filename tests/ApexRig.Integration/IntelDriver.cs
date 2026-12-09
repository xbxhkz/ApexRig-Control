namespace ApexRig.Integration;

/// <summary>Tests that write the real Intel driver run one at a time (they share its global settings).</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class IntelDriver
{
    public const string Name = "Intel driver";
}
