using ApexRig.Core.Catalog;

namespace ApexRig.Core.Dynamic;

/// <summary>
/// Produces plan- or device-specific tweaks at runtime (power plan settings, MSI per PCI device). They go
/// through the same Pending → Review → restore point → journal → revert pipeline as catalog tweaks, but are
/// never shown on the Tweaks page, in presets, or reset by Windows Defaults.
/// </summary>
public interface IDynamicTweakSource
{
    /// <summary>Called on every refresh. Must be fast; skip a bad item rather than throw.</summary>
    IReadOnlyList<TweakDefinition> Generate();
}
