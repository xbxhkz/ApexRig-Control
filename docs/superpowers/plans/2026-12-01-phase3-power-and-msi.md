# ApexRig-Control Phase 3 — Power Profiles & MSI Interrupts Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Add the Power page (manage power plans, edit curated and hidden settings with explanations, create an ApexRig performance plan) and the Interrupts page (per-PCI-device MSI mode and interrupt priority, with a reference database of benefits and risks). Every change goes through the existing Pending → Review → restore point → journal → revert pipeline.

**Architecture:**
- Plan- and device-specific changes are **dynamic tweaks**: `TweakDefinition`s generated at runtime by `IDynamicTweakSource`s (power settings, MSI devices) and merged into `CatalogState.Catalog`. Planner, executor, journal, History and the I3 snapshot-vs-catalog check all work unchanged.
- The Tweaks page, presets, the Dashboard counts and **Windows Defaults use `CatalogState.BaseCatalog` only**, so dynamic tweaks never show up there or get reset.
- Power settings use a new typed action, `PowerSettingAction`, backed by `IPowerAccess` (powrprof).
- MSI uses existing registry actions under the device's `Enum` key.
- Plan management (activate, duplicate, rename, delete, create the ApexRig plan) consists of direct, confirmed page actions. They are not tweaks.

**Tech Stack:** Same as Phases 1–2. P/Invoke to `powrprof.dll` and `setupapi.dll`. No new packages.

**Spec:** `docs/superpowers/specs/2026-12-01-apexrig-control-design.md` §7.6 (Power) and §7.7 (MSI), plus the Phase 2 addendum (`…-phase2-restyle-presets-impact-design.md`) for visual style. This plan's decisions are listed under Decisions.

## Decisions (made in this plan, from the approved spec)

1. **Dynamic tweaks.** Ids look like `power.<plan8>.<setting-key>` and `msi.<dev10>.<mode|priority>`:
   - `<plan8>` is the first 8 hex characters of the scheme GUID.
   - `<dev10>` is the first 10 hex characters of SHA-256 over the upper-cased device instance id.
   - Categories are "Power plan settings" and "Interrupts (MSI)".
2. **Editing a value.** The page calls `source.Request(...)` to set the target value, refreshes `CatalogState`, then stages `Apply` in the shared Pending set. The user reviews and applies from the Pending bar as usual.
3. **Revert safety.** The I3 check already compares snapshot targets (hive, path and name, or scheme, subgroup and setting) against the regenerated definition. If a device or plan is gone, its revert is *Skipped* (Phase 1 I1 behavior) with the message "no longer in this version's catalog". The page explains: reconnect the device, or use a restore point.
4. **MSI needs Advanced mode.** Without it, the Interrupts page is read-only and shows "Turn on Advanced to change interrupt settings".
   - Storage controllers (PCI class `0x01xx`) are **Critical**, with a recovery text.
   - Every other device class is **Advanced**.
   - Every MSI tweak needs a reboot.
5. **Interrupt affinity (`AssignmentSetOverride`) and `MessageNumberLimit` are out of scope** (deferred). Phase 3 covers MSI on/off and `DevicePriority` only.
6. **Plan management is direct, with guardrails:**
   - The active plan can't be deleted, and nor can the three built-in plans (Balanced `381b4222-…`, High performance `8c5e7fda-…`, Power saver `a1841308-…`).
   - Every delete is confirmed.
   - "Create ApexRig High Performance plan" duplicates Ultimate Performance (`e9a42b02-d5df-448d-aa00-03f14749eb61`), falling back to High performance. It names the copy "ApexRig High Performance" and does not activate it automatically. The user activates it with the plan's Activate button, which makes reverting simply "activate another plan".
7. **The `powercfg.setting` catalog primitive** (main spec §7.3) is added with `scheme: active`. Three catalog tweaks use it in Task 11.

---

## Global Constraints

- Everything from Phases 1–2 still applies: the elevated app, typed actions only, the journal is written ahead, the restore-point gate, dark-only glass styling, `Motion` for animation, and no telemetry.
- Dynamic tweaks **must not** appear on the Tweaks page, in presets, in Dashboard counts or in Windows Defaults. They must not be counted toward the catalog size test either.
- **Device instance ids** used to build registry paths must match `^[A-Za-z0-9_&.\-\\{}#]+$` and must not contain `..`. Devices that fail are listed as read-only, labelled "Unsupported device id".
- MSI registry paths (relative to HKLM):
  - `SYSTEM\CurrentControlSet\Enum\<instance id>\Device Parameters\Interrupt Management\MessageSignaledInterruptProperties` → value `MSISupported` (DWORD 1/0)
  - `…\Interrupt Management\Affinity Policy` → value `DevicePriority` (DWORD: 0 Undefined, 1 Low, 2 Normal, 3 High)
  - `windowsDefault` = `absent`. This is safe because dynamic tweaks are never reset to defaults (Decision 1, Global Constraints).
- **Power setting values** are `uint` indexes as powrprof stores them. Percent settings range 0–100. Times are stored in seconds, and 0 means "never".
- **Built-in plan GUIDs:**

  | Plan | GUID |
  |---|---|
  | Balanced | `381b4222-f694-41f0-9685-ff5bb260df2e` |
  | High performance | `8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c` |
  | Power saver | `a1841308-3541-4fab-bc81-f71556f20b4a` |
  | Ultimate Performance (template) | `e9a42b02-d5df-448d-aa00-03f14749eb61` |

