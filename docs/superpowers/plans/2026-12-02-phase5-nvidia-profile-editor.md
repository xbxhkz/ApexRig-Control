# Phase 5: NVIDIA Profile Editor Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** An NVIDIA page that opens on an Explore view of every driver profile setting, plus Curated and Games views, where every change is a journaled, revertible dynamic tweak.

**Architecture:** `ApexRig.Windows/Nvidia` calls `nvapi64.dll` through `nvapi_QueryInterface` (one DRS session per operation) behind `ApexRig.Core.Platform.INvidiaDrs`. A new `NvidiaSettingAction`/`NvidiaSnapshot` pair plugs into the existing engine, and `NvidiaTweakSource` turns requests into dynamic tweaks exactly like `PowerTweakSource`. Reference data: a curated YAML (~25 settings) and a name table converted from NVIDIA's NVAPI SDK header and Profile Inspector's `CustomSettingNames.xml` (both MIT).

**Tech Stack:** .NET 10, WPF + WPF-UI 4.3, CommunityToolkit.Mvvm, YamlDotNet, xunit.v3 + Shouldly.

**Spec:** `docs/superpowers/specs/2026-12-02-phase5-nvidia-profile-editor-design.md`

## Global Constraints

- Function ids (from the spike): Initialize `0x0150E828`, DRS_CreateSession `0x0694D52E`, DRS_LoadSettings `0x375DBD6B`, DRS_SaveSettings `0xFCBC7E14`, DRS_DestroySession `0xDAD9CFF8`, DRS_GetCurrentGlobalProfile `0x617BFF9F`, DRS_GetProfileInfo `0x61CD6FD6`, DRS_GetNumProfiles `0x1DAE4FBC`, DRS_EnumProfiles `0xBC371EE0`, DRS_FindProfileByName `0x7E4A9A0B`, DRS_EnumSettings `0xAE3039DA`, DRS_GetSetting `0x73BF8338`, DRS_SetSetting `0x577DD202`, DRS_DeleteProfileSetting `0xE4A26362`, DRS_EnumAvailableSettingIds `0xF020614A`, DRS_EnumAvailableSettingValues `0x2EC39F90`, DRS_GetSettingNameFromId `0xD61CBE6E`. Any id that resolves to null → `IsAvailable == false`.
- Struct layout: `NVDRS_SETTING` v1 = 12320 bytes, `NVDRS_PROFILE` v1 = 4116 bytes, version = size | (1 << 16); strings are `char[2048]` UTF-16.
- Only DWORD settings (type 0) are writable; string/binary are read-only everywhere.
- Every change goes through Pending → preview → (restore point if Critical) → journal → History revert. Revert restores "not set" by deleting the profile setting.
- Dynamic tweak id: `nvidia.<first 10 lowercase hex of SHA-256(UTF-8 upper-invariant profile name)>.<setting id as 8 lowercase hex>`; category "NVIDIA driver settings".
- Requests persist in `<data>\nvidia-requests.json` via `DynamicRequestFile` (validated on load).
- Explore is read-only unless Advanced mode. The NVIDIA nav item is hidden when `INvidiaDrs.IsAvailable` is false.
- Windows Defaults never includes NVIDIA actions.
- No network at build or run time; reference data is committed. Profile Inspector and NVAPI SDK data are attributed in `THIRD-PARTY-NOTICES.txt`.
- Commits: no `Co-Authored-By` trailer; author email is the GitHub noreply address.

## Review Focus

