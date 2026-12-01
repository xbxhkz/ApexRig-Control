using System.Diagnostics;
using System.Security.Principal;
using ApexRig.Core.Catalog;
using ApexRig.Core.Engine;
using ApexRig.Core.Platform;
using ApexRig.Windows;

namespace ApexRig.Integration;

/// <summary>
/// For every applicable catalog entry on this machine: detect → apply → detect == Applied → restore → detect == original.
/// DESTRUCTIVE while running (it really applies each tweak, then restores it): disposable, elevated VM only.
/// </summary>
[Trait("Category", "CatalogRoundTrip")]
public class CatalogRoundTripTests
{
    private static readonly TweakCatalog Catalog = CatalogLoader.LoadEmbedded();

    public static TheoryData<string> Ids() => [.. Catalog.Tweaks.Select(t => t.Id)];

    [Theory]
    [MemberData(nameof(Ids))]
    public void Apply_then_restore_roundtrips(string id)
    {
        Gate.VmAdmin();
        var user = new InteractiveUserResolver().Resolve()
                   ?? new InteractiveUser(WindowsIdentity.GetCurrent().User!.Value, WindowsIdentity.GetCurrent().Name, Process.GetCurrentProcess().SessionId);
        var handler = new ActionDispatcher(new RegistryAccess(user), new ServiceAccess(), new ScheduledTaskAccess());
        var detector = new StateDetector(handler, new WindowsInfo(), new LiveConditions(), user);
        var tweak = Catalog.Find(id)!;

        var before = detector.Detect(tweak);
        Assert.SkipWhen(before.State == TweakState.NotApplicable, $"{id}: not applicable ({before.Reason})");
        Assert.SkipWhen(before.State == TweakState.Applied, $"{id}: already applied on this VM");

        var snapshots = new List<ActionSnapshot>();
        try
        {
            foreach (var a in tweak.Actions)
            {
                if (handler.Detect(a) == ActionState.TargetMissing) continue;
                snapshots.Add(handler.Capture(a));
                handler.Apply(a);
            }
            detector.Detect(tweak).State.ShouldBe(TweakState.Applied, $"{id} did not read back as applied");
        }
        finally
        {
            foreach (var s in Enumerable.Reverse(snapshots)) handler.Restore(s);
        }
        detector.Detect(tweak).State.ShouldBe(before.State, $"{id} did not return to its original state");
    }
}
