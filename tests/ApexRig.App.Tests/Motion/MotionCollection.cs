namespace ApexRig.App.Tests.Motion;

/// <summary>Motion.Policy is process-wide static state; tests that set it must not run in parallel.</summary>
[CollectionDefinition(Name)]
public sealed class MotionCollection
{
    public const string Name = "Motion policy (static)";
}
