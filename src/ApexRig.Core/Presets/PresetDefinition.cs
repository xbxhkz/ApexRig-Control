namespace ApexRig.Core.Presets;

/// <summary>
/// A named set of tweaks to turn on. Presets never turn anything off (Phase 2 spec §4): undoing stays
/// explicit through Revert / Revert all / Windows Defaults.
/// </summary>
/// <param name="Icon">A Fluent SymbolRegular name, e.g. "ShieldLock24".</param>
public sealed record PresetDefinition(string Id, string Name, string Description, string Icon, IReadOnlyList<string> TweakIds, bool BuiltIn);
