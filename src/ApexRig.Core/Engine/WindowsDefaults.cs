using ApexRig.Core.Catalog;

namespace ApexRig.Core.Engine;

/// <summary>Builds the "reset every ApexRig tweak to the Windows default" change set (Phase 2 spec §7.3).</summary>
public static class WindowsDefaults
{
    /// <summary>Every tweak that applies to this PC and has at least one setting not at its Windows default.</summary>
    public static ChangeSet Build(TweakCatalog c, IReadOnlyDictionary<string, TweakStatus> status, IActionHandler h)
    {
        var ids = c.Tweaks
            .Where(t => !(status.TryGetValue(t.Id, out var s) && s.State == TweakState.NotApplicable))
            // Power plan values have no single Windows default (each plan has its own), so a reset never rewrites them.
            .Where(t => !t.Actions.Any(a => a is PowerSettingAction or NvidiaSettingAction or NvidiaUnsetAction or AmdFeatureAction or AmdProfileCreateAction or AmdPropertyAction
                or IntelFeatureAction or IntelAppEntryAction or IntelPerAppSwitchAction))
            .Where(t => t.Actions.Any(a => SafeIsAtDefault(h, a) == false))
            .Select(t => KeyValuePair.Create(t.Id, ChangeKind.ResetToDefault));
        var set = new ChangeSet();
        set.ReplaceWith(ids);
        return set;
    }

    private static bool? SafeIsAtDefault(IActionHandler h, TweakAction a)
    {
        try { return h.IsAtDefault(a); }
        catch (Exception) { return null; } // unreadable target: leave it alone
    }
}