1. **A setting that wasn't set, then applied, then reverted** must end "not set" (deleted), not "set to the default value". Pinned in Task 2 (`Revert_of_previously_unset_setting_deletes_it`).
2. **A profile renamed/removed** (driver update, NVIDIA App) between staging and apply/revert → Skipped with a plain message, never Failed forever or written elsewhere. Pinned in Task 5.
3. **Hostile import files** (2 MB, 10 000 entries, unknown ids, string-type ids, value as string, unknown properties) → rejected or filtered with a count, nothing written directly. Pinned in Task 8.
4. **No NVIDIA GPU / old driver missing a function** → page hidden, no exception at startup, selftest reports SKIP. Pinned in Task 6.
5. **Profile names with odd characters** (non-ASCII, 2047 chars, quotes, `\`) → stable ids, safe titles, persisted and reloaded intact. Pinned in Task 5.

---

### Task 0: Reference data — NVAPI SDK ids and Profile Inspector names

**Files:**
- Create: `catalog/nvidia-setting-names.yaml`, `tools/Convert-NvidiaNames.ps1`, `src/ApexRig.Core/Nvidia/NvidiaSettingNames.cs`
- Modify: `src/ApexRig.Core/ApexRig.Core.csproj` (embed as `reference/nvidia-setting-names.yaml`, exclude from the tweak-catalog glob), `THIRD-PARTY-NOTICES.txt`
- Test: `tests/ApexRig.Catalog.Tests/NvidiaNamesTests.cs`

**Interfaces:**
- Produces: `public sealed record NvidiaSettingName(uint Id, string Name, IReadOnlyList<(uint Value, string Label)> Values, string Source /* "nvapi" | "profile-inspector" */)`; `public static class NvidiaSettingNames { IReadOnlyList<NvidiaSettingName> LoadEmbedded(); IReadOnlyList<NvidiaSettingName> LoadFromYaml(string file, string yaml); NvidiaSettingName? Find(uint id); }`.

- [ ] **Step 1:** Download, into a fresh empty folder under the scratchpad, `NvApiDriverSettings.h` from `github.com/NVIDIA/nvapi` and `CustomSettingNames.xml` from `github.com/Orbmu2k/nvidiaProfileInspector`, each at a commit hash recorded in the YAML header. Read both files in full. Confirm both repos' LICENSE is MIT.
- [ ] **Step 2:** Write `tools/Convert-NvidiaNames.ps1 -Header <h> -Xml <xml> -Out catalog/nvidia-setting-names.yaml` (parses `#define <NAME>_ID 0x…` + `<NAME>_STRING L"…"` and value enums from the header; `<CustomSetting><UserfriendlyName>/<HexSettingID>/<SettingValues>` from the XML; header wins on conflicts). Run it; commit the YAML (no downloaded files).
- [ ] **Step 3: Failing tests**: `Loads_at_least_300_names_with_unique_ids`; `Every_entry_has_name_and_source`; `Known_ids_resolve` (the header's `FRL_FPS_ID` → name contains "frame rate"; `PREFERRED_PSTATE_ID` has value labels); `Unknown_yaml_key_rejected_with_line`.
- [ ] **Step 4:** Implement the loader (hand-mapped YamlDotNet pattern, like `PowerSettingsReference`); embed; notices gain NVAPI SDK (MIT, NVIDIA Corporation) and NVIDIA Profile Inspector (MIT, Orbmu2k) lines.
- [ ] **Step 5:** `dotnet test --project tests/ApexRig.Catalog.Tests` → PASS. Commit `content(nvidia): setting name table from NVAPI SDK and Profile Inspector`.

---

### Task 1: Core interface and fake

**Files:**
- Create: `src/ApexRig.Core/Platform/NvidiaDrs.cs`, `tests/ApexRig.TestFakes/FakeNvidia.cs`
- Test: `tests/ApexRig.Core.Tests/Nvidia/FakeNvidiaTests.cs`

**Interfaces:**
- Produces:
  - `public enum NvidiaSettingType { Dword = 0, Binary = 1, String = 3 }` (driver values 2/3 both map to String).
  - `public enum NvidiaValueSource { Profile, Global, Default }` (driver `settingLocation` 0 current profile, 1 global, 2 base, 3 default → Profile/Global/Global/Default).
  - `public sealed record NvidiaProfile(string Name, bool IsPredefined, int AppCount, int SettingCount)`.
  - `public sealed record NvidiaSetting(uint Id, string? DriverName, NvidiaSettingType Type, uint? Value, uint? DefaultValue, bool IsSet, NvidiaValueSource Source)` — `Value`/`DefaultValue` null for non-DWORD.
  - `public sealed record NvidiaAvailableSetting(uint Id, string Name, IReadOnlyList<uint> ValidValues)`.
  - `public interface INvidiaDrs { bool IsAvailable { get; } string? UnavailableReason { get; } string GlobalProfileName(); IReadOnlyList<NvidiaProfile> Profiles(); IReadOnlyList<NvidiaSetting> Settings(string profile) /* only settings set on the profile */; IReadOnlyList<NvidiaAvailableSetting> AvailableSettings(); (uint? Value, bool IsSet)? Read(string profile, uint id) /* null = profile missing */; void Write(string profile, uint id, uint value); void Unset(string profile, uint id); }` — `Write`/`Unset` save; both throw `InvalidOperationException` for a missing profile.
  - `NoNvidia.Instance` (unavailable, reason "No NVIDIA GPU or driver").
  - `FakeNvidia` with `Dictionary<string, Dictionary<uint, uint>> Values` (profile → set settings), `Global = "Base Profile"`, `Available` list, `Calls`.
- [ ] Steps: failing tests for `FakeNvidia` semantics used later (`Read_unset_reports_not_set`, `Write_then_read`, `Unset_removes`, `Missing_profile_reads_null_and_write_throws`) → implement → PASS → commit `feat(core): NVIDIA DRS interface`.

---

### Task 2: Engine action and snapshot

**Files:**
- Modify: `src/ApexRig.Core/Catalog/Actions.cs`, `Engine/Snapshots.cs` (`[JsonDerivedType(typeof(NvidiaSnapshot), "nvidia")]`), `Engine/ActionHandlers.cs`, `Engine/BatchExecutor.cs` (`SnapshotMatchesCatalog`), `Engine/WindowsDefaults.cs`, `Catalog/CatalogValidator.cs` (no `default-differs` for this action)
- Test: `tests/ApexRig.Core.Tests/Engine/NvidiaActionTests.cs`

**Interfaces:**
- Produces: `public sealed record NvidiaSettingAction(string Profile, uint SettingId, uint Value) : TweakAction`; `public sealed record NvidiaSnapshot(string Profile, uint SettingId, uint? OriginalValue) : ActionSnapshot`; `ActionDispatcher(registry, services, tasks, power, INvidiaDrs nvidia)` (existing ctors pass `NoNvidia.Instance`).
- Dispatcher: Detect = Read null → TargetMissing, IsSet && Value == action.Value → Applied, else NotApplied; Capture → snapshot of `(value if set else null)`; Apply → Write; Restore → `OriginalValue is null ? Unset : Write`, profile missing → `TargetMissingException` (executor already maps to Skipped); ApplyDefault → Unset; IsAtDefault → null (never part of Windows Defaults).

- [ ] **Step 1: Failing tests:** `Detect_applied_when_set_to_value`; `Revert_of_previously_unset_setting_deletes_it` **(Review Focus 1)**; `Revert_of_previously_set_setting_restores_value`; `Revert_on_removed_profile_is_skipped_not_failed`; `Executor_rejects_snapshot_for_other_profile_or_setting`; `Windows_defaults_skip_nvidia`; `Snapshot_json_roundtrip`.
- [ ] **Step 2–4:** Run `--filter-class "*NvidiaActionTests"` → FAIL → implement → PASS (and full Core suite green).
- [ ] **Step 5:** Commit `feat(core): NVIDIA setting action`.

---

### Task 3: Windows implementation over nvapi64

**Files:**
- Create: `src/ApexRig.Windows/Nvidia/NvApi.cs` (function table + structs), `src/ApexRig.Windows/Nvidia/NvidiaDrs.cs`
- Modify: `src/ApexRig.Windows/ApexRig.Windows.csproj` (`AllowUnsafeBlocks`)
- Test: `tests/ApexRig.Integration/NvidiaDrsTests.cs`

**Interfaces:**
- Consumes: Task 1 `INvidiaDrs`.
- Produces: `public sealed class NvidiaDrs : INvidiaDrs` — loads `nvapi64.dll` with `NativeLibrary.TryLoad` (failure → unavailable), resolves every Global Constraints id once, `Initialize` once; each public method runs one session: Create → Load → work → (Save) → Destroy in `finally`. `Profiles()` uses EnumProfiles + GetProfileInfo; `Settings()` uses FindProfileByName + EnumSettings (buffer sized by the profile's `numOfSettings`, loop with startIndex until fewer returned); non-zero NvAPI status → `InvalidOperationException` with the status code, except "profile not found" (`-163`, NVAPI_PROFILE_NOT_FOUND) → null/missing semantics.

- [ ] **Step 1: Integration tests** (`Gate.Vm`, skipped when no NVIDIA): `Available_on_nvidia_pc`; `Global_profile_readable_with_name`; `Profiles_count_over_1000`; `Available_settings_at_least_100_named`; `Settings_of_global_profile_have_ids_and_types`; `Missing_profile_reads_null`. `Gate.VmAdmin`: `Write_unset_roundtrip_on_an_obscure_profile` — pick the first predefined profile with 0 apps that doesn't set `FRL_FPS_ID`; Write 60 to it, Read == (60, set), Unset, Read == not set; `finally` Unset.
- [ ] **Step 2–4:** `APEXRIG_VM=1 dotnet test --project tests/ApexRig.Integration --filter-class "*NvidiaDrsTests"` → FAIL (compile) → implement → non-admin tests PASS, admin test skipped.
- [ ] **Step 5:** Commit `feat(windows): NVIDIA DRS via nvapi64`.

---

### Task 4: Curated reference

**Files:**
- Create: `catalog/nvidia-settings.yaml`, `src/ApexRig.Core/Nvidia/NvidiaCurated.cs`
- Modify: csproj embed (`reference/nvidia-settings.yaml`, excluded from the tweak glob)
- Test: `tests/ApexRig.Catalog.Tests/NvidiaCuratedTests.cs`

**Interfaces:**
- Produces: `public sealed record NvidiaCuratedSetting(string Key, uint Id, string Title, string Description, string Implications, Evidence Evidence, Tier Tier, IReadOnlyList<(uint Value, string Label)> Values, uint? Recommended, string? Recovery)`; `NvidiaCurated.LoadEmbedded()`, `LoadFromYaml(file, yaml)`.
- Entries (ids from the NVAPI header in Task 0): low-latency mode, ultra low latency / max pre-rendered frames, power management mode, max frame rate, background max frame rate, vertical sync, G-SYNC (global), shader cache size, texture filtering quality, anisotropic sample optimization, trilinear optimization, negative LOD bias, threaded optimization, triple buffering, ambient occlusion, antialiasing mode/setting/FXAA, preferred refresh rate, CUDA sysmem fallback policy, OpenGL rendering GPU, DSR factors (read-only label), Vulkan/OpenGL present method, rBAR feature/size (**Critical**, recovery "Reset to driver default from History or delete the profile setting with ApexRig; if a game won't start, revert and restart it").
- [ ] **Step 1: Failing tests:** `Loads_20_to_30_settings_unique_keys_and_ids`; `Every_id_is_in_the_name_table` (Task 0); `Every_entry_has_description_implications_and_values`; `Critical_entries_have_recovery`; `Recommended_value_is_one_of_values`; `Unknown_key_rejected_with_line`.
- [ ] **Step 2–4:** fail → write YAML + loader → `dotnet test --project tests/ApexRig.Catalog.Tests` PASS.
- [ ] **Step 5:** Commit `content(nvidia): curated settings`.

---

### Task 5: NvidiaTweakSource

**Files:**
- Create: `src/ApexRig.Core/Dynamic/NvidiaTweakSource.cs`
- Test: `tests/ApexRig.Core.Tests/Dynamic/NvidiaTweakSourceTests.cs`

**Interfaces:**
- Consumes: Tasks 0, 1, 2, 4.
- Produces: `public sealed class NvidiaTweakSource(INvidiaDrs drs, IReadOnlyList<NvidiaCuratedSetting> curated, IReadOnlyList<NvidiaSettingName> names, DynamicRequestFile? store = null) : IDynamicTweakSource` with `static string IdFor(string profile, uint settingId)`, `void Request(string profile, uint settingId, uint value)` (throws `ArgumentException` for profile names longer than 2047 chars or settings that aren't DWORD; `InvalidOperationException` if the profile doesn't exist), `void RequestUnset(string profile, uint settingId)` (stored as a request with `Value = null`), `void Forget(string profile, uint settingId)`, `IReadOnlyList<TweakDefinition> Generate()`.
- This task also adds `public sealed record NvidiaUnsetAction(string Profile, uint SettingId) : TweakAction` to `Actions.cs` and the dispatcher/executor (Detect: profile missing → TargetMissing, not set → Applied, else NotApplied; Capture/Restore as `NvidiaSettingAction`; Apply → `Unset`; IsAtDefault → null; `SnapshotMatchesCatalog` matches profile + id). Unset requests generate a tweak with this action.
- Generated tweak: title `"<profile>: <name> → <label or 0x…>"` (unset: `→ driver default`); name from curated, then driver, then name table, else `Unknown setting 0x…`; tier from curated else Advanced; `Recovery` from curated; `Restart` None; description from curated or "A driver profile setting. ApexRig has no notes for it; change it only if you know what it does.", implications "Takes effect the next time the game (or app) starts."
- Same request rules as `PowerTweakSource` after the Phase 3 review: requests are kept once made; a request equal to the current state with no earlier request creates nothing; requests whose profile no longer exists generate nothing; persisted + re-validated on load.

- [ ] **Step 1: Failing tests:** `Request_generates_tweak_with_action`; `Ids_are_stable_and_case_insensitive_for_profile`; `Odd_profile_names_roundtrip_through_persistence` **(Review Focus 5:** `"Pokémon™ \"Quotes\" \\ back"`, a 2047-char name; 2048 rejected**)**; `Removed_profile_drops_tweak_and_revert_is_skipped` **(Review Focus 2)**; `Unset_request_generates_unset_action`; `Non_dword_setting_rejected`; `Persisted_hostile_entries_dropped`; `Generated_tweaks_pass_CatalogValidator`; `Names_fall_back_curated_driver_table_unknown`.
- [ ] **Step 2–4:** fail → implement → PASS (full Core suite green).
- [ ] **Step 5:** Commit `feat(core): NVIDIA settings as dynamic tweaks`.

---

### Task 6: Wiring, availability and selftest

**Files:**
- Modify: `src/ApexRig.App/Hosting.cs` (register `INvidiaDrs` → `NvidiaDrs`, `NvidiaTweakSource` with `DynamicRequestFile(<data>\nvidia-requests.json)` as an `IDynamicTweakSource`, pass `INvidiaDrs` into `ActionDispatcher`), `src/ApexRig.App/SelfTest.cs` + `App.xaml.cs` (new step `nvidia`: available → resolve `NvidiaTweakSource` and read the global profile name → PASS; unavailable → `SKIP nvidia: <reason>`)
- Test: `tests/ApexRig.App.Tests/SelfTestTests.cs` (add), `tests/ApexRig.App.Tests/Services/NvidiaAvailabilityTests.cs`

- [ ] **Step 1: Failing tests:** `Selftest_skips_nvidia_when_unavailable` **(Review Focus 4)**; `Selftest_passes_nvidia_when_available`; `Unavailable_driver_generates_no_tweaks_and_no_exception` (CatalogState with a source over `NoNvidia`).
- [ ] **Step 2–4:** fail → implement → PASS; `pwsh -File tools/Build-Release.ps1 -Version 0.5.0 -SkipTests` locally → selftest shows `PASS nvidia` on this PC.
- [ ] **Step 5:** Commit `feat(app): wire NVIDIA settings`.

---

### Task 7: NVIDIA view model — Explore and Curated

**Files:**
- Create: `src/ApexRig.App/Nvidia/NvidiaViewModel.cs`, `src/ApexRig.App/Nvidia/NvidiaSettingRow.cs`
- Test: `tests/ApexRig.App.Tests/Nvidia/NvidiaViewModelTests.cs`

**Interfaces:**
- Produces: `public sealed partial class NvidiaViewModel(CatalogState state, INvidiaDrs drs, NvidiaTweakSource source, ChangeSet pending, SettingsStore settings, IReadOnlyList<NvidiaCuratedSetting> curated, IReadOnlyList<NvidiaSettingName> names, IFileDialogs dialogs)` with `string SelectedProfile` (defaults to `drs.GlobalProfileName()`), `IReadOnlyList<NvidiaSettingRow> ExploreRows` (union of `AvailableSettings()` and `Settings(SelectedProfile)`, sorted by name), `string Search`, `bool ChangedOnly`, `IReadOnlyList<NvidiaSettingRow> CuratedRows` (global profile), `bool CanEdit` (= AdvancedMode), commands `StageValueCommand(NvidiaSettingRow)`, `StageResetCommand(NvidiaSettingRow)`. Row: `Id`, `IdHex`, `Name`, `NameSource`, `Type`, `CurrentText`, `DefaultText`, `IsChanged` (set and ≠ default), `SetByApexRig` (a journaled Applied tweak exists for it), `Options` (labels when known), `TargetValue`, `IsPending`, `IsEditable` (CanEdit && Dword).
- Stage rules mirror Power: request → `state.Refresh()` → Pending Apply, or a Warning when nothing changes; refresh removes Pending `nvidia.*` entries whose tweak vanished.

- [ ] **Step 1: Failing tests:** `Opens_on_global_profile_explore`; `Explore_includes_available_and_hidden_set_settings`; `Search_matches_name_and_hex_id`; `Changed_only_filter`; `Read_only_without_advanced`; `Stage_value_adds_pending_tweak`; `Stage_reset_adds_unset_tweak`; `Non_dword_rows_not_editable`; `Curated_rows_use_labels_and_recommended`; `Unknown_value_shows_hex`.
- [ ] **Step 2–4:** fail → implement → PASS.
- [ ] **Step 5:** Commit `feat(app): NVIDIA explore and curated view model`.

---

### Task 8: Games view, export and import

**Files:**
- Modify: `src/ApexRig.App/Nvidia/NvidiaViewModel.cs`
- Create: `src/ApexRig.Core/Nvidia/NvidiaProfileExport.cs`
- Test: `tests/ApexRig.Core.Tests/Nvidia/NvidiaProfileExportTests.cs`, add to `NvidiaViewModelTests.cs`

**Interfaces:**
- Produces (VM): `string GameSearch`, `IReadOnlyList<NvidiaProfile> GameResults` (name contains search, case-insensitive, max 200 shown), `bool ChangedGamesLoading`, `IReadOnlyList<string> ChangedGames` (profiles with ≥1 set setting differing from default, scanned once in the background via `Task.Run`, cancelled on refresh), `OpenGameCommand(string)` (sets `SelectedProfile`), `ExportCommand`, `ImportCommand`.
- Produces (Core): `public static class NvidiaProfileExport { const int MaxBytes = 1_048_576; const int MaxEntries = 500; string Export(string profile, IEnumerable<NvidiaSetting> changed); ImportResult Import(string json, Func<uint, bool> isKnownDword); }`, `public sealed record ImportResult(string? Profile, IReadOnlyList<(uint Id, uint Value)> Settings, int Skipped, string? Error)`. Format: `{"format":"apexrig-nvidia-profile","version":1,"profile":"…","settings":[{"id":"0x10835002","value":60}]}`; strict (unknown properties → Error).

- [ ] **Step 1: Failing tests:** Export/import roundtrip; `Import_rejects_oversized_and_too_many` (2 MB, 10 000 entries) **(Review Focus 3)**; `Import_skips_unknown_and_non_dword_ids_with_count`; `Import_rejects_wrong_types_and_unknown_properties`; VM: `Game_search_filters_and_caps_at_200`; `Changed_games_scan_runs_in_background`; `Import_stages_into_pending_not_direct` (FakeNvidia `Calls` has no writes).
- [ ] **Step 2–4:** fail → implement → PASS.
- [ ] **Step 5:** Commit `feat(nvidia): games view, export and import`.

---

### Task 9: NVIDIA page

**Files:**
- Create: `src/ApexRig.App/Pages/NvidiaPage.xaml(.cs)`
- Modify: `Shell/ShellNavigation.cs` (NVIDIA after Interrupts; icon `DeveloperBoardLightning24` if it exists in `SymbolRegular`, else `Games24` — check by reflection as in Phase 3), nav visibility bound to `INvidiaDrs.IsAvailable`, `Pages/PageRegistrations.cs`
- Test: `ShellLayoutTests` (nav order `[Dashboard, Tweaks, Presets, Impact, Power, Interrupts, NVIDIA, History & Restore]` when available; NVIDIA absent when not)

- [ ] **Step 1:** Failing nav tests → implement nav filtering + page (TabControl Explore/Curated/Games; Explore uses a virtualized `ListView`/`ItemsControl` with `VirtualizingStackPanel`; profile header shows which profile; read-only banner when not Advanced; row editor = ComboBox when `Options` exist else a hex/decimal TextBox with validation; "Stage change" / "Reset to driver default").
- [ ] **Step 2:** `dotnet test --project tests/ApexRig.App.Tests` → PASS; `pwsh -NoProfile -File tools/Capture-Screens.ps1 -Pages NVIDIA -OutDir $env:TEMP\apexrig-p5` → review: Explore lists this PC's settings, Changed markers on the DLSS overrides.
- [ ] **Step 3:** Commit `feat(app): NVIDIA page`.

---

### Task 10: Final verification

- [ ] `dotnet build ApexRig.sln -c Release` → 0 warnings; `dotnet test --solution ApexRig.sln` → 0 failed; `APEXRIG_VM=1` NVIDIA integration tests pass unelevated.
- [ ] Version `0.5.0` in `Directory.Build.props` (and the AppInfo test); README feature list gains the NVIDIA page.
- [ ] **Manual (owner, elevated):** stage Max frame rate (`FRL_FPS_ID`) 60 on the global profile → apply → NVIDIA Control Panel shows 60 → History revert → back to "Off" and the setting no longer listed as Changed.
