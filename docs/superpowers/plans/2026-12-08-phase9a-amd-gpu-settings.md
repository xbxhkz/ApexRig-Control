# Phase 9a: AMD GPU Settings Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** An AMD page (Curated, Explore, Games) that reads and changes AMD driver settings with preview, journal and exact revert, shown only on PCs with an AMD GPU.

**Architecture:** Three platform interfaces in Core (`IAmdSettings` = ADLX system-wide features, `IAmdProfiles` = ADL per-program profiles, `IAmdAdapter` = the adapter's UMD registry key), each with a `No…` null object. New typed actions + snapshots go through the existing `ActionDispatcher`/`BatchExecutor`; UMD edits reuse `RegistrySetAction`. `AmdTweakSource` turns page requests into dynamic tweaks like `NvidiaTweakSource`. Native code calls ADLX vtables and ADL exports from C# with function pointers — no C++.

**Tech Stack:** C#/.NET 10, WPF + WPF-UI, CommunityToolkit.Mvvm, YamlDotNet, xUnit v3 + Shouldly.

**Spec:** `docs/superpowers/specs/2026-12-08-phase9a-amd-gpu-settings-design.md`

## Global Constraints

- No new NuGet packages and no C++ project. Native calls via `NativeLibrary` + function pointers, like `NvApi.cs`.
- User-facing text lives in catalog YAML; logic in code. Every curated entry, profile property and UMD name has at least one `sources:` URL; profile properties need two independent sources (or one + an AMD predefined profile that uses it).
- Editing on every AMD tab requires Advanced mode (`CanEdit = settings.Current.AdvancedMode`, as `NvidiaViewModel`).
- A missing/old AMD DLL, missing export, failed call or exception → "not available: <reason>", never a crash or hang.
- Every write records its before value first; a failed apply rolls back what that apply wrote (existing `BatchExecutor` rule).
- AMD code is tested only with fakes. The page note, README, PR and release notes say so. Native tests skip without an AMD GPU.
- Per-project test runs build themselves: `dotnet test tests/<Project>` — never `--no-build` (root builds go to `bin/x64`).
- Version 0.9.0.

## Review Focus

1. **ADLX present but older than a feature** (`Get<Feature>` returns an error / interface missing): that feature is unsupported and hidden; other features and tabs still work.
2. **UMD binary values that aren't clean UTF-16 text** (odd length, no terminator, non-printable): shown read-only as hex, never edited as text, never corrupted on revert.
3. **Executable names differing in case or given with a path** (`Game.EXE` vs `game.exe`, `C:\Games\game.exe`): the same game → same profile lookup and the same tweak id.
4. **Linked features changed by the driver**: turning on Anti-Lag makes ADLX turn Chill off; reverting restores Chill too.
5. **Import of a hostile file** (NVIDIA export, wrong format/version, > 1 MiB, > 500 entries, unknown properties): rejected or partly skipped with a reason; nothing staged from a rejected file.

Each line's test lives in the owning task (Tasks 5, 6, 4, 3, 8).

---

### Task 1: Core model, platform interfaces, AMD presence

**Files:**
- Create: `src/ApexRig.Core/Platform/Amd.cs`
- Modify: `src/ApexRig.Core/Catalog/CatalogValidator.cs` (KnownConditions), `src/ApexRig.Windows/LiveConditions.cs`, `src/ApexRig.App/Tweaks/TweakCardViewModel.cs`
- Create: `tests/ApexRig.TestFakes/FakeAmd.cs`
- Test: `tests/ApexRig.Core.Tests/Amd/AmdModelTests.cs`, `tests/ApexRig.Core.Tests/Catalog/CatalogValidatorTests.cs`

**Interfaces — Produces (all in `ApexRig.Core.Platform`):**
```csharp
public enum AmdFeature { AntiLag, Chill, Boost, ImageSharpening, EnhancedSync, WaitForVerticalRefresh,
    FrameRateTargetControl, AntiAliasing, MorphologicalAA, AnisotropicFiltering, Tessellation }
/// Ints only. Field names per feature are listed in AmdFeatures.Fields (e.g. Chill: enabled, minFps, maxFps).
public sealed record AmdFeatureState(AmdFeature Feature, IReadOnlyDictionary<string, int> Values); // value equality over Values
public sealed record AmdFieldRange(string Field, int Min, int Max, int Step, IReadOnlyList<int>? Choices);
public static class AmdFeatures
{
    public static IReadOnlyList<string> Fields(AmdFeature f);
    /// The features ADLX may switch off when f changes, f included: AntiLag/Chill/Boost → all three; others → [f].
    public static IReadOnlyList<AmdFeature> Group(AmdFeature f);
}
public interface IAmdSettings
{
    bool IsAvailable { get; } string? UnavailableReason { get; } string GpuName { get; }
    bool IsSupported(AmdFeature f);
    IReadOnlyList<AmdFieldRange> Ranges(AmdFeature f);
    /// <exception cref="InvalidOperationException">unsupported or the driver refused.</exception>
    AmdFeatureState Read(AmdFeature f);
    void Write(AmdFeatureState s);
    void ResetShaderCache();
}
public sealed record AmdAppProfile(string Name, IReadOnlyList<string> Executables, bool IsPredefined);
public interface IAmdProfiles
{
    bool IsAvailable { get; } string? UnavailableReason { get; }
    IReadOnlyList<AmdAppProfile> Profiles();
    AmdAppProfile? ProfileFor(string exe);                 // exe = AmdExe.Normalize(...)
    string? ReadProperty(string profile, string property); // null = not set on the profile
    void WriteProperty(string profile, string property, string value);
    void RemoveProperty(string profile, string property);
    void CreateProfile(string profile, string exe);         // creates and assigns exe
    void DeleteProfile(string profile);
}
public sealed record AmdRawValue(string Name, RegistryValue Value);
public interface IAmdAdapter
{
    bool IsPresent { get; } string? DeviceName { get; }
    string? UmdKeyPath { get; }  // HKLM-relative, e.g. SYSTEM\CurrentControlSet\Control\Class\{4d36e968-…}\0001\UMD
    IReadOnlyList<AmdRawValue> UmdValues();
}
public static class AmdExe { public static string Normalize(string exeOrPath); } // file name only, lower-invariant
public sealed class NoAmdSettings : IAmdSettings; public sealed class NoAmdProfiles : IAmdProfiles; public sealed class NoAmdAdapter : IAmdAdapter; // .Instance each
```
Plus `KnownConditions.AmdPresent = "gpu.amdPresent"` in `All`.

- [ ] **Step 1: Failing tests** — `AmdModelTests`:
  - `Group_links_antilag_chill_boost`: `AmdFeatures.Group(AmdFeature.Chill).ShouldBe([AntiLag, Chill, Boost], ignoreOrder: true)`; `Group(Tessellation).ShouldBe([Tessellation])`.
  - `Fields_known_for_every_feature`: every enum value has ≥1 field; Chill = `["enabled","minFps","maxFps"]`.
  - `Normalize_exe`: `"C:\\Games\\Game.EXE"` and `"game.exe"` → `"game.exe"`; `""`/whitespace → throws `ArgumentException`.
  - `Feature_state_value_equality`: two states with equal dictionaries are equal.
  - `No_objects_are_unavailable_with_reason`: each `No…` has `IsAvailable/IsPresent == false`, a reason, empty lists, writes throw `InvalidOperationException`.
  - Update the pinned condition list in `CatalogValidatorTests` with `"gpu.amdPresent"`.
- [ ] **Step 2: Run** `dotnet test tests/ApexRig.Core.Tests` — Expected: build errors for missing types.
- [ ] **Step 3: Implement** the types above. `LiveConditions`: `AmdPresent` = any `Win32_VideoController.PNPDeviceID` containing `VEN_1002`. `TweakCardViewModel.RequirementText`: `"AMD graphics not found"`. `FakeAmd.cs`: `FakeAmdSettings`, `FakeAmdProfiles`, `FakeAmdAdapter` — in-memory, configurable support/ranges, `FailNextWrite` flag, and `FakeAmdSettings.OnWrite` hook so a test can simulate the driver switching a linked feature off.
- [ ] **Step 4: Run** `dotnet test tests/ApexRig.Core.Tests` — Expected: PASS.
- [ ] **Step 5: Commit** `feat(core): AMD GPU model and platform interfaces`

### Task 2: Catalog content and loaders

**Files:**
- Create: `catalog/amd-settings.yaml`, `catalog/amd-profile-properties.yaml`, `catalog/amd-umd-names.yaml`
- Create: `src/ApexRig.Core/Amd/AmdCatalog.cs`
- Modify: `src/ApexRig.Core/ApexRig.Core.csproj` (exclude the three from the catalog glob; embed as `reference/amd-*.yaml`), `src/ApexRig.App/SelfTest.cs` (references step loads all three)
- Test: `tests/ApexRig.Catalog.Tests/AmdCatalogTests.cs`, `tests/ApexRig.Catalog.Tests/AmdContentTests.cs`

**Interfaces — Produces (`ApexRig.Core.Amd`):**
```csharp
public sealed record AmdCuratedSetting(AmdFeature Feature, string Title, string Description, string Implications,
    Evidence Evidence, Tier Tier, IReadOnlyDictionary<string, int>? Recommended,
    IReadOnlyDictionary<string, IReadOnlyDictionary<int, string>> ValueLabels, IReadOnlyList<string> Sources);
public sealed record AmdProfileProperty(AmdFeature Feature, string Field, string Property,
    IReadOnlyDictionary<int, string> Values, IReadOnlyList<string> Sources); // field value → ADL property value
public sealed record AmdUmdName(string Name, string Title, RegistryValue? Default, IReadOnlyList<string> Sources);
public static class AmdCatalog
{
    public static IReadOnlyList<AmdCuratedSetting> LoadCurated();          // embedded
    public static IReadOnlyList<AmdProfileProperty> LoadProfileProperties();
    public static IReadOnlyList<AmdUmdName> LoadUmdNames();
    public static IReadOnlyList<AmdCuratedSetting> CuratedFromYaml(string file, string yaml); // and the other two
}
```
Loaders reject unknown keys and missing sources with `"<file>:<line>: …"` (same style as `CpuReferences`).

- [ ] **Step 1: Failing tests** — `AmdCatalogTests`: unknown key → error with line number; missing `sources` → error; unknown feature/field → error; profile property with one source and no `predefinedProfile:` note → error. `AmdContentTests`: every `AmdFeature` has exactly one curated entry; every curated `Recommended` field is in `AmdFeatures.Fields`; all URLs are https; `LoadUmdNames()` names are unique case-insensitively.
- [ ] **Step 2: Run** `dotnet test tests/ApexRig.Catalog.Tests` — Expected: FAIL (types/files missing).
- [ ] **Step 3: Write content and loaders.** Curated text from AMD's own pages (amd.com feature pages, gpuopen ADLX docs) plus reviews; evidence/tier per the NVIDIA file's legend. Profile properties and UMD names: research (community tools' source, AMD predefined profiles); **an entry without enough sources is left out, not guessed**. Zero sourced profile properties is acceptable — the Games tab then says "No per-game settings are known yet" (ledger it).
- [ ] **Step 4: Run** `dotnet test tests/ApexRig.Catalog.Tests` — Expected: PASS.
- [ ] **Step 5: Commit** `content(catalog): AMD curated settings, profile properties, UMD names`

### Task 3: Actions, snapshots, dispatcher

**Files:**
- Modify: `src/ApexRig.Core/Catalog/Actions.cs`, `src/ApexRig.Core/Engine/Snapshots.cs`, `src/ApexRig.Core/Engine/ActionHandlers.cs`, `src/ApexRig.Core/Engine/BatchExecutor.cs`, `src/ApexRig.Core/Engine/WindowsDefaults.cs`
- Test: `tests/ApexRig.Core.Tests/Engine/AmdActionTests.cs`

**Interfaces — Produces:**
```csharp
public sealed record AmdFeatureAction(AmdFeatureState Target) : TweakAction;
public sealed record AmdProfileCreateAction(string Exe, string Profile) : TweakAction;
public sealed record AmdPropertyAction(string Profile, string Property, string? Value) : TweakAction; // null = remove
[JsonDerivedType(…, "amdFeature")] public sealed record AmdFeatureSnapshot(IReadOnlyList<AmdFeatureState> Group) : ActionSnapshot;
[JsonDerivedType(…, "amdCreate")]  public sealed record AmdProfileCreateSnapshot(string Profile, bool Existed) : ActionSnapshot;
[JsonDerivedType(…, "amdProp")]    public sealed record AmdPropertySnapshot(string Profile, string Property, string? Original) : ActionSnapshot;
// ActionDispatcher gains a ctor overload taking (…, INvidiaDrs nvidia, IAmdSettings amd, IAmdProfiles profiles); old overloads pass No… objects.
```
Capture of `AmdFeatureAction` reads every supported feature in `AmdFeatures.Group(f)`. Restore writes them back in group order. Detect = current state of the target feature equals `Target`. `AmdProfileCreateAction`: Detect Applied when the profile exists; Restore deletes only when `!Existed`. All three are excluded from Windows Defaults (`IsAtDefault` → null). `BatchExecutor` matching: feature by `Feature`; create by `Profile` (ordinal); property by `(Profile, Property)` ordinal.

- [ ] **Step 1: Failing tests** (`AmdActionTests`, fakes from Task 1):
  - `Feature_apply_and_revert_exact`: Chill {enabled 1, min 30, max 144} applied over {0,30,60}; revert → original state.
  - `Linked_feature_restored` (Review Focus 4): fake `OnWrite` turns Chill off when Anti-Lag is enabled; apply Anti-Lag on, revert → Chill is on again.
  - `Unsupported_group_member_skipped`: Boost unsupported → snapshot has AntiLag and Chill only, no throw.
  - `Refused_write_rolls_back`: `FailNextWrite` on the second action of a batch → first action's feature back to original, apply reports failure.
  - `Create_then_property_revert_removes_profile`: tweak [create, property]; revert → property removed then profile deleted; when the profile `Existed`, revert keeps it.
  - `Snapshots_round_trip_json`: each new snapshot serialises with its `$t` and deserialises equal.
- [ ] **Step 2: Run** `dotnet test tests/ApexRig.Core.Tests` — Expected: FAIL.
- [ ] **Step 3: Implement** the actions, snapshots, dispatcher cases and matching.
- [ ] **Step 4: Run** `dotnet test tests/ApexRig.Core.Tests` — Expected: PASS.
- [ ] **Step 5: Commit** `feat(engine): AMD feature, profile and property actions`

### Task 4: AmdTweakSource

**Files:**
- Create: `src/ApexRig.Core/Dynamic/AmdTweakSource.cs`
- Test: `tests/ApexRig.Core.Tests/Dynamic/AmdTweakSourceTests.cs`

**Interfaces — Produces:**
```csharp
public sealed class AmdTweakSource : IDynamicTweakSource
{
    public const string Category = "AMD driver settings"; public const int MaxRequests = 500;
    public AmdTweakSource(IAmdSettings settings, IAmdProfiles profiles, IAmdAdapter adapter,
        IReadOnlyList<AmdCuratedSetting> curated, IReadOnlyList<AmdProfileProperty> properties,
        IReadOnlyList<AmdUmdName> umdNames, DynamicRequestFile? store = null);
    public void RequestFeature(AmdFeatureState target);
    public void RequestGame(string exe, AmdFeature feature, string field, int value);   // via AmdProfileProperty
    public void RequestGameReset(string exe, AmdFeature feature, string field);         // remove property
    public void RequestUmd(string name, RegistryValue value);
    public void Forget(string id);
    public static string GlobalId(AmdFeature f);   // "amd.global.<feature lower>"
    public static string GameId(string exe);       // "amd.profile-<sha256(Normalize(exe))[..10]>"
    public static string UmdId(string name);       // "amd.umd.<sha256(name lower)[..10]>"
    public IReadOnlyList<TweakDefinition> Generate();
}
```
**Ruling carried from the plan:** Games changes for one executable are **one tweak** (`GameId`) whose actions are `[AmdProfileCreateAction?, AmdPropertyAction…]` — the create step is included only when `ProfileFor(exe)` is null, and its profile name is `"ApexRig: " + exe`. One tweak per game is what makes "the profile is removed when the last change is reverted" exact; the spec's `amd.<scope>.<key>` becomes `amd.profile-<hash>` for this scope.
Tiers/restart: global → curated entry's tier, `RestartKind.None`; game → `Tier.Advanced`, `RestartKind.None`; UMD → `Tier.Critical`, `RestartKind.Reboot`, action `RegistrySetAction(RegHive.Machine, adapter.UmdKeyPath, name, value, WindowsDefault: null)`.

- [ ] **Step 1: Failing tests:**
  - `Game_id_ignores_case_and_path` (Review Focus 3): `GameId("C:\\X\\Game.EXE") == GameId("game.exe")`.
  - `New_game_gets_create_action_first`; `Existing_profile_edited_in_place` (no create action, profile = existing name).
  - `Feature_request_generates_one_tweak` with the curated tier and `RestartKind.None`.
  - `Umd_request_is_registry_set_reboot_critical`.
  - `Requests_persist_capped_and_revalidated`: 501 stored → 500 loaded; an entry with an empty exe or unknown feature is dropped on load.
  - `Unavailable_backend_generates_nothing_for_it`: `NoAmdProfiles` → game requests produce no tweaks, others still do.
- [ ] **Step 2: Run** `dotnet test tests/ApexRig.Core.Tests` — Expected: FAIL.
- [ ] **Step 3: Implement** (mirror `NvidiaTweakSource`'s locking and persistence).
- [ ] **Step 4: Run** — Expected: PASS.
- [ ] **Step 5: Commit** `feat(core): AmdTweakSource`

### Task 5: ADLX native layer

**Files:**
- Create: `src/ApexRig.Windows/Amd/AdlxNative.cs`, `src/ApexRig.Windows/Amd/AdlxSettings.cs`
- Test: `tests/ApexRig.Integration/AdlxSettingsTests.cs`, `tests/ApexRig.Core.Tests/Amd/AdlxLayoutTests.cs` (if layouts live in Core) or `tests/ApexRig.Integration/AdlxLayoutTests.cs`

Transcribe from the ADLX SDK headers at a pinned commit of `github.com/GPUOpen-LibrariesAndSDKs/ADLX` (`SDK/Include/ADLXDefines.h`, `ISystem.h`, `I3DSettings.h`, and the per-feature `I3D*.h`), commit hash in a file comment. Vtable slot indices are constants named after the header methods. `AdlxSettings` loads `amdadlx64.dll` via `NativeLibrary.TryLoad`, calls `ADLXInitialize(ADLX_FULL_VERSION, out IADLXSystem*)`, picks the first discrete AMD GPU (else the first), and holds interface pointers released in `Dispose`. Every call checks `ADLX_RESULT`; a non-OK result or missing interface → feature unsupported (Review Focus 1). `ADLXTerminate` on dispose.

- [ ] **Step 1: Failing tests:** layout test pins `ADLX_RESULT` OK = 0, the `ADLX_IntRange` size (12) and the slot indices against the header values; `AdlxSettingsTests.No_amd_gpu_is_unavailable_not_crash` (runs everywhere: on this PC → `IsAvailable == false`, a reason, no exception); `Reads_every_supported_feature` skipped unless an AMD GPU is present (`Assert.Skip` with reason). `Failed_feature_lookup_is_unsupported` (Review Focus 1, runs everywhere): `AdlxSettings` built over a fake `I3DSettingsServices` vtable made of `[UnmanagedCallersOnly]` stubs where `GetChill` returns `ADLX_NOT_SUPPORTED` and `GetAntiLag` returns OK → `IsSupported(Chill)` false, `IsSupported(AntiLag)` true, no exception (needs an internal ctor taking the services pointer).
- [ ] **Step 2: Run** `dotnet test tests/ApexRig.Integration` — Expected: FAIL (types missing).
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** — Expected: PASS (AMD-only test skipped).
- [ ] **Step 5: Commit** `feat(windows): ADLX 3D settings`

### Task 6: ADL profiles and UMD adapter

**Files:**
- Create: `src/ApexRig.Windows/Amd/AdlNative.cs`, `src/ApexRig.Windows/Amd/AdlProfiles.cs`, `src/ApexRig.Windows/Amd/AmdAdapter.cs`, `src/ApexRig.Core/Amd/UmdText.cs`
- Test: `tests/ApexRig.Core.Tests/Amd/UmdTextTests.cs`, `tests/ApexRig.Integration/AdlProfilesTests.cs`, `tests/ApexRig.Integration/AmdAdapterTests.cs`

`AdlProfiles`: `atiadlxx.dll`, `ADL2_Main_Control_Create` (memory-alloc callback via `Marshal.AllocCoTaskMem`), `ADL2_ApplicationProfiles_*` signatures and structs transcribed from `github.com/GPUOpen-LibrariesAndSDKs/display-library` `include/adl_sdk.h`/`adl_structures.h` at a pinned commit; `System_Reload` after every write; `ADL2_Main_Control_Destroy` on dispose. `AmdAdapter`: enumerate `Class\{4d36e968-e325-11ce-bfc1-08002be10318}\NNNN` subkeys whose `MatchingDeviceId` matches the AMD GPU's PNP id prefix (`PCI\VEN_1002&DEV_xxxx`), take the first discrete one; `UmdValues()` lists values under `UMD`.
```csharp
public static class UmdText
{
    /// Binary that is UTF-16LE text: even length ≥ 2, ends with 00 00 or not, every char printable ASCII. Else null.
    public static string? Decode(byte[] data);
    public static byte[] Encode(string text, bool withTerminator);   // round-trips Decode for the same terminator
}
```
- [ ] **Step 1: Failing tests:** `UmdTextTests` (Review Focus 2): `31 00` → "1"; `31 00 00 00` → "1" and re-encodes to the same 4 bytes; odd length → null; `01 00` (control char) → null; empty → null. `AdlProfilesTests.No_amd_driver_is_unavailable` and `AmdAdapterTests.No_amd_gpu_is_not_present` (run here; no AMD GPU). Struct-size pins for the ADL structs used.
- [ ] **Step 2: Run** `dotnet test tests/ApexRig.Core.Tests` and `tests/ApexRig.Integration` — Expected: FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** — Expected: PASS.
- [ ] **Step 5: Commit** `feat(windows): ADL application profiles and AMD UMD key`

### Task 7: AMD page — Curated and Explore, navigation, hosting

**Files:**
- Create: `src/ApexRig.App/Amd/AmdViewModel.cs`, `src/ApexRig.App/Amd/AmdFeatureRow.cs`, `src/ApexRig.App/Amd/AmdRawRow.cs`, `src/ApexRig.App/Pages/AmdPage.xaml(.cs)`
- Modify: `src/ApexRig.App/Shell/ShellNavigation.cs` (`MainFor(bool nvidiaAvailable, bool amdAvailable)`), `src/ApexRig.App/Shell/MainWindow.xaml.cs`, `src/ApexRig.App/Hosting.cs` (register Windows implementations, `AmdTweakSource` as an `IDynamicTweakSource`, dispatcher overload; DEBUG `APEXRIG_FAKE_AMD=1` → fakes with sample data), `src/ApexRig.App/PageRegistrations.cs`
- Test: `tests/ApexRig.App.Tests/Amd/AmdViewModelTests.cs`, `tests/ApexRig.App.Tests/Shell/ShellNavigationTests.cs`

`AmdAvailable` = adapter present **and** any of settings/profiles/UMD available (spec §6.6.5). Each tab exposes `XxxAvailable` + `XxxUnavailableReason`. Curated rows: one per supported feature, fields as editors with ranges/labels; staged via `RequestFeature`. Explore rows: every UMD value — DWORD/string editable, binary editable only when `UmdText.Decode` isn't null (written back with the original kind via `Encode`), else read-only hex; "Changed" when a known default exists and differs; search + changed-only. Reset Shader Cache button calls `ResetShaderCache()` directly (confirm dialog; not a tweak). Page subtitle: "Built without testing on an AMD card — please report anything that looks wrong."

- [ ] **Step 1: Failing tests:** `Nav_hides_amd_without_amd`, `Nav_shows_both_on_hybrid_laptop`; `Unsupported_feature_hidden`; `Editing_needs_advanced` (CanEdit false → rows not editable, staging refused with a warning); `Curated_edit_stages_feature_request`; `Explore_binary_text_editable_binary_blob_readonly`; `Tab_unavailable_shows_reason_others_work` (NoAmdSettings + fake profiles → Curated reason shown, Games available).
- [ ] **Step 2: Run** `dotnet test tests/ApexRig.App.Tests` — Expected: FAIL.
- [ ] **Step 3: Implement** (reuse NVIDIA row styles from `NvidiaPage.xaml`).
- [ ] **Step 4: Run** — Expected: PASS.
- [ ] **Step 5: Commit** `feat(app): AMD page Curated and Explore`

### Task 8: Games tab, changed list, export/import

**Files:**
- Create: `src/ApexRig.Core/Amd/AmdProfileExport.cs`
- Modify: `src/ApexRig.App/Amd/AmdViewModel.cs`, `src/ApexRig.App/Pages/AmdPage.xaml`
- Test: `tests/ApexRig.Core.Tests/Amd/AmdProfileExportTests.cs`, `tests/ApexRig.App.Tests/Amd/AmdGamesTests.cs`

```csharp
public sealed record AmdImportResult(string? Exe, IReadOnlyList<(AmdFeature Feature, string Field, int Value)> Settings, int Skipped, string? Error);
public static class AmdProfileExport
{
    public const string Format = "apexrig-amd-profile"; public const int Version = 1;
    public const int MaxBytes = 1_048_576; public const int MaxEntries = 500;
    public static string Export(string exe, IEnumerable<(AmdFeature Feature, string Field, int Value)> changed);
    public static AmdImportResult Import(string json, Func<AmdFeature, string, bool> isKnownGameField);
}
```
Games tab: search profiles/executables (max 200 results, like NVIDIA), "Add a game" by picking an `.exe` (normalised), per-game rows only for features with an `AmdProfileProperty`; "No per-game settings are known yet" when none. Changed list = games with an applied or pending ApexRig tweak plus profiles holding any known property set by another tool.

- [ ] **Step 1: Failing tests:** `AmdProfileExportTests` (Review Focus 5): round-trip; NVIDIA export (`apexrig-nvidia-profile`) → Error; wrong version → Error; > `MaxBytes` → Error; > `MaxEntries` → Error; unknown field → skipped count, rest kept; malformed JSON → Error. `AmdGamesTests`: `Add_game_normalises_exe`; `No_known_properties_shows_note`; `Import_rejected_stages_nothing`; `Changed_list_includes_other_tool_changes`.
- [ ] **Step 2: Run** `dotnet test tests/ApexRig.Core.Tests` and `tests/ApexRig.App.Tests` — Expected: FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** — Expected: PASS.
- [ ] **Step 5: Commit** `feat(app): AMD Games tab with export/import`

### Task 9: Version, docs, verification

**Files:** `Directory.Build.props` (0.9.0), `tests/ApexRig.App.Tests/SelfTestTests.cs` (pin "0.9.0"), `README.md` (AMD bullet: what each tab does, tested with fakes only).

- [ ] **Step 1:** Bump and document.
- [ ] **Step 2:** `dotnet build -c Release` → 0 warnings; `dotnet test` → all pass.
- [ ] **Step 3:** `pwsh -NoProfile -File tools/Build-Release.ps1 -Version 0.9.0 -SkipTests -OutDir <scratchpad>\rel090` → self-test `PASS references` on both layouts.
- [ ] **Step 4:** Screenshots: real PC (no AMD page in the sidebar) and DEBUG `APEXRIG_FAKE_AMD=1` (AMD page, each tab) via `tools/Capture-Screens.ps1`.
- [ ] **Step 5: Commit** `chore: version 0.9.0`
