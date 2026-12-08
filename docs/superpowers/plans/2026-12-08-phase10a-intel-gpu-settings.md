# Phase 10a: Intel GPU Settings Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** An Intel page (Curated, Explore, Games) that reads and changes Intel driver settings with preview, journal and exact (or honestly-labelled) revert, shown for Arc / Intel-only PCs or when the user switches it on.

**Architecture:** Two platform interfaces in Core: `IIntelSettings` (IGCL 3D features, global and per app) and `IIntelAdapter` (the present device's class key), each with a `No…` null object. New typed actions + snapshots go through `ActionDispatcher`/`BatchExecutor`; raw edits reuse `RegistrySetAction`. `IntelTweakSource` turns page requests into dynamic tweaks like `AmdTweakSource`. IGCL is called from C# with `NativeLibrary` + function pointers. The page mirrors `AmdPage`.

**Tech Stack:** C#/.NET 10, WPF + WPF-UI, CommunityToolkit.Mvvm, YamlDotNet, xUnit v3 + Shouldly.

**Spec:** `docs/superpowers/specs/2026-12-08-phase10a-intel-gpu-settings-design.md`

## Global Constraints

- No new NuGet packages and no C++ project. Native calls via `NativeLibrary` + function pointers, like `AdlxNative.cs`.
- `ControlLib.dll` is loaded only by full path `Path.Combine(Environment.SystemDirectory, "ControlLib.dll")` — never by bare name.
- User-facing text lives in catalog YAML; logic in code. Every curated entry, raw name and Arc device id has at least one https `sources:` URL.
- Editing on every Intel tab requires Advanced mode (`CanEdit = settings.Current.AdvancedMode`, as `AmdViewModel`).
- A missing/old `ControlLib.dll`, a different IGCL major version, a missing export, a non-success `ctl_result_t` or an exception → "Intel driver settings aren't available: <reason>", never a crash or hang.
- Every write records its before value first; a failed apply rolls back what that apply wrote (existing `BatchExecutor` rule).
- Page note, verbatim: "Tested on Intel integrated graphics only, not on an Arc card — please report anything that looks wrong."
- Per-project test runs build themselves: `dotnet test tests/<Project>` — never `--no-build` (root builds go to `bin/x64`).
- Native read tests run when IGCL is available (the owner's laptop) and skip elsewhere; native **write** tests also need `APEXRIG_INTEL=1` and restore what they change in the same test.
- Version 0.11.0.

## Review Focus

1. **IGCL present but the driver older than a feature** (feature absent from `ctlGetSupported3DCapabilities`, or its get returns an error): that feature is hidden; other features and tabs still work. Test in Task 2 (fake caps) and Task 7.
2. **A stale class key for an Intel GPU no longer present** (the owner's laptop has `0000` for `DEV_46A3`): Explore reads the present device's key, never the stale one. Test in Task 3.
3. **Executable names with case, a path, or invalid** (`Game.EXE`, `C:\Games\game.exe`, `game.bat`, `a/b.exe`, longer than IGCL's limit): normalised to `game.exe` or rejected before any IGCL call; same tweak id for the same game. Test in Task 1 and Task 6.
4. **A conflicting feature switched off by the driver** (setting feature A makes the driver turn B off): revert restores B too. Test in Task 5.
5. **"Show the Intel graphics page" toggled while the app runs**: the page appears/disappears without a restart; an NVIDIA + Intel iGPU laptop hides it by default. Test in Task 7.

---

### Task 1: Core model, platform interfaces, Intel presence

**Files:**
- Create: `src/ApexRig.Core/Platform/Intel.cs`
- Modify: `src/ApexRig.Core/Catalog/CatalogValidator.cs` (KnownConditions), `src/ApexRig.Windows/LiveConditions.cs`, `src/ApexRig.App/Tweaks/TweakCardViewModel.cs`, `src/ApexRig.Core/Storage/AppSettings.cs`
- Create: `tests/ApexRig.TestFakes/FakeIntel.cs`
- Test: `tests/ApexRig.Core.Tests/Intel/IntelModelTests.cs`, `tests/ApexRig.Core.Tests/Catalog/CatalogValidatorTests.cs`, `tests/ApexRig.Core.Tests/Storage/AppSettingsTests.cs`

**Interfaces — Produces (all in `ApexRig.Core.Platform`):**
```csharp
public enum IntelFeature { FramePacing, EnduranceGaming, FrameLimit, Anisotropic, Cmaa, TextureFilteringQuality,
    AdaptiveTessellation, SharpeningFilter, Msaa, GamingFlipModes, VrrWindowedBlt, LowLatency, FrameGeneration,
    PrebuiltShaderDownload }   // single-int features only; custom-struct ones (adaptive sync plus, app profiles…) are out
public sealed record IntelFeatureInfo(IntelFeature Feature, bool PerApp, IReadOnlyList<IntelFeature> Conflicts,
    int Min, int Max, IReadOnlyList<int>? Choices, bool IsFlags);
public interface IIntelSettings
{
    bool IsAvailable { get; } string? UnavailableReason { get; } string AdapterName { get; } bool IsDiscrete { get; }
    IReadOnlyList<IntelFeatureInfo> Supported();
    /// app null = global. <exception cref="InvalidOperationException">unsupported or the driver refused.</exception>
    int Read(IntelFeature f, string? app);
    void Write(IntelFeature f, string? app, int value);
    bool HasEntry(string app);                 // true when unknown (never removes what it can't see)
    IReadOnlyList<string>? Apps();             // null = IGCL can't list apps with settings
    bool CanRemoveApp { get; } void RemoveApp(string app);   // RemoveApp throws when !CanRemoveApp
    bool PerAppNeedsSwitch { get; } bool PerAppSwitchOn { get; } void SetPerAppSwitch(bool on);
}
public sealed record IntelRawValue(string Name, RegistryValue Value);
public interface IIntelAdapter
{
    bool IsPresent { get; } string? DeviceName { get; }
    string? ClassKeyPath { get; }   // HKLM-relative SYSTEM\CurrentControlSet\Control\Class\{4d36e968-…}\NNNN
    IReadOnlyList<IntelRawValue> Values();   // top-level values only
}
public static class IntelExe
{
    public const int MaxLength = 127;   // Task 2 replaces with the header's ApplicationNameLength limit if smaller
    /// File name only, lower-invariant, must end ".exe", no path separators after taking the file name.
    /// <exception cref="ArgumentException">empty, not .exe, or too long.</exception>
    public static string Normalize(string exeOrPath);
}
public static class IntelVisibility
{
    /// PCI display adapters only (ROOT\, SWD\ and other non-PCI ids ignored).
    public static bool OnlyIntel(IEnumerable<string> pnpDeviceIds);
    public static bool ShowPage(bool anyBackend, bool discrete, bool onlyIntel, bool settingOn) =>
        anyBackend && (discrete || onlyIntel || settingOn);
}
public sealed class NoIntelSettings : IIntelSettings; public sealed class NoIntelAdapter : IIntelAdapter; // .Instance each
```
Plus `KnownConditions.IntelPresent = "gpu.intelPresent"` in `All`, and `AppSettings` gains trailing `bool ShowIntelPage = false`.

- [ ] **Step 1: Failing tests** — `IntelModelTests`:
  - `Normalize_exe` (Review Focus 3): `"C:\\Games\\Game.EXE"` and `"game.exe"` → `"game.exe"`; `"game.bat"`, `""`, `"   "`, a 200-char name → `ArgumentException`.
  - `Only_intel_ignores_non_pci`: `[PCI\VEN_8086&DEV_7D67…, ROOT\BasicDisplay\0000]` → true; `[PCI\VEN_8086…, PCI\VEN_10DE…]` → false; `[]` → false.
  - `Show_page_rule`: hybrid NVIDIA + Intel iGPU (`discrete:false, onlyIntel:false, settingOn:false`) → false; same with `settingOn:true` → true; Arc → true; `anyBackend:false` → false whatever else.
  - `No_objects_are_unavailable_with_reason`: `IsAvailable/IsPresent == false`, a reason, empty lists, `Apps()` null, writes throw `InvalidOperationException`.
  - `AppSettingsTests.Show_intel_page_defaults_off_and_round_trips`; an old settings file without the member loads with `false`.
  - Update the pinned condition list in `CatalogValidatorTests` with `"gpu.intelPresent"`.
- [ ] **Step 2: Run** `dotnet test tests/ApexRig.Core.Tests` — Expected: build errors for missing types.
- [ ] **Step 3: Implement** the types. `LiveConditions`: `IntelPresent` = `VideoControllerFrom("VEN_8086")`. `TweakCardViewModel.RequirementText`: `"Intel graphics not found"`. `FakeIntel.cs`: `FakeIntelSettings` (in-memory global + per-app values, configurable `Supported()`, `Apps()`, `CanRemoveApp`, `PerAppNeedsSwitch`, `FailNextWrite`, and an `OnWrite` hook so a test can make the "driver" switch a conflicting feature off), `FakeIntelAdapter`.
- [ ] **Step 4: Run** `dotnet test tests/ApexRig.Core.Tests` — Expected: PASS.
- [ ] **Step 5: Commit** `feat(core): Intel GPU model and platform interfaces`

### Task 2: IGCL native layer and the laptop probe

**Files:**
- Create: `src/ApexRig.Windows/Intel/IgclNative.cs`, `src/ApexRig.Windows/Intel/IgclSettings.cs`
- Test: `tests/ApexRig.Integration/IgclSettingsTests.cs`, `tests/ApexRig.Integration/IgclLayoutTests.cs`, `tests/ApexRig.Integration/Gate.cs` (add `Intel()` = skip unless IGCL available, `IntelWrite()` = also `APEXRIG_INTEL=1`)

Transcribe from `igcl_api.h` at a pinned commit of `github.com/intel/drivers.gpu.control-library` (commit hash in a file comment): `ctl_init_args_t`, `ctl_3d_feature_caps_t`, `ctl_3d_feature_details_t`, `ctl_3d_feature_getset_t`, `ctl_property_t`, the adapter enumeration call and properties (`CTL_ADAPTER_PROPERTIES_FLAG_INTEGRATED`), `ctl_3d_feature_t` values, `CTL_3D_FEATURE_GLOBAL_OR_PER_APP`. `IgclSettings.Create()` follows spec §6.1 and §6.6.9 (major-version rule, per-feature support from caps). Feature values: enum and int features as their int; bool as 0/1; flip-mode flags as the bitmask (`IsFlags`).

**The probe (spec §6.6.3, 7, 8):** `IgclProbeTests` (gated `Gate.IntelWrite()`) answers three questions on the laptop and the task's ledger records each answer as a `Ruling:`:
1. Can IGCL list applications that have per-app settings? → `Apps()` returns the list or null.
2. Can IGCL remove an application's entry (a documented call, or a documented "reset to global" value)? → `CanRemoveApp`.
3. Do per-app values take effect while `GLOBAL_OR_PER_APP` isn't `PER_APP`? (Write a per-app frame limit for a dummy `apexrig-probe.exe`, read it back with the switch off and on.) → `PerAppNeedsSwitch`.
The probe restores everything it changed. `HasEntry` follows from 1 (or from the per-app read's "not found" result if IGCL reports one; else returns true).

- [ ] **Step 1: Failing tests:** `IgclLayoutTests` pins struct sizes/offsets and the enum values used against the header. `No_igcl_is_unavailable_not_crash` (runs everywhere): `IgclSettings.Create(dllPath: "<missing path>")` → `IsAvailable == false`, a reason, no exception. `Wrong_major_version_is_unavailable` (internal ctor taking the reported version) → reason names both versions. `Reads_every_supported_feature` (`Gate.Intel()`): every `Supported()` feature reads globally without throwing. `Global_write_round_trips` (`Gate.IntelWrite()`): frame limit set to a new value, read back, restored. `Missing_feature_is_hidden` (Review Focus 1, runs everywhere, internal ctor over fake caps): a feature absent from caps is not in `Supported()` and `Read` throws `InvalidOperationException`.
- [ ] **Step 2: Run** `dotnet test tests/ApexRig.Integration` — Expected: FAIL (types missing).
- [ ] **Step 3: Implement**, then run the probe on the laptop with `APEXRIG_INTEL=1` and ledger its three answers.
- [ ] **Step 4: Run** `dotnet test tests/ApexRig.Integration` (and with `APEXRIG_INTEL=1`) — Expected: PASS.
- [ ] **Step 5: Commit** `feat(windows): IGCL 3D settings`

### Task 3: The present device's class key

**Files:**
- Create: `src/ApexRig.Windows/Intel/IntelAdapter.cs`
- Test: `tests/ApexRig.Integration/IntelAdapterTests.cs`

`IntelAdapter.Create()` takes the Intel display device from `Win32_PnPEntity`/`Win32_VideoController` (discrete first, else integrated), reads its `Driver` property (`{4d36e968-e325-11ce-bfc1-08002be10318}\NNNN`) via `CM_Get_DevNode_Registry_Property(CM_DRP_DRIVER)` or `Win32_PnPSignedDriver`/`SetupAPI`, and opens that class subkey. It never enumerates `MatchingDeviceId`. Raw binary values reuse `ApexRig.Core.Amd.UmdText` (UTF-16 text detection) unchanged.
```csharp
internal static string? ClassKeyFrom(string? driverProperty);   // "{4d36e968-…}\0003" → "SYSTEM\…\Class\{4d36e968-…}\0003"; anything else → null
```
- [ ] **Step 1: Failing tests:** `ClassKeyFrom` accepts only the display class GUID and a 4-digit index (`..\0003` → path; `{other-guid}\0003`, `{4d36e968…}\..\x`, null → null). `Present_device_key_not_stale` (Review Focus 2, `Gate.Intel()`): on the laptop `ClassKeyPath` ends `\0003` and its `MatchingDeviceId` contains `DEV_7D67` — asserted as "the key's `MatchingDeviceId` matches the present device's PNP id", not a hard-coded index. `No_intel_gpu_is_not_present` via an internal ctor with no devices.
- [ ] **Step 2: Run** `dotnet test tests/ApexRig.Integration` — Expected: FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** — Expected: PASS.
- [ ] **Step 5: Commit** `feat(windows): Intel adapter class key`

### Task 4: Catalog content and loaders

**Files:**
- Create: `catalog/intel-settings.yaml`, `catalog/intel-raw-names.yaml`, `catalog/intel-arc-devices.yaml`
- Create: `src/ApexRig.Core/Intel/IntelCatalog.cs`
- Modify: `src/ApexRig.Core/ApexRig.Core.csproj` (exclude from the catalog glob; embed as `reference/intel-*.yaml`), `src/ApexRig.App/SelfTest.cs` (references step loads all three)
- Test: `tests/ApexRig.Catalog.Tests/IntelCatalogTests.cs`, `tests/ApexRig.Catalog.Tests/IntelContentTests.cs`

**Interfaces — Produces (`ApexRig.Core.Intel`):**
```csharp
public sealed record IntelCuratedSetting(IntelFeature Feature, string Title, string Description, string Implications,
    Evidence Evidence, Tier Tier, int? Recommended, IReadOnlyDictionary<int, string> ValueLabels, IReadOnlyList<string> Sources);
public sealed record IntelRawName(string Name, string Title, RegistryValue? Default, IReadOnlyList<string> Sources);
public sealed record IntelArcDevices(IReadOnlyList<string> DeviceIds, IReadOnlyList<string> Sources); // "DEV_56A0" form
public static class IntelCatalog
{
    public static IReadOnlyList<IntelCuratedSetting> LoadCurated();
    public static IReadOnlyList<IntelRawName> LoadRawNames();
    public static IntelArcDevices LoadArcDevices();
    public static IReadOnlyList<IntelCuratedSetting> CuratedFromYaml(string file, string yaml); // and the other two
}
```
Loaders reject unknown keys and missing sources with `"<file>:<line>: …"` (same style as `AmdCatalog`).

- [ ] **Step 1: Failing tests** — `IntelCatalogTests`: unknown key → error with line number; missing `sources` → error; unknown feature → error; malformed Arc id → error. `IntelContentTests`: every `IntelFeature` has exactly one curated entry; labels exist for every choice of enum features; all URLs https; raw names unique case-insensitively; Arc ids unique.
- [ ] **Step 2: Run** `dotnet test tests/ApexRig.Catalog.Tests` — Expected: FAIL.
- [ ] **Step 3: Write content and loaders.** Curated text from Intel's own pages (Intel Graphics Software help, IGCL docs, Intel support articles) plus reviews; evidence/tier per the NVIDIA file's legend. Raw names: only entries with a source; **an entry without a source is left out, not guessed**. Arc device ids from Intel's published device-id table.
- [ ] **Step 4: Run** `dotnet test tests/ApexRig.Catalog.Tests` — Expected: PASS.
- [ ] **Step 5: Commit** `content(catalog): Intel curated settings, raw names, Arc devices`

### Task 5: Actions, snapshots, dispatcher

**Files:**
- Modify: `src/ApexRig.Core/Catalog/Actions.cs`, `src/ApexRig.Core/Engine/Snapshots.cs`, `src/ApexRig.Core/Engine/ActionHandlers.cs`, `src/ApexRig.Core/Engine/BatchExecutor.cs`, `src/ApexRig.Core/Engine/WindowsDefaults.cs`
- Test: `tests/ApexRig.Core.Tests/Engine/IntelActionTests.cs`

**Interfaces — Produces:**
```csharp
public sealed record IntelFeatureAction(IntelFeature Feature, string? App, int Value) : TweakAction;
public sealed record IntelAppEntryAction(string App) : TweakAction;           // marks "ApexRig created this app's entry"
public sealed record IntelPerAppSwitchAction() : TweakAction;                  // turns the per-app switch on
[JsonDerivedType(…, "intelFeature")] public sealed record IntelFeatureSnapshot(string? App, IReadOnlyList<IntelFeatureValue> Group) : ActionSnapshot;
[JsonDerivedType(…, "intelEntry")]   public sealed record IntelAppEntrySnapshot(string App, bool Existed) : ActionSnapshot;
[JsonDerivedType(…, "intelSwitch")]  public sealed record IntelPerAppSwitchSnapshot(bool WasOn) : ActionSnapshot;
public sealed record IntelFeatureValue(IntelFeature Feature, int Value);
// ActionDispatcher gains a ctor overload adding IIntelSettings; existing overloads pass NoIntelSettings.Instance.
```
Capture of `IntelFeatureAction` reads the feature **and every supported feature in its `Conflicts`** at the same scope. Restore writes them back, the target last. Detect = current value equals `Value`. `IntelAppEntryAction`: Detect Applied when `HasEntry`; Restore calls `RemoveApp` only when `!Existed && CanRemoveApp`. `IntelPerAppSwitchAction`: Detect Applied when on; Restore turns it off only when `!WasOn`. All three excluded from Windows Defaults. `BatchExecutor` matching: feature by `(Feature, App)`; entry by `App`; switch by type.

- [ ] **Step 1: Failing tests** (fakes from Task 1):
  - `Global_feature_apply_and_revert_exact`.
  - `Conflicting_feature_restored` (Review Focus 4): fake `OnWrite` turns `FrameLimit` off when `EnduranceGaming` is set; apply, revert → `FrameLimit` back to its old value.
  - `Refused_write_rolls_back`: `FailNextWrite` on the second action → first back to original, apply reports failure.
  - `Entry_removed_on_revert_only_when_created_and_removable`: `[entry, feature]` with `Existed:false, CanRemoveApp:true` → revert removes the entry; `Existed:true` or `CanRemoveApp:false` → entry kept.
  - `Switch_reverted_only_when_apexrig_turned_it_on`.
  - `Snapshots_round_trip_json`.
- [ ] **Step 2: Run** `dotnet test tests/ApexRig.Core.Tests` — Expected: FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** — Expected: PASS.
- [ ] **Step 5: Commit** `feat(engine): Intel feature, app entry and per-app switch actions`

### Task 6: IntelTweakSource

**Files:**
- Create: `src/ApexRig.Core/Dynamic/IntelTweakSource.cs`
- Test: `tests/ApexRig.Core.Tests/Dynamic/IntelTweakSourceTests.cs`

```csharp
public sealed class IntelTweakSource : IDynamicTweakSource
{
    public const string Category = "Intel driver settings"; public const int MaxRequests = 500;
    public const string PinnedRevertNote = "Undo sets this game back to {0} rather than removing its entry.";
    public const string SwitchNote = "Turns on Intel's per-game settings.";
    public IntelTweakSource(IIntelSettings settings, IIntelAdapter adapter, IReadOnlyList<IntelCuratedSetting> curated,
        IReadOnlyList<IntelRawName> rawNames, DynamicRequestFile? store = null);
    public void RequestFeature(IntelFeature f, int value);
    public void RequestGame(string exe, IntelFeature f, int value);
    public void RequestRaw(string name, RegistryValue value);
    public void Forget(string id);
    public static string GlobalId(IntelFeature f);   // "intel.global.<feature lower>"
    public static string GameId(string exe);         // "intel.app-<sha256(Normalize(exe))[..10]>"
    public static string RawId(string name);         // "intel.raw.<sha256(name lower)[..10]>"
    public IReadOnlyList<TweakDefinition> Generate();
}
```
One tweak per game (`GameId`), actions in order: `[IntelPerAppSwitchAction?, IntelAppEntryAction?, IntelFeatureAction…]` — the switch only when `PerAppNeedsSwitch`, the entry only when `!HasEntry(exe)`. The game tweak's description adds `SwitchNote` when the switch step is present, and `PinnedRevertNote` (with the current per-app value's label) when the entry is new and `!CanRemoveApp` (owner chose A). Only features with `PerApp` are accepted for games. Tiers/restart: global → curated tier, `RestartKind.None`; game → `Tier.Advanced`, `RestartKind.None`; raw → `Tier.Critical`, `RestartKind.Reboot`, `RegistrySetAction(RegHive.Machine, adapter.ClassKeyPath, name, value, WindowsDefault: null)`.

- [ ] **Step 1: Failing tests:**
  - `Game_id_ignores_case_and_path` (Review Focus 3); `Invalid_exe_rejected_before_any_call` (fake records zero calls for `"game.bat"`).
  - `New_game_with_switch_and_removable_entry` → actions `[switch, entry, feature]`, description has `SwitchNote`, not `PinnedRevertNote`.
  - `New_game_not_removable_says_pinned` → description contains the formatted `PinnedRevertNote`.
  - `Existing_entry_no_entry_action`; `Non_per_app_feature_refused_for_game`.
  - `Raw_request_is_registry_set_reboot_critical`.
  - `Requests_persist_capped_and_revalidated`: 501 → 500; bad exe or unknown feature dropped on load.
  - `Unavailable_settings_generate_no_feature_tweaks_raw_still_works`.
- [ ] **Step 2: Run** `dotnet test tests/ApexRig.Core.Tests` — Expected: FAIL.
- [ ] **Step 3: Implement** (mirror `AmdTweakSource` locking and persistence; file `intel-requests.json`).
- [ ] **Step 4: Run** — Expected: PASS.
- [ ] **Step 5: Commit** `feat(core): IntelTweakSource`

### Task 7: Intel page — Curated and Explore, navigation, Settings switch, hosting

**Files:**
- Create: `src/ApexRig.App/Intel/IntelViewModel.cs`, `src/ApexRig.App/Intel/IntelFeatureRow.cs`, `src/ApexRig.App/Intel/IntelRawRow.cs`, `src/ApexRig.App/Pages/IntelPage.xaml(.cs)`, `src/ApexRig.App/DebugFakeIntel.cs`
- Modify: `src/ApexRig.App/Shell/ShellNavigation.cs` (`MainFor(bool nvidia, bool amd, bool intel)`), `src/ApexRig.App/Shell/MainWindow.xaml.cs` (rebuild the sidebar when settings change), `src/ApexRig.App/Pages/SettingsPage.xaml` + `SettingsViewModel.cs` (the switch), `src/ApexRig.App/Hosting.cs`, `src/ApexRig.App/PageRegistrations.cs` (or wherever AMD's page is registered)
- Test: `tests/ApexRig.App.Tests/Intel/IntelViewModelTests.cs`, `tests/ApexRig.App.Tests/Shell/ShellNavigationTests.cs`, `tests/ApexRig.App.Tests/SettingsViewModelTests.cs`

`IntelAvailable` = `IntelVisibility.ShowPage(settings or adapter available, IsDiscrete || Arc id match, OnlyIntel(video controllers), Settings.ShowIntelPage)`. If the settings service has no change notification, add one (`event Action<AppSettings>? Changed` raised after save) and have `MainWindow` recompute `MainFor` on it. Curated rows: one per supported feature, editor by kind (choices → combo with labels, range → number box, flags → checkboxes per known flag, bool → toggle); staged via `RequestFeature`. Explore rows as AMD's (DWORD/string editable, UTF-16 binary editable via `UmdText`, other binary read-only hex, "Changed", search, changed-only). DEBUG `APEXRIG_FAKE_INTEL=1` → fakes with sample data. Settings switch label "Show the Intel graphics page", help "Shown automatically for Arc cards and PCs whose only graphics is Intel."

- [ ] **Step 1: Failing tests:** `Nav_hides_intel_on_hybrid_by_default`, `Nav_shows_intel_when_switch_on` (Review Focus 5: flipping the setting raises the change and the recomputed list includes the page — test at the `MainFor`/view-model level), `Nav_shows_intel_for_arc`; `Unsupported_feature_hidden`; `Editing_needs_advanced`; `Curated_edit_stages_feature_request`; `Explore_binary_text_editable_blob_readonly`; `Tab_unavailable_shows_reason_others_work` (NoIntelSettings + fake adapter → Curated reason, Explore works); `Settings_switch_persists`.
- [ ] **Step 2: Run** `dotnet test tests/ApexRig.App.Tests` — Expected: FAIL.
- [ ] **Step 3: Implement** (reuse AMD/NVIDIA row styles).
- [ ] **Step 4: Run** — Expected: PASS.
- [ ] **Step 5: Commit** `feat(app): Intel page Curated and Explore`

### Task 8: Games tab, changed list, export/import

**Files:**
- Create: `src/ApexRig.Core/Intel/IntelProfileExport.cs`
- Modify: `src/ApexRig.App/Intel/IntelViewModel.cs` (or `IntelViewModel.Games.cs`), `src/ApexRig.App/Pages/IntelPage.xaml`
- Test: `tests/ApexRig.Core.Tests/Intel/IntelProfileExportTests.cs`, `tests/ApexRig.App.Tests/Intel/IntelGamesTests.cs`

```csharp
public sealed record IntelImportResult(string? Exe, IReadOnlyList<IntelFeatureValue> Settings, int Skipped, string? Error);
public static class IntelProfileExport
{
    public const string Format = "apexrig-intel-profile"; public const int Version = 1;
    public const int MaxBytes = 1_048_576; public const int MaxEntries = 500;
    public static string Export(string exe, IEnumerable<IntelFeatureValue> changed);
    public static IntelImportResult Import(string json, Func<IntelFeature, bool> isPerAppFeature);
}
```
Games list per spec §6.6.3: when `Apps()` isn't null, those apps (with "changed by you or another tool"); when null, the games ApexRig has changed plus "Add a game", with the note "Intel's library can't list other games' settings, so only games changed here are shown." "Add a game" picks an `.exe` (normalised). Per-game rows only for `PerApp` features.

- [ ] **Step 1: Failing tests:** export round-trip; AMD/NVIDIA export → Error; wrong version, > `MaxBytes`, > `MaxEntries`, malformed JSON → Error; unknown or non-per-app feature → skipped. `IntelGamesTests`: `Add_game_normalises_exe`; `Unlistable_apps_shows_note_and_own_games`; `Listed_apps_include_other_tool_changes`; `Import_rejected_stages_nothing`.
- [ ] **Step 2: Run** `dotnet test tests/ApexRig.Core.Tests` and `tests/ApexRig.App.Tests` — Expected: FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** — Expected: PASS.
- [ ] **Step 5: Commit** `feat(app): Intel Games tab with export/import`

### Task 9: Version, docs, verification, laptop pass

**Files:** `Directory.Build.props` (0.11.0), `tests/ApexRig.App.Tests/SelfTestTests.cs` (pin "0.11.0"), `README.md` (Intel bullet: who sees the page, what each tab does, tested on Intel integrated graphics only).

- [ ] **Step 1:** Bump and document.
- [ ] **Step 2:** `dotnet build -c Release` → 0 warnings; `dotnet test` → all pass; `APEXRIG_INTEL=1 dotnet test tests/ApexRig.Integration --filter "FullyQualifiedName~Igcl|FullyQualifiedName~IntelAdapter"` → pass on the laptop.
- [ ] **Step 3:** `pwsh -NoProfile -File tools/Build-Release.ps1 -Version 0.11.0 -SkipTests -OutDir <scratchpad>\rel0110` → self-test PASS on both layouts.
- [ ] **Step 4:** Screenshots via `tools/Capture-Screens.ps1 -Pages Intel` (each tab) with the Settings switch on, on the real laptop (not fakes).
- [ ] **Step 5:** Manual pass for the owner (spec §6.5), written into the final message as a checklist: change one curated feature globally and for one game in ApexRig, check both in Intel Graphics Software, revert both from History, check again.
- [ ] **Step 6: Commit** `chore: version 0.11.0`