- **Laptop warnings:** any power change on DC (battery) values, the ApexRig plan on a laptop, and processor min state above 50% on battery all show `power.isLaptop` warnings.

## Review Focus

1. **A device with an MSI change is removed or replaced.** Its revert is Skipped, not blocking, and the user sees why and what to do. Pinned in Task 9.
2. **Device instance ids with unusual characters** (`&`, `\`, `{}`, `#`), or hostile ones (`..`, `"`, newline). Paths are built only from validated ids, and invalid ids get no tweaks. Pinned in Task 9.
3. **Windows Defaults and presets never touch dynamic tweaks**, even when a power or MSI value differs from its default. Pinned in Task 1.
4. **Deleting the active plan or a built-in plan, or renaming a plan to empty or 200+ characters.** Each is refused with a clear message. Pinned in Task 6.
5. **A power plan deleted outside ApexRig** while ApexRig has requested edits for it. The edit tweaks disappear on refresh, and Pending entries for them become Skipped. Pinned in Task 5.

---

## File Structure (new or changed)

```
catalog/power-settings.yaml            Curated power settings (GUIDs, kind, explanation, recommended ApexRig value)
catalog/msi-reference.yaml             Device-class reference: benefit, usual default, risk, notes
catalog/power.yaml                     3 catalog tweaks using powercfg.setting (Task 11)
src/ApexRig.Core/
  Catalog/Actions.cs, CatalogLoader.cs, CatalogValidator.cs      (changed) PowerSettingAction + YAML primitive
  Platform/PowerAccess.cs              IPowerAccess, PowerScheme, PowerSettingInfo
  Platform/Devices.cs                  IDeviceInventory, PciDevice
  Engine/ActionHandlers.cs, Snapshots.cs, BatchExecutor.cs        (changed) power handling, PowerSnapshot, catalog match
  Dynamic/IDynamicTweakSource.cs, PowerSettingsReference.cs, PowerTweakSource.cs,
          MsiReference.cs, MsiTweakSource.cs
src/ApexRig.Windows/
  PowerAccess.cs, Native/PowrProf.cs
  DeviceInventory.cs, Native/SetupApi.cs
src/ApexRig.App/
  Services/CatalogState.cs             (changed) BaseCatalog + Catalog (merged)
  Power/PowerViewModel.cs, Pages/PowerPage.xaml(.cs)
  Interrupts/InterruptsViewModel.cs, Pages/InterruptsPage.xaml(.cs)
  Shell/ShellNavigation.cs             (changed) + Power, Interrupts
tests/ApexRig.TestFakes/FakePower.cs, FakeDevices.cs
tests/ApexRig.Core.Tests/Dynamic/*, Engine/PowerActionTests.cs
tests/ApexRig.App.Tests/Power/*, Interrupts/*, Services/CatalogStateTests.cs
tests/ApexRig.Catalog.Tests/PowerReferenceTests.cs, MsiReferenceTests.cs
tests/ApexRig.Integration/PowerAccessTests.cs, DeviceInventoryTests.cs
```

---

### Task 0: Branch

- [ ] **Step 1:** `git checkout -b phase3-power-msi` from `main`.
- [ ] **Step 2:** Run `dotnet test --solution ApexRig.sln` → expect 0 failed (baseline).

---

### Task 1: Dynamic tweak sources in CatalogState

**Files:**
- Create: `src/ApexRig.Core/Dynamic/IDynamicTweakSource.cs`
- Modify: `src/ApexRig.App/Services/CatalogState.cs`, `Tweaks/TweaksViewModel.cs`, `Presets/PresetsViewModel.cs`, `Pages/DashboardViewModel.cs`, `Hosting.cs`
- Test: `tests/ApexRig.App.Tests/Services/CatalogStateTests.cs`

**Interfaces:**

```csharp
// Core.Dynamic
public interface IDynamicTweakSource
{
    /// <summary>Called on every refresh; must be fast and must not throw for one bad item (skip it).</summary>
    IReadOnlyList<TweakDefinition> Generate();
}
// App (changed)
public sealed class CatalogState
{
    CatalogState(TweakCatalog baseCatalog, Func<StateDetector> detector, IJournal journal, IEnumerable<IDynamicTweakSource> sources);
    TweakCatalog BaseCatalog { get; }     // static, shipped catalog only
    TweakCatalog Catalog { get; }         // base + all dynamic tweaks, rebuilt on Refresh (dynamic ids that clash with base are dropped)
    // existing: Status (covers Catalog), Journal, Refreshed, Refresh(), RefreshAsync(), CreatePlanner() (uses Catalog)
}
```

- `TweaksViewModel`, `PresetsViewModel` (progress and staging), `DashboardViewModel` counts and `WindowsDefaults.Build` callers switch to `BaseCatalog`.
- The existing `TestWorld` passes no sources.

- [ ] **Step 1: Write failing tests:**
  - `Catalog_includes_dynamic_tweaks_after_refresh`
  - `BaseCatalog_excludes_dynamic`
  - `Dynamic_id_clashing_with_base_is_dropped`
  - `Source_throwing_is_isolated_and_other_sources_still_contribute`
  - `Tweaks_page_never_shows_dynamic_tweaks`
  - `WindowsDefaults_from_page_ignores_dynamic_tweaks_off_default` **(Review Focus 3)**: a dynamic tweak whose registry value differs from its default is not in the reset set built by `PresetsViewModel.ResetToDefaultsCommand`.
  - `Preset_progress_ignores_dynamic`
- [ ] **Step 2:** Run `dotnet test --project tests/ApexRig.App.Tests --filter-class "*CatalogStateTests"` → expect FAIL.
- [ ] **Step 3:** Implement. Hosting registers `IEnumerable<IDynamicTweakSource>`, which is empty until Tasks 5 and 9.
- [ ] **Step 4:** Run `dotnet test --solution ApexRig.sln` → expect 0 failed.
- [ ] **Step 5:** Commit `feat: dynamic tweak sources merged into catalog state`.

---

### Task 2: PowerSettingAction in the engine and catalog

**Files:**
- Modify: `src/ApexRig.Core/Catalog/{Actions.cs,CatalogLoader.cs,CatalogValidator.cs}`, `Engine/{ActionHandlers.cs,Snapshots.cs,BatchExecutor.cs}`
- Create: `src/ApexRig.Core/Platform/PowerAccess.cs`, `tests/ApexRig.TestFakes/FakePower.cs`
- Test: `tests/ApexRig.Core.Tests/Engine/PowerActionTests.cs`, extend `Catalog/CatalogLoaderTests.cs`

**Interfaces:**

```csharp
// Core.Catalog
/// <param name="Scheme">null = the active scheme at the time of apply/detect.</param>
public sealed record PowerSettingAction(Guid? Scheme, Guid Subgroup, Guid Setting, uint Ac, uint Dc, uint DefaultAc, uint DefaultDc) : TweakAction;
// Core.Platform
public sealed record PowerScheme(Guid Id, string Name, bool IsActive);
public sealed record PowerValueRange(uint Min, uint Max, uint Increment, string Unit, IReadOnlyList<string> PossibleValues);
public interface IPowerAccess
{
    IReadOnlyList<PowerScheme> Schemes();
    Guid ActiveScheme();
    (uint Ac, uint Dc)? Read(Guid scheme, Guid subgroup, Guid setting);   // null = scheme or setting missing
    void Write(Guid scheme, Guid subgroup, Guid setting, uint ac, uint dc);   // also re-applies if scheme is active
    PowerValueRange? Range(Guid subgroup, Guid setting);
    bool? IsHidden(Guid subgroup, Guid setting);
    void SetHidden(Guid subgroup, Guid setting, bool hidden);
    Guid Duplicate(Guid source, string newName);
    void Rename(Guid scheme, string name);
    void Delete(Guid scheme);
    void Activate(Guid scheme);
}
// Core.Engine
public sealed record PowerSnapshot(Guid Scheme, Guid Subgroup, Guid Setting, uint Ac, uint Dc) : ActionSnapshot;   // [JsonDerivedType "power"]
```

**Behavior:**
- `ActionDispatcher` gains an `IPowerAccess` constructor parameter (all callers and `TestWorld` updated).
- A null `Scheme` resolves to `ActiveScheme()` at **capture/apply** time. The snapshot records the concrete GUID, so revert hits the plan that was changed even if the active plan changes later.
- Detect returns `TargetMissing` when `Read` returns null.
- **YAML:**

  ```yaml
  powercfg.setting:
    scheme: active    # or a GUID
    subgroup: <guid>
    setting: <guid>
    ac: 0
    dc: 0
    default: { ac: 1, dc: 1 }
  ```

- **Validator:** `default-differs` applies when both AC and DC equal the defaults.
- **Executor `SnapshotMatchesCatalog`:** `(PowerSettingAction a, PowerSnapshot s)` matches on Subgroup and Setting, and on Scheme when `a.Scheme` is non-null.

- [ ] **Step 1: Write failing tests:**
  - `Detect_applied_when_ac_and_dc_match`
  - `Null_scheme_resolves_to_active_at_capture`
  - `Restore_writes_snapshot_scheme_even_after_active_changes`
  - `Missing_setting_is_TargetMissing`
  - `ApplyDefault_writes_defaults`
  - `Snapshot_json_roundtrip`
  - `Executor_rejects_power_snapshot_for_other_setting` (I3 parity)
  - `Loader_parses_powercfg_setting_active_and_guid`
  - `Validator_rejects_noop_power_action`
- [ ] **Step 2:** Run `dotnet test --project tests/ApexRig.Core.Tests --filter-class "*PowerActionTests"` → expect FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run `dotnet test --solution ApexRig.sln` → expect 0 failed.
- [ ] **Step 5:** Commit `feat(core): power setting action and powercfg.setting primitive`.

---

### Task 3: Windows PowerAccess (powrprof)

**Files:** Create `src/ApexRig.Windows/{PowerAccess.cs,Native/PowrProf.cs}`. Test: `tests/ApexRig.Integration/PowerAccessTests.cs`

**P/Invoke** (`powrprof.dll`, `LibraryImport`):
- `PowerEnumerate` (ACCESS_SCHEME = 16)
- `PowerReadFriendlyName` / `PowerWriteFriendlyName`
- `PowerGetActiveScheme` (free with `LocalFree`) / `PowerSetActiveScheme`
- `PowerReadACValueIndex` / `PowerReadDCValueIndex` / `PowerWriteACValueIndex` / `PowerWriteDCValueIndex`
- `PowerReadValueMin` / `Max` / `Increment` / `UnitsSpecifier`
- `PowerReadPossibleFriendlyName`
- `PowerReadSettingAttributes` / `PowerWriteSettingAttributes` (ATTRIBUTE_HIDE = 1)
- `PowerDuplicateScheme` / `PowerDeleteScheme`

After writing a value on the active scheme, call `PowerSetActiveScheme(active)` to apply it. A non-zero return becomes `Win32Exception`, and ERROR_FILE_NOT_FOUND on read becomes `null`.

- [ ] **Step 1: Write integration tests:**
  - `Schemes_include_balanced_and_exactly_one_active` (`Gate.Vm`)
  - `Read_min_processor_state_on_active_is_0_to_100` (`Gate.Vm`)
  - `Range_of_min_processor_state_is_percent` (`Gate.Vm`)
  - `Duplicate_write_read_delete_roundtrip`: `Gate.VmAdmin`; duplicate Balanced, write and read a value, rename, delete, all inside try/finally.
  - `Missing_setting_reads_null` (`Gate.Vm`)
- [ ] **Step 2:** Run `$env:APEXRIG_VM=1; dotnet test --project tests/ApexRig.Integration --filter-class "*PowerAccessTests"` → expect FAIL (compile).
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run the same command → expect the non-admin tests to PASS and the admin test to be skipped on a dev box.
- [ ] **Step 5:** Commit `feat(windows): power plan access via powrprof`.

---

### Task 4: Curated power settings reference

**Files:**
- Create: `catalog/power-settings.yaml` (embedded as `reference/power-settings.yaml`), `src/ApexRig.Core/Dynamic/PowerSettingsReference.cs`
- Test: `tests/ApexRig.Catalog.Tests/PowerReferenceTests.cs`, `tests/ApexRig.Core.Tests/Dynamic/PowerSettingsReferenceTests.cs`

**Model:**

```csharp
public enum PowerValueKind { Percent, Seconds, Choice }
public sealed record PowerSettingRef(string Key, string Title, Guid Subgroup, Guid Setting, PowerValueKind Kind,
    string Description, string Implications, IReadOnlyList<BreakItem> Breaks, Tier Tier,
    IReadOnlyList<(uint Value, string Label)> Choices, uint? ApexRecommendedAc, uint? ApexRecommendedDc, bool HiddenByDefault);
public static class PowerSettingsReference { IReadOnlyList<PowerSettingRef> LoadEmbedded(); }
```

**Entries.** Each has `key`, the GUIDs, `kind`, description, implications, breaks, tier, choices where Choice, and the recommended values:

| key | subgroup / setting | kind | ApexRig AC / DC |
|---|---|---|---|
| `cpu-min-state` | `54533251-82be-4824-96c1-47b60b740d00` / `893dee8e-2bef-41e0-89c6-b55d0929964c` | Percent | 100 / 5 |
| `cpu-max-state` | same subgroup / `bc5038f7-23e0-4960-96da-33abaf5935ec` | Percent | 100 / 100 |
| `cpu-boost-mode` | same / `be337238-0d82-4146-a960-4f3749d470c7` | Choice (0 Disabled, 1 Enabled, 2 Aggressive, 3 Efficient Enabled, 4 Efficient Aggressive), hidden | 2 / 1 |
| `core-parking-min` | same / `0cc5b647-c1df-4637-891a-dec35c318583` | Percent, hidden | 100 / 10 |
| `energy-perf-pref` | same / `36687f9e-e3a5-4dbf-b1dc-15eb381c6863` | Percent, hidden | 0 / 50 |
| `usb-selective-suspend` | `2a737441-1930-4402-8d77-b2bebba308a3` / `48e6b7a6-50f5-4782-a5d4-53bb8f07e226` | Choice (0 Disabled, 1 Enabled) | 0 / 1 |
| `pcie-aspm` | `501a4d13-42af-4429-9fd1-a8218c268e20` / `ee12f906-d277-404b-b6da-e5fa1a576df5` | Choice (0 Off, 1 Moderate, 2 Maximum) | 0 / 1 |
| `disk-idle` | `0012ee47-9041-4b5d-9b77-535fba8b1442` / `6738e2c4-e8a5-4a42-b16a-e040e769756e` | Seconds | 0 / 600 |
| `sleep-after` | `238c9fa8-0aad-41ed-83f4-97be242c8f20` / `29f6c1db-86da-48c5-9fdb-f2b67b1f44da` | Seconds | — / — (shown, no recommendation) |
| `display-off` | `7516b95f-f776-4464-8c53-06167f40cc99` / `3c0bc021-c8a8-4e07-a973-6b14cbcb2b7e` | Seconds | — / — |

- **Tiers:** the CPU and core-parking entries are **Advanced**; everything else is **Safe**.
- **Wording:** descriptions must be honest. Core parking says its effect on modern Windows schedulers is disputed. Boost "Aggressive" says it means more heat and fan noise.

- [ ] **Step 1: Write failing tests:**
  - `Reference_loads_ten_settings_with_unique_keys`
  - `Every_entry_has_description_and_implications`
  - `Choice_entries_have_choices_and_others_dont`
  - `Recommended_values_within_kind_range` (Percent ≤ 100)
  - `Unknown_yaml_key_rejected_with_line`
- [ ] **Step 2:** Run `dotnet test --project tests/ApexRig.Catalog.Tests --filter-class "*PowerReferenceTests"` → expect FAIL.
- [ ] **Step 3:** Implement, using the hand-mapped YamlDotNet pattern.
- [ ] **Step 4:** Run → expect PASS.
- [ ] **Step 5:** Commit `content(power): curated power settings reference`.

---

### Task 5: PowerTweakSource (dynamic)

**Files:** Create `src/ApexRig.Core/Dynamic/PowerTweakSource.cs`. Test: `tests/ApexRig.Core.Tests/Dynamic/PowerTweakSourceTests.cs`

**Interfaces:**

```csharp
public sealed class PowerTweakSource(IPowerAccess power, IReadOnlyList<PowerSettingRef> reference, ILiveConditions conditions) : IDynamicTweakSource
{
    static string IdFor(Guid scheme, string key);              // "power." + first 8 hex of scheme + "." + key
    void Request(Guid scheme, string key, uint ac, uint dc);   // remembers the target; replaces any earlier request
    void RequestRecommended(Guid scheme);                      // requests ApexRecommended values for every ref that has them
    void Forget(Guid scheme, string key);
    IReadOnlyList<TweakDefinition> Generate();                 // one tweak per remembered request whose scheme still exists
}
```

**Generated tweak:**
- `Category` "Power plan settings"; `Title` "<plan name>: <ref title> → <value text>"; tier from the reference; `Restart` None.
- `Warnings`: `power.isLaptop`, with the message "You're on a laptop: this changes battery behaviour." when DC differs from the current value.
- `Actions` = one `PowerSettingAction(scheme, sub, setting, ac, dc, defaultAc, defaultDc)`. The defaults are the values read at request time; ApexRig doesn't know Windows' per-plan factory defaults, and these tweaks are excluded from Windows Defaults anyway.
- `AppliesTo` `MinBuild` 26100.

**Request validation:**
- Percent > 100 throws `ArgumentOutOfRangeException`.
- A Choice value outside the choices throws.
- An unknown key throws.

- [ ] **Step 1: Write failing tests:**
  - `Request_generates_tweak_with_action_targeting_scheme`
  - `Request_again_replaces_previous_value`
  - `Deleted_scheme_drops_its_tweaks` **(Review Focus 5)**
  - `Revert_of_vanished_power_tweak_is_skipped_not_blocking` **(Review Focus 5)**: a Revert for a `power.` id no longer generated plans as Skipped. A Pending *Apply* for a vanished id is removed by `PowerViewModel` on refresh; that's tested in Task 6 as `Vanished_plan_requests_are_removed_from_pending`.
  - `Laptop_warning_when_dc_changes`
  - `Invalid_percent_or_choice_rejected`
  - `RequestRecommended_creates_entries_only_for_refs_with_recommendations`
  - `Generated_tweaks_pass_CatalogValidator`
- [ ] **Step 2:** Run `--filter-class "*PowerTweakSourceTests"` → expect FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run → expect PASS.
- [ ] **Step 5:** Commit `feat(core): power settings as dynamic tweaks`.

---

### Task 6: Power page

**Files:**
- Create: `src/ApexRig.App/Power/PowerViewModel.cs`, `Pages/PowerPage.xaml(.cs)`
- Modify: `Shell/ShellNavigation.cs` (Power after Impact, icon `Battery1024`, before History), `Pages/PageRegistrations.cs`
- Test: `tests/ApexRig.App.Tests/Power/PowerViewModelTests.cs`, update `ShellLayoutTests.Nav_order_matches_spec`

**Interfaces:**

```csharp
public sealed partial class PowerViewModel : ObservableObject
{
    PowerViewModel(CatalogState state, IPowerAccess power, PowerTweakSource source, ChangeSet pending,
                   IFileDialogs dialogs /* Confirm + PromptText */, ILiveConditions conditions);
    ObservableCollection<PlanCard> Plans;          // name, IsActive, IsBuiltIn, CanDelete
    PlanCard? SelectedPlan { get; set; }           // defaults to the active plan
    IReadOnlyList<PowerSettingRow> Settings;       // for SelectedPlan: ref + current AC/DC text + editable target + "Pending" flag
    IAsyncRelayCommand<PlanCard> ActivateCommand, DuplicateCommand, RenameCommand, DeleteCommand;
    IAsyncRelayCommand CreateApexPlanCommand;      // duplicate Ultimate (fallback High perf) → "ApexRig High Performance" → select it
    IRelayCommand StageRecommendedCommand;         // source.RequestRecommended(selected) → refresh → stage Apply for each into pending
    IRelayCommand<PowerSettingRow> StageEditCommand;   // source.Request(selected, row.Key, row.TargetAc, row.TargetDc) → refresh → stage
    bool IsLaptop; string? Warning;
}
```

**Rules:**
- Delete is refused (with a Warning message) for the active plan and for built-in GUIDs.
- Rename is refused when the name is empty or longer than 100 characters.
- Every delete is confirmed.
- After any plan change, `CatalogState.Refresh()`.
- On refresh, Pending entries whose id starts with `power.` and is no longer in `Catalog` are removed from Pending.
- "Show in Windows Power Options" (`IPowerAccess.SetHidden(false)`) for hidden refs is a direct action with confirmation, not a tweak *(Decision: attributes are a UI visibility flag, reversible from the same button)*.

**XAML:**
- A plan card row: glass cards with an Active pill, Activate/Duplicate/Rename/Delete and the Create ApexRig plan button.
- A settings list for the selected plan: rows with title, Advanced pill where relevant, current AC/DC, an editor (Slider for Percent, ComboBox for Choice, NumberBox in minutes for Seconds) for AC and DC, and a "Stage change" button.
- A laptop banner when `IsLaptop`.
- "Apply recommended values" stages the ApexRig set.

- [ ] **Step 1: Write failing tests** (with fakes):
  - `Plans_listed_with_active_selected_by_default`
  - `Delete_active_or_builtin_refused_with_warning` **(Review Focus 4)**
  - `Delete_requires_confirmation`
  - `Rename_rejects_empty_and_overlong` **(Review Focus 4)**
  - `CreateApexPlan_duplicates_ultimate_or_falls_back_to_high_performance`
  - `StageEdit_adds_power_tweak_to_pending`
  - `StageRecommended_stages_all_recommended`
  - `Vanished_plan_requests_are_removed_from_pending` **(Review Focus 5)**
  - `Laptop_shows_banner`
  - update `Nav_order_matches_spec` to `[Dashboard, Tweaks, Presets, Impact, Power, History & Restore]`. Task 10 inserts Interrupts after Power.
- [ ] **Step 2:** Run `dotnet test --project tests/ApexRig.App.Tests --filter-class "*PowerViewModelTests"` → expect FAIL.
- [ ] **Step 3:** Implement. Register `PowerTweakSource` as an `IDynamicTweakSource`.
- [ ] **Step 4:** Run → expect PASS. Then run `pwsh -NoProfile -File tools/Capture-Screens.ps1 -Pages Power -OutDir $env:TEMP\apexrig-p3` → expect glass plan cards and the settings list on visual check.
- [ ] **Step 5:** Commit `feat(app): power page`.

---

### Task 7: Device inventory (SetupAPI)

**Files:**
- Create: `src/ApexRig.Core/Platform/Devices.cs`, `src/ApexRig.Windows/{DeviceInventory.cs,Native/SetupApi.cs}`, `tests/ApexRig.TestFakes/FakeDevices.cs`
- Test: `tests/ApexRig.Integration/DeviceInventoryTests.cs`

**Interfaces:**

```csharp
[Flags] public enum InterruptSupport { None = 0, LineBased = 1, Msi = 2, MsiX = 4 }
public sealed record PciDevice(string InstanceId, string Name, Guid ClassGuid, int? PciClassCode /* 0xCCSS from PCI\CC_xxxx */,
    InterruptSupport Support, int? MaxMessages, string? LocationInfo);
public interface IDeviceInventory { IReadOnlyList<PciDevice> PresentPciDevices(); }
```

**Implementation:**
- `SetupDiGetClassDevsW(null, "PCI", 0, DIGCF_PRESENT | DIGCF_ALLCLASSES)`, then enumerate.
- Read `SetupDiGetDeviceInstanceIdW`, `SPDRP_FRIENDLYNAME` (falling back to `SPDRP_DEVICEDESC`), `SPDRP_CLASSGUID` and `SPDRP_LOCATION_INFORMATION`.
- The PCI class code comes from `SPDRP_COMPATIBLEIDS`, matching `PCI\CC_([0-9A-F]{4})`.
- `SetupDiGetDevicePropertyW` reads `DEVPKEY_PciDevice_InterruptSupport` {3ab22e31-8264-4b4e-9af5-a8d2d8e33e62} pid 14 and `DEVPKEY_PciDevice_InterruptMessageMaximum` pid 15. Both are optional; a missing value becomes `None`/null.
- One device failing never fails the list.

- [ ] **Step 1: Write integration tests** (`Gate.Vm`; read-only):
  - `Lists_present_pci_devices_with_names`
  - `Instance_ids_start_with_PCI`
  - `At_least_one_device_reports_msi_support`
- [ ] **Step 2:** Run `$env:APEXRIG_VM=1; dotnet test --project tests/ApexRig.Integration --filter-class "*DeviceInventoryTests"` → expect FAIL (compile).
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run the same command → expect PASS on this machine (no admin needed).
- [ ] **Step 5:** Commit `feat(windows): PCI device inventory via SetupAPI`.

---

### Task 8: MSI reference database

**Files:**
- Create: `catalog/msi-reference.yaml` (embedded `reference/msi-reference.yaml`), `src/ApexRig.Core/Dynamic/MsiReference.cs`
- Test: `tests/ApexRig.Catalog.Tests/MsiReferenceTests.cs`

**Model:**

```csharp
public enum MsiBenefit { High, Medium, Low, Unknown }
public sealed record MsiClassRef(string Key, string Title, int? PciBaseClass /* high byte */, int? PciSubClass, MsiBenefit Benefit,
    string UsualDefault, Tier Tier, string Notes, string? Recovery);
public static class MsiReference { IReadOnlyList<MsiClassRef> LoadEmbedded(); MsiClassRef Classify(PciDevice d); }   // most specific match wins; fallback "other"
```

**Entries:**

| key | match | benefit | tier | notes |
|---|---|---|---|---|
| `gpu` | base 0x03 | High | Advanced | Modern NVIDIA/AMD/Intel drivers already enable MSI; re-installing the driver can reset it. |
| `nvme` | 0x01/0x08 | Low | **Critical** | Almost always MSI-X by default. Forcing changes can stop Windows booting. |
| `ahci` | 0x01/0x06 | Low | **Critical** | Some older AHCI controllers fail with MSI (INACCESSIBLE_BOOT_DEVICE). |
| `storage-other` | base 0x01 | Low | **Critical** | Same boot risk. |
| `network` | base 0x02 | Medium | Advanced | Usually MSI-X already; can reduce latency on older NICs. |
| `usb-xhci` | 0x0C/0x03 | Medium | Advanced | Usually MSI by default. Mice and keyboards depend on it. |
| `audio` | 0x04/0x03 | Medium | Advanced | Can fix crackle on some systems; some onboard audio stops working with MSI. |
| `other` | — | Unknown | Advanced | Generic. |

Every Critical entry has `recovery`: "If Windows won't start: start in Safe Mode (Shift + Restart → Troubleshoot → Startup Settings), open ApexRig → History & Restore and revert, or use the restore point created before the change."

- [ ] **Step 1: Write failing tests:**
  - `Storage_classes_are_critical_with_recovery`
  - `Classify_picks_most_specific` (an NVMe device gives `nvme`, not `storage-other`)
  - `Unknown_class_falls_back_to_other`
  - `All_entries_have_notes`
- [ ] **Step 2:** Run `dotnet test --project tests/ApexRig.Catalog.Tests --filter-class "*MsiReferenceTests"` → expect FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run → expect PASS.
- [ ] **Step 5:** Commit `content(msi): device class reference`.

---

### Task 9: MsiTweakSource (dynamic)

**Files:** Create `src/ApexRig.Core/Dynamic/MsiTweakSource.cs`. Test: `tests/ApexRig.Core.Tests/Dynamic/MsiTweakSourceTests.cs`

**Interfaces:**

```csharp
public enum MsiMode { On, Off }
public enum InterruptPriority : uint { Undefined = 0, Low = 1, Normal = 2, High = 3 }
public sealed class MsiTweakSource(IDeviceInventory devices, IReadOnlyList<MsiClassRef> reference) : IDynamicTweakSource
{
    static bool IsSafeInstanceId(string id);                 // regex in Global Constraints, and no ".."
    static string DeviceKey(string instanceId);              // first 10 hex of SHA-256(upper(id))
    void RequestMode(string instanceId, MsiMode mode);
    void RequestPriority(string instanceId, InterruptPriority p);
    IReadOnlyList<TweakDefinition> Generate();               // only for requested, present, safe-id devices
}
```

**Generated tweaks:**
- **Mode:** id `msi.<key>.mode`; title "<device name>: MSI <on|off>"; `Category` "Interrupts (MSI)"; tier and recovery from `MsiReference.Classify`; `Restart` Reboot.
  - Action: `RegistrySetAction(Machine, "SYSTEM\CurrentControlSet\Enum\<id>\Device Parameters\Interrupt Management\MessageSignaledInterruptProperties", "MSISupported", DWord 1|0, default absent)`.
  - Breaks:
    - "Device may stop working until reverted" (all classes)
    - "Windows may not start" (Critical classes)
- **Priority:** id `msi.<key>.priority`; action on `…\Interrupt Management\Affinity Policy`, value `DevicePriority`.
- Description and implications are built from the reference notes.

- [ ] **Step 1: Write failing tests:**
  - `RequestMode_generates_registry_action_under_enum_key`
  - `Storage_device_tweak_is_critical_with_recovery`
  - `Priority_tweak_targets_affinity_policy`
  - `Unsafe_instance_ids_get_no_tweaks` (`..`, `"`, newline, `/`) **(Review Focus 2)**
  - `Real_world_ids_are_safe`: `PCI\VEN_10DE&DEV_2684&SUBSYS_16F110DE&REV_A1\4&2B2D3D51&0&0008` **(Review Focus 2)**
  - `Removed_device_drops_tweak_and_revert_is_skipped` **(Review Focus 1)**: plan a Revert for a vanished `msi.` id gives Skipped, not Blocking.
  - `Generated_tweaks_pass_CatalogValidator`
  - `Executor_I3_check_accepts_matching_and_rejects_other_device`
- [ ] **Step 2:** Run `--filter-class "*MsiTweakSourceTests"` → expect FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run → expect PASS.
- [ ] **Step 5:** Commit `feat(core): MSI interrupt settings as dynamic tweaks`.

---

### Task 10: Interrupts page

**Files:**
- Create: `src/ApexRig.App/Interrupts/InterruptsViewModel.cs`, `Pages/InterruptsPage.xaml(.cs)`
- Modify: `Shell/ShellNavigation.cs` (Interrupts after Power, icon `DeveloperBoard24`), registrations
- Test: `tests/ApexRig.App.Tests/Interrupts/InterruptsViewModelTests.cs`, `ShellLayoutTests`

**Interfaces:**

```csharp
public sealed record DeviceRow(PciDevice Device, MsiClassRef Class, string ConfiguredMsi /* "On", "Off", "Driver default" */,
    InterruptPriority Priority, string SupportText /* "MSI-X, up to 16 messages" etc. */, bool IdSupported);
public sealed partial class InterruptsViewModel : ObservableObject
{
    InterruptsViewModel(CatalogState state, IDeviceInventory devices, IRegistryAccess registry, MsiTweakSource source,
                        ChangeSet pending, SettingsStore settings, IReadOnlyList<MsiClassRef> reference);
    ObservableCollection<DeviceRow> Devices;    // sorted: GPU, network, audio, USB, storage, other
    bool CanEdit;                               // = AdvancedMode
    IRelayCommand<DeviceRow> StageMsiOnCommand, StageMsiOffCommand;
    IRelayCommand<(DeviceRow, InterruptPriority)> StagePriorityCommand;
    IRelayCommand RefreshCommand;
}
```

- **ConfiguredMsi** is read from the registry value: absent gives "Driver default".
- **Staging** is disabled when `!CanEdit` or `!IdSupported`.
- **XAML:**
  - device cards: icon tile by class, name, location, support text, benefit pill, tier pill, the reference notes, configured MSI, and the priority ComboBox;
  - On/Off buttons that stage into Pending;
  - a read-only banner when `!CanEdit`;
  - a page header that explains MSI in two sentences and states "Changes need a restart. Storage controllers are marked Critical because a wrong setting can stop Windows from starting."

- [ ] **Step 1: Write failing tests:**
  - `Devices_sorted_by_class_group`
  - `Read_only_without_advanced_mode`
  - `Stage_on_adds_msi_tweak_to_pending`
  - `Unsupported_id_row_cannot_stage` **(Review Focus 2)**
  - `Configured_value_reads_driver_default_when_absent`
  - `Nav_order_matches_spec`: the final order `[Dashboard, Tweaks, Presets, Impact, Power, Interrupts, History & Restore]`, with footer `[Settings]`.
- [ ] **Step 2:** Run `--filter-class "*InterruptsViewModelTests"` → expect FAIL.
- [ ] **Step 3:** Implement. Register `MsiTweakSource` as an `IDynamicTweakSource` and `IDeviceInventory` → `DeviceInventory`.
- [ ] **Step 4:** Run → expect PASS. Then run `pwsh -NoProfile -File tools/Capture-Screens.ps1 -Pages Interrupts -OutDir $env:TEMP\apexrig-p3` → expect device cards from this PC on visual check.
- [ ] **Step 5:** Commit `feat(app): interrupts (MSI) page`.

---

### Task 11: Catalog tweaks using powercfg.setting

**Files:** Create `catalog/power.yaml`. Test: `tests/ApexRig.Catalog.Tests/CatalogContentTests.cs` (category prefix map gains `"Power" = "power"`).

**Entries** (all `scheme: active`, category "Power"):

| id | setting | value | default | tier |
|---|---|---|---|---|
| `power.usb-selective-suspend.disable` | USB selective suspend | 0 / 0 | 1 / 1 | Safe |
| `power.pcie-aspm.off` | PCIe link state | 0 / 0 | 1 / 2 | Advanced, laptop warning |
| `power.disk-idle.never` | disk idle | 0 / 0 | 1200 / 600 | Safe |

Static ids must not clash with dynamic `power.<plan8>.<key>` ids. Static ids use a word as the second segment, while dynamic ones use 8 hex characters. Add the test `Static_power_ids_never_look_like_dynamic` (second segment not `^[0-9a-f]{8}$`).

- [ ] **Step 1:** Write the YAML and the test.
- [ ] **Step 2:** Run `dotnet test --project tests/ApexRig.Catalog.Tests` → expect PASS (catalog 95 entries).
- [ ] **Step 3:** Commit `content(catalog): power tweaks on the active plan`.

---

### Task 12: Final verification

- [ ] **Step 1:** Run `dotnet build ApexRig.sln -c Release` → expect 0 warnings.
- [ ] **Step 2:** Run `dotnet test --solution ApexRig.sln` → expect 0 failed.
- [ ] **Step 3:** Run `$env:APEXRIG_VM=1; dotnet test --project tests/ApexRig.Integration` unelevated → expect the non-admin tests to pass.
- [ ] **Step 4:** Run `pwsh -NoProfile -File tools/Capture-Screens.ps1 -Pages Dashboard,Power,Interrupts,Tweaks -OutDir $env:TEMP\apexrig-p3final` → review on visual check.
- [ ] **Step 5: Manual** (user, elevated VM):
  1. Create the ApexRig plan, activate it, stage the recommended values, apply, reboot, and check Windows Power Options.
  2. Toggle MSI off on the GPU (Advanced), apply, reboot, and check that the setting reads back. Revert from History and reboot.
  3. Try to delete Balanced and the active plan: both are refused.
  4. Windows Defaults: no power or MSI items are listed.
