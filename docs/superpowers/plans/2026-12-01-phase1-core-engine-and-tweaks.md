# ApexRig-Control Phase 1 — Core Engine, Catalog & Tweaks Page Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Ship a runnable, elevated WPF app that loads a validated YAML tweak catalog (~80 entries), shows each tweak's live state and its consequences, stages toggles into a Pending bar, and applies or reverts batches. Every batch is protected by a write-ahead journal and a System Restore point, with tier-matched confirmation.

**Architecture:**
- **ApexRig.Core** is pure .NET: catalog model, loader, validator, planner, executor, journal. It talks to Windows only through small interfaces, which tests replace with in-memory fakes.
- **ApexRig.Windows** implements those interfaces with registry, Service Control Manager, Task Scheduler COM, WMI and token APIs.
- **ApexRig.App** is a WPF-UI (Fluent) MVVM shell. Its view-models are unit-tested; its views are kept thin.

**Tech Stack:**
- .NET 10 (SDK 10.0.404), C# latest, WPF
- WPF-UI 4.3.0, CommunityToolkit.Mvvm 8.4.2, Microsoft.Extensions.Hosting 10.0.15
- YamlDotNet 18.1.0, System.Management 10.0.15
- Tests: xunit.v3 4.0.3 + xunit.runner.visualstudio 4.0.1 + Microsoft.NET.Test.Sdk 18.12.0, Shouldly 4.3.0

**Spec:** `docs/superpowers/specs/2026-12-01-apexrig-control-design.md`

**Out of scope for this plan** (later plans, per spec §9):
- Presets (including "Windows Defaults") and the Impact page
- Power and MSI pages
- Packaging
- NVIDIA tooling
- the action primitives `powercfg.setting`, `bcd.*`, `appx.remove`, `optionalFeature.*`, `capability.*` (added with catalog expansion)

---

## Global Constraints

- Target OS: Windows 11 **24H2 and later** (build ≥ 26100), x64 only.
- `ApexRig.App` manifest: `requestedExecutionLevel level="requireAdministrator"`.
- Per-user registry actions **never** use `HKCU`. They write `HKEY_USERS\<interactive user SID>` (spec §7.2).
- The catalog may only use typed action primitives. **No PowerShell, cmd, `reg.exe` or process launching from catalog data.** The single exception is `explorer.restart`, implemented in C#.
- Every catalog entry has non-empty `description` and `implications`, plus `windowsDefault` for every action. `critical` entries must have `recovery`.
- The journal is written **before** each change (write-ahead).
- The journal lives in `%ProgramData%\ApexRig-Control\` with admin/SYSTEM-only ACL. In portable mode it lives in `.\ApexRig-Data\` beside the exe.
- Portable mode is on when `ApexRig-Data\` or `portable.flag` exists beside the exe.
- Restore point before every batch. If one can't be created:
  - Safe/Advanced batches continue, and the result reports it.
  - Batches containing Critical are **blocked** unless the user picks:
    1. Enable System Restore on C:,
    2. Lift the 24-hour limit once (journaled), or
    3. "I have my own backup — proceed anyway" (logged in the journal).
- Nothing changes the restore-point policy without the user's explicit choice.
- No telemetry and no network calls in Phase 1.
- Nullable enabled, `TreatWarningsAsErrors=true`, central package versions in `Directory.Packages.props`.
- License: MIT.
- Copy text in the UI: "Tweaking: <account>", "Pending changes", "Apply", "Review", "Discard", "I have my own backup — proceed anyway".

## Review Focus

1. **Restore point silently skipped.** Windows' `CreateRestorePoint` returns success even when the 24-hour limit suppressed the point. The app must report `RateLimited`, not `Created`. This is pinned in Task 10 (sequence-number comparison).
2. **Crash or power loss mid-batch.** A `Before` journal entry with no matching `Applied` must still be revertible, and the app must flag the batch as incomplete at next start. Pinned in Task 6 and Task 14.
3. **Truncated last journal line** after a power cut. Loading must skip the partial line and surface a warning, not throw. Pinned in Task 6.
4. **A service, scheduled task or registry key that doesn't exist on this Windows build** (removed in a newer build, or never present on Home). The tweak shows as Not applicable. Applying it to a missing target fails that item only, and the rest of the batch continues. Pinned in Tasks 4 and 8.
5. **Existing value with a different registry type**, for example the user has `REG_SZ "0"` where the catalog writes `REG_DWORD 0`. Revert must restore the original type and data exactly. Pinned in Task 3.

---

## File Structure

```
ApexRig-Control/
  ApexRig.sln
  Directory.Build.props          Nullable, warnings-as-errors, LangVersion
  Directory.Packages.props       Central package versions (Tech Stack above)
  LICENSE  README.md  .gitignore
  catalog/                       YAML catalog, one file per category (embedded into Core)
  src/ApexRig.Core/
    Catalog/    Model.cs, Actions.cs, CatalogLoader.cs, YamlDtos.cs, CatalogValidator.cs, Catalog.cs
    System/     IRegistryAccess.cs, IServiceAccess.cs, IScheduledTaskAccess.cs, IShellControl.cs,
                IWindowsInfo.cs, ILiveConditions.cs, IRestorePoints.cs, IInteractiveUser.cs
    Engine/     ActionHandlers.cs, Snapshots.cs, StateDetector.cs, ChangeSet.cs,
                BatchPlanner.cs, BatchPlan.cs, BatchExecutor.cs, RevertService.cs
    Journal/    JournalEntry.cs, FileJournal.cs, JournalQueries.cs
    Storage/    DataPaths.cs, AppSettings.cs
  src/ApexRig.Windows/
    RegistryAccess.cs, ServiceAccess.cs, ScheduledTaskAccess.cs, ShellControl.cs,
    WindowsInfo.cs, LiveConditions.cs, RestorePoints.cs, InteractiveUserResolver.cs,
    SecureDirectory.cs, Native/*.cs
  src/ApexRig.App/
    App.xaml(.cs), app.manifest, Hosting.cs
    Shell/      MainWindow.xaml(.cs), MainWindowViewModel.cs
    Pages/      DashboardPage, TweaksPage, HistoryPage, SettingsPage (.xaml/.cs + *ViewModel.cs)
    Tweaks/     TweakCardViewModel.cs, TweakFilters.cs, PendingBarViewModel.cs
    Apply/      ApplyFlow.cs, IDialogService.cs, DialogService.cs,
                ReviewDialog.xaml, CriticalDialog.xaml, RestorePointBlockedDialog.xaml, ResultDialog.xaml
    Controls/   HoldToConfirmButton.cs
  tests/ApexRig.Core.Tests/       Fakes/*.cs + test classes per Core area
  tests/ApexRig.Catalog.Tests/    Validates the real embedded catalog
  tests/ApexRig.App.Tests/        View-model tests (net10.0-windows)
  tests/ApexRig.Integration/      Real-Windows round-trips; only run when APEXRIG_VM=1
```

---

### Task 0: Repository and solution scaffold

**Files:**
- Create: everything at the top level of the tree above, plus empty projects
- Projects:
  - `src/ApexRig.Core` (`net10.0`)
  - `src/ApexRig.Windows` (`net10.0-windows`, references Core)
  - `src/ApexRig.App` (`net10.0-windows`, `UseWPF`, `OutputType=WinExe`, references Core and Windows)
  - test projects (Core.Tests and Catalog.Tests on `net10.0`; App.Tests and Integration on `net10.0-windows`)

- [ ] **Step 1:** `git init` in `C:\Users\Admin\ApexRig-Control`. Add a `.gitignore` (dotnet template), MIT `LICENSE`, and a `README.md` with a one-paragraph description and a "SmartScreen warning: builds are unsigned" note.
- [ ] **Step 2:** Create the solution and projects with `dotnet new sln` / `classlib` / `wpf` / `xunit3`, plus `Directory.Build.props` and `Directory.Packages.props` with the versions from Tech Stack.
- [ ] **Step 3:** Add one placeholder test `Scaffold_builds()` (`true.ShouldBeTrue()`) in Core.Tests.
- [ ] **Step 4:** Run `dotnet build ApexRig.sln -c Debug` → expect `Build succeeded. 0 Warning(s) 0 Error(s)`. Then run `dotnet test ApexRig.sln` → expect 1 passed.
- [ ] **Step 5:** Commit `chore: scaffold solution` (include the spec and this plan).

---

### Task 1: Catalog model and YAML loader

**Files:**
- Create: `src/ApexRig.Core/Catalog/{Model.cs,Actions.cs,YamlDtos.cs,CatalogLoader.cs,Catalog.cs}`
- Test: `tests/ApexRig.Core.Tests/Catalog/CatalogLoaderTests.cs`, fixture `tests/ApexRig.Core.Tests/Fixtures/sample.yaml`

**Interfaces — Produces:**

```csharp
public enum Tier { Safe, Advanced, Critical }
public enum Evidence { Measured, Reported, Disputed, Cosmetic }
public enum Reversibility { Exact, NeedsInternet }
public enum RestartKind { None, Explorer, SignOut, Reboot }
public enum Severity { Info, Medium, High }
public enum RegHive { Machine, User }              // User => HKEY_USERS\<interactive SID>
public enum RegKind { String, ExpandString, DWord, QWord, Binary, MultiString }
public enum ServiceStart { Boot, System, Automatic, AutomaticDelayed, Manual, Disabled }
public enum WindowsEdition { Home, Pro, Enterprise, Education, Other }

public sealed record RegistryValue(RegKind Kind, object Data);   // Data: string | uint | ulong | byte[] | string[]
public sealed record BreakItem(string Feature, string Detail);
public sealed record LiveWarning(string When, Severity Severity, string Message);
public sealed record AppliesTo(int MinBuild, int? MaxBuild, IReadOnlyList<WindowsEdition>? Editions, IReadOnlyList<string> Requires);

public abstract record TweakAction;
public sealed record RegistrySetAction(RegHive Hive, string Path, string Name, RegistryValue Value, RegistryValue? WindowsDefault) : TweakAction;   // null default = value absent
public sealed record RegistryDeleteAction(RegHive Hive, string Path, string Name, RegistryValue? WindowsDefault) : TweakAction;
public sealed record ServiceStartAction(string ServiceName, ServiceStart Target, ServiceStart WindowsDefault, bool StopNow) : TweakAction;
public sealed record ScheduledTaskAction(string TaskPath, bool Enabled, bool WindowsDefault) : TweakAction;

public sealed record TweakDefinition(
    string Id, string Title, string Category, string? Subcategory, IReadOnlyList<string> Tags,
    Tier Tier, Evidence Evidence, Reversibility Reversibility, RestartKind Restart,
    string Description, string Implications, IReadOnlyList<BreakItem> Breaks,
    IReadOnlyList<string> DependsOn, IReadOnlyList<string> ConflictsWith, IReadOnlyList<string> Affects,
    AppliesTo AppliesTo, string? Recovery, IReadOnlyList<LiveWarning> Warnings, IReadOnlyList<TweakAction> Actions);

public sealed class Catalog { IReadOnlyList<TweakDefinition> Tweaks; TweakDefinition? Find(string id); IReadOnlyList<string> Categories; }
public static class CatalogLoader {
    Catalog LoadEmbedded();                                    // all *.yaml resources under "catalog/"
    Catalog LoadFromYaml(IEnumerable<(string fileName, string yaml)> files);  // throws CatalogLoadException(file, line, message)
}
```

**YAML format** (exact; this is the authoring contract for every content task):

```yaml
- id: services.wlan-autoconfig.disable        # lowercase, dot-separated, unique, never reused
  title: Disable WLAN AutoConfig service
  category: Services
  subcategory: Networking
  tags: [wifi, wireless]
  tier: advanced                              # safe | advanced | critical
  evidence: reported                          # measured | reported | disputed | cosmetic
  reversibility: exact                        # exact | needsInternet
  restart: reboot                             # none | explorer | signOut | reboot
  affects: [Networking]
  description: >
    Stops the Windows service that discovers, connects to and manages Wi-Fi networks.
  implications: >
    Saves a negligible amount of RAM on desktops that only use Ethernet.
  breaks:
    - feature: Wi-Fi
      detail: No wireless networks can be found or joined until the service is re-enabled.
    - feature: Mobile hotspot
      detail: Sharing your connection over Wi-Fi stops working.
  dependsOn: []
  conflictsWith: []
  warnings:
    - when: network.activeIsWifi
      severity: high
      message: You're connected over Wi-Fi right now. Applying this will disconnect you.
  appliesTo:
    minBuild: 26100                           # defaults to 26100 when omitted
    requires: [hardware.hasWifiAdapter]
  actions:
    - service.startType: { name: WlanSvc, target: disabled, default: automatic, stopNow: false }
    # registry.set:    { hive: machine|user, path: 'SOFTWARE\...', name: X, type: dword, value: 0, default: absent | { type: dword, value: 1 } }
    # registry.delete: { hive, path, name, default: { type, value } }
    # scheduledTask:   { path: '\Microsoft\Windows\...\Name', enabled: false, default: true }
```

- [ ] **Step 1: Write failing tests** in `CatalogLoaderTests`:
  - `Loads_sample_entry_with_all_fields`: load `sample.yaml` (the WLAN entry above plus one `registry.set` entry with `hive: user`, `type: dword`, `default: absent`). Assert:
    - `Tier == Tier.Advanced`, `Restart == RestartKind.Reboot`
    - `Breaks.Count == 2`
    - `Warnings[0].When == "network.activeIsWifi"`
    - `AppliesTo.MinBuild == 26100`
    - the first action is `ServiceStartAction("WlanSvc", Disabled, Automatic, false)`
    - the second entry's action is `RegistrySetAction` with `Hive == User`, `Value == new RegistryValue(DWord, 0u)`, `WindowsDefault == null`
  - `MinBuild_defaults_to_26100_when_omitted`
  - `Unknown_action_key_throws_with_file_and_line`: `foo.bar: {}` → `CatalogLoadException` whose message contains the file name and `line`.
  - `Duplicate_id_across_files_throws`
  - `RegistryValue_parses_all_kinds`: `string`, `expandString`, `dword`, `qword` (→ `ulong`), `binary` (hex string `"01ff"` → `byte[]{1,255}`), `multiString` (YAML list → `string[]`).
- [ ] **Step 2:** Run `dotnet test tests/ApexRig.Core.Tests --filter FullyQualifiedName~CatalogLoaderTests` → expect FAIL (types missing).
- [ ] **Step 3:** Implement. YamlDotNet deserializes to the DTOs in `YamlDtos.cs`, then maps to the immutable records. Action keys are dispatched by the single mapping key. Line numbers come from YamlDotNet's `Mark` (`YamlException.Start.Line`). Embed `catalog/**/*.yaml` in Core via `<EmbeddedResource Include="..\..\catalog\**\*.yaml" LogicalName="catalog/%(Filename)%(Extension)" />`.
- [ ] **Step 4:** Rerun the command → expect PASS.
- [ ] **Step 5:** Commit `feat(core): catalog model and YAML loader`.

---

### Task 2: Catalog validator

**Files:**
- Create: `src/ApexRig.Core/Catalog/CatalogValidator.cs`
- Test: `tests/ApexRig.Core.Tests/Catalog/CatalogValidatorTests.cs`

**Interfaces:**
- Consumes: `Catalog`, `TweakDefinition` (Task 1).
- Produces:
  - `sealed record ValidationError(string TweakId, string Rule, string Message)`
  - `static class CatalogValidator { IReadOnlyList<ValidationError> Validate(Catalog c, IReadOnlySet<string> knownConditions); }`
  - `static class KnownConditions { IReadOnlySet<string> All; }` containing exactly:
    - `network.activeIsWifi`
    - `hardware.hasWifiAdapter`
    - `power.isLaptop`
    - `power.onBattery`
    - `security.bitlockerOn`
    - `virtualization.hypervisorPresent`
    - `gpu.nvidiaPresent`

**Rules** (the `Rule` string is the name on the left):

| Rule | Fails when |
|---|---|
| `id-format` | id doesn't match `^[a-z0-9]+(\.[a-z0-9-]+)+$` |
| `text-required` | `title`, `description` or `implications` is empty or whitespace |
| `critical-recovery` | tier is Critical and `recovery` is empty |
| `reversibility-tier` | `needsInternet` with tier Safe |
| `dependency-exists` | a `dependsOn` or `conflictsWith` id is missing from the catalog |
| `self-reference` | the tweak depends on or conflicts with itself |
| `known-condition` | a `warnings[].when` or `appliesTo.requires` value isn't in `KnownConditions.All` |
| `has-actions` | the tweak has zero actions |
| `default-differs` | a `registry.set` whose `Value` equals its `WindowsDefault`, or a service or task whose target equals its default (a no-op tweak) |
| `build-range` | `MaxBuild < MinBuild` |

- [ ] **Step 1:** Write one failing test per rule, named `Rule_<rule-name>_rejects_...`, plus `Valid_sample_has_no_errors`. Build each catalog from small helper builders in `Fakes/TweakBuilder.cs` (`TweakBuilder.Safe("x.y").WithAction(...).Build()`).
- [ ] **Step 2:** Run `--filter FullyQualifiedName~CatalogValidatorTests` → expect FAIL.
- [ ] **Step 3:** Implement `Validate` to return all errors, not just the first.
- [ ] **Step 4:** Run → expect PASS.
- [ ] **Step 5:** Commit `feat(core): catalog validator`.

---

### Task 3: System abstractions, fakes, registry action handler

**Files:**
- Create: `src/ApexRig.Core/System/{IRegistryAccess.cs,IServiceAccess.cs,IScheduledTaskAccess.cs,IShellControl.cs}`, `src/ApexRig.Core/Engine/{Snapshots.cs,ActionHandlers.cs}`
- Create: `tests/ApexRig.Core.Tests/Fakes/{FakeRegistry.cs,FakeServices.cs,FakeTasks.cs,FakeShell.cs}`
- Test: `tests/ApexRig.Core.Tests/Engine/RegistryHandlerTests.cs`

**Interfaces — Produces:**

```csharp
public interface IRegistryAccess {          // RegHive.User resolves to HKU\<SID> inside the implementation
    RegistryValue? Read(RegHive hive, string path, string name);   // null = value or key absent
    void Write(RegHive hive, string path, string name, RegistryValue value);  // creates the key if missing
    void Delete(RegHive hive, string path, string name);           // no-op if absent
}
public interface IServiceAccess { ServiceStart? GetStartType(string name); void SetStartType(string name, ServiceStart s); void Stop(string name); }  // null = service doesn't exist
public interface IScheduledTaskAccess { bool? IsEnabled(string taskPath); void SetEnabled(string taskPath, bool enabled); }  // null = task doesn't exist
public interface IShellControl { void RestartExplorer(); }

public enum ActionState { Applied, NotApplied, TargetMissing }

[JsonPolymorphic] [JsonDerivedType(typeof(RegistrySnapshot),"reg")] [JsonDerivedType(typeof(ServiceSnapshot),"svc")] [JsonDerivedType(typeof(TaskSnapshot),"task")]
public abstract record ActionSnapshot;
public sealed record RegistrySnapshot(RegHive Hive, string Path, string Name, RegistryValue? Original) : ActionSnapshot;
public sealed record ServiceSnapshot(string ServiceName, ServiceStart Original) : ActionSnapshot;
public sealed record TaskSnapshot(string TaskPath, bool OriginalEnabled) : ActionSnapshot;

public interface IActionHandler {
    ActionState Detect(TweakAction a);
    ActionSnapshot Capture(TweakAction a);      // throws TargetMissingException if TargetMissing
    void Apply(TweakAction a);
    void Restore(ActionSnapshot s);
    void ApplyDefault(TweakAction a);           // writes WindowsDefault (null default => delete)
}
public sealed class ActionDispatcher : IActionHandler { ActionDispatcher(IRegistryAccess, IServiceAccess, IScheduledTaskAccess); }
```

- `RegistryValue` equality must compare `byte[]` and `string[]` by content. Override `Equals`/`GetHashCode`, and add a test.
- JSON serialization of `RegistryValue.Data` must round-trip the CLR type. Use a custom converter that writes `{kind, data}` and reads back by kind.

- [ ] **Step 1: Write failing tests** in `RegistryHandlerTests`:
  - `Detect_applied_when_value_matches`
  - `Detect_not_applied_when_absent`
  - `Capture_then_apply_then_restore_returns_to_absent`: a value absent before is deleted on restore.
  - `Restore_preserves_original_kind`: the fake holds `REG_SZ "0"`. Apply `DWord 0`. Restore. Assert `Read == new RegistryValue(String, "0")`. **(Review Focus 5)**
  - `RegistryDelete_restore_recreates_value_with_original_kind_and_data` (use `MultiString ["a","b"]`)
  - `ApplyDefault_with_null_default_deletes`
  - `Snapshot_json_roundtrip_preserves_binary_and_multistring`: serialize `RegistrySnapshot` with `Binary {1,255}` via `System.Text.Json`, deserialize, assert equal.
  - `RegistryValue_equality_compares_arrays_by_content`
- [ ] **Step 2:** Run `--filter FullyQualifiedName~RegistryHandlerTests` → expect FAIL.
- [ ] **Step 3:** Implement the fakes (dictionary keyed by `(hive, path.ToUpperInvariant(), name.ToUpperInvariant())`), `ActionDispatcher` for the registry actions, and the JSON converter.
- [ ] **Step 4:** Run → expect PASS.
- [ ] **Step 5:** Commit `feat(core): system abstractions and registry handler`.

---

### Task 4: Service and scheduled-task handlers

**Files:**
- Modify: `src/ApexRig.Core/Engine/ActionHandlers.cs`
- Test: `tests/ApexRig.Core.Tests/Engine/ServiceAndTaskHandlerTests.cs`

**Interfaces — Consumes:** Task 3 types. **Produces:** `ActionDispatcher` supports `ServiceStartAction` and `ScheduledTaskAction`, and `TargetMissingException(string target)`.

- [ ] **Step 1: Write failing tests:**
  - `Service_apply_sets_start_type_and_stops_when_StopNow`: assert the fake recorded a `Stop("X")` call.
  - `Service_restore_returns_original_start_type`
  - `Service_missing_detects_TargetMissing`, and `Service_missing_capture_throws_TargetMissingException` **(Review Focus 4)**
  - `Task_apply_disables_and_restore_reenables`
  - `Task_missing_detects_TargetMissing` **(Review Focus 4)**
  - `ApplyDefault_service_sets_WindowsDefault`
- [ ] **Step 2:** Run `--filter FullyQualifiedName~ServiceAndTaskHandlerTests` → expect FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run → expect PASS.
- [ ] **Step 5:** Commit `feat(core): service and scheduled task handlers`.

---

### Task 5: Applicability, live conditions and tweak state

**Files:**
- Create: `src/ApexRig.Core/System/{IWindowsInfo.cs,ILiveConditions.cs,IInteractiveUser.cs}`, `src/ApexRig.Core/Engine/StateDetector.cs`
- Test: `tests/ApexRig.Core.Tests/Engine/StateDetectorTests.cs`

**Interfaces — Produces:**

```csharp
public interface IWindowsInfo { int Build { get; } WindowsEdition Edition { get; } }
public interface ILiveConditions { bool IsTrue(string conditionId); }   // throws for unknown ids
public sealed record InteractiveUser(string Sid, string AccountName, int SessionId);
public interface IInteractiveUserResolver { InteractiveUser? Resolve(); }

public enum TweakState { Applied, NotApplied, Partial, NotApplicable }
public enum NotApplicableReason { None, BuildTooOld, BuildTooNew, Edition, RequirementUnmet, TargetMissing, NoInteractiveUser }
public sealed record TweakStatus(string TweakId, TweakState State, NotApplicableReason Reason, IReadOnlyList<LiveWarning> ActiveWarnings);

public sealed class StateDetector {
    StateDetector(IActionHandler h, IWindowsInfo w, ILiveConditions c, InteractiveUser? user);
    TweakStatus Detect(TweakDefinition t);
    IReadOnlyDictionary<string, TweakStatus> DetectAll(Catalog c);   // parallel; exceptions per tweak become NotApplicable/TargetMissing
}
```

Rules:
- Applicability is checked first: build range, then edition, then `requires`.
- If any action targets `RegHive.User` and `user == null`, the tweak is NotApplicable/NoInteractiveUser.
- If all actions are TargetMissing, the tweak is NotApplicable/TargetMissing.
- All actions Applied means Applied, none Applied means NotApplied, otherwise Partial. Actions with TargetMissing are ignored when at least one action exists.
- `ActiveWarnings` holds the warnings whose `When` condition is currently true.

- [ ] **Step 1: Write failing tests:**
  - `Build_below_min_is_NotApplicable_BuildTooOld`
  - `Edition_not_listed_is_NotApplicable`
  - `Requires_false_is_NotApplicable_RequirementUnmet`
  - `User_hive_without_interactive_user_is_NoInteractiveUser` (machine-hive tweaks in the same catalog stay applicable)
  - `Mixed_actions_is_Partial`
  - `All_targets_missing_is_NotApplicable_TargetMissing`
  - `Active_warning_included_only_when_condition_true`: WLAN sample with `network.activeIsWifi` true, then false.
  - `DetectAll_isolates_handler_exception_to_one_tweak`
- [ ] **Step 2:** Run `--filter FullyQualifiedName~StateDetectorTests` → expect FAIL.
- [ ] **Step 3:** Implement. `DetectAll` uses `Parallel.ForEach` into a `ConcurrentDictionary`.
- [ ] **Step 4:** Run → expect PASS.
- [ ] **Step 5:** Commit `feat(core): applicability and state detection`.

---

### Task 6: Write-ahead journal

**Files:**
- Create: `src/ApexRig.Core/Journal/{JournalEntry.cs,FileJournal.cs,JournalQueries.cs}`
- Test: `tests/ApexRig.Core.Tests/Journal/FileJournalTests.cs`, `JournalQueriesTests.cs`

**Interfaces — Produces:**

```csharp
public enum JournalKind { BatchStarted, Before, Applied, Failed, Reverted, BatchCompleted, RestorePoint, OwnBackupAcknowledged }
public sealed record JournalEntry(
    Guid BatchId, DateTimeOffset At, JournalKind Kind, string? TweakId, string Target,   // Target: "machine" or user SID
    int? ActionIndex, ActionSnapshot? Snapshot, string? Detail);                       // Detail: error text, restore-point outcome, etc.

public interface IJournal { void Append(JournalEntry e); JournalReadResult ReadAll(); }
public sealed record JournalReadResult(IReadOnlyList<JournalEntry> Entries, int CorruptLinesSkipped);
public sealed class FileJournal : IJournal { FileJournal(string filePath); }   // JSON Lines, UTF-8; Append = open/append/Flush(true)/close

public static class JournalQueries {
    IReadOnlyList<Guid> IncompleteBatches(IReadOnlyList<JournalEntry> all);                  // BatchStarted with no BatchCompleted
    IReadOnlyList<JournalEntry> RevertibleBefores(IReadOnlyList<JournalEntry> all, string tweakId);  // latest un-reverted Before entries for a tweak, newest first
    IReadOnlyList<(Guid BatchId, DateTimeOffset At, IReadOnlyList<string> TweakIds)> Batches(IReadOnlyList<JournalEntry> all);
}
```

- A `Before` entry counts as revertible **whether or not** a matching `Applied` entry follows, because the change may have half-happened.
- A `Reverted` entry with the same `(BatchId, TweakId, ActionIndex)` cancels it.

- [ ] **Step 1: Write failing tests:**
  - `Append_then_ReadAll_roundtrips_snapshot`
  - `Truncated_last_line_is_skipped_and_counted`: write two valid lines plus `{"BatchId":"` with no newline. Assert 2 entries and `CorruptLinesSkipped == 1`. **(Review Focus 3)**
  - `Missing_file_reads_empty`
  - `IncompleteBatches_finds_batch_without_completed`: `BatchStarted`, `Before` and no `Applied`. **(Review Focus 2)**
  - `RevertibleBefores_includes_orphan_before` **(Review Focus 2)**
  - `RevertibleBefores_excludes_reverted`
  - `Batches_groups_and_orders_newest_first`
- [ ] **Step 2:** Run `--filter FullyQualifiedName~Journal` → expect FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run → expect PASS.
- [ ] **Step 5:** Commit `feat(core): write-ahead journal`.

---

### Task 7: ChangeSet and batch planner

**Files:**
- Create: `src/ApexRig.Core/Engine/{ChangeSet.cs,BatchPlan.cs,BatchPlanner.cs}`
- Test: `tests/ApexRig.Core.Tests/Engine/BatchPlannerTests.cs`

**Interfaces — Produces:**

```csharp
public enum ChangeKind { Apply, Revert }
public sealed class ChangeSet {                     // observable for the UI
    event EventHandler? Changed;
    void Set(string tweakId, ChangeKind kind);      // replaces any existing entry for the id
    void Remove(string tweakId);
    void Clear();
    IReadOnlyDictionary<string, ChangeKind> Items { get; }
}
public sealed record PlannedChange(TweakDefinition Tweak, ChangeKind Kind, bool AddedAsDependency);
public sealed record PlanProblem(string TweakId, string Message);
public sealed record BatchPlan(
    IReadOnlyList<PlannedChange> Changes,           // dependency order: dependencies first for Apply; reverse for Revert
    IReadOnlyList<PlanProblem> Blocking,            // non-empty => Apply is disabled
    Tier HighestTier, RestartKind Restart,          // Restart = max(None < Explorer < SignOut < Reboot)
    IReadOnlyList<(string TweakTitle, BreakItem Item)> Breaks,
    IReadOnlyList<(string TweakTitle, LiveWarning Warning)> ActiveWarnings);
public sealed class BatchPlanner {
    BatchPlanner(Catalog c, IReadOnlyDictionary<string, TweakStatus> status);
    BatchPlan Plan(ChangeSet set);
}
```

Rules:
- **Apply** of a tweak whose `dependsOn` isn't Applied and isn't already in the set: add the dependency as `AddedAsDependency=true`, transitively.
- **Apply** of a tweak that conflicts with an Applied or staged-Apply tweak goes to Blocking: "Conflicts with <title>".
- **Revert** of a tweak that another Applied tweak depends on goes to Blocking: "<other> depends on this".
- A NotApplicable tweak in the set goes to Blocking.
- A dependency cycle goes to Blocking (don't loop forever).

- [ ] **Step 1: Write failing tests:**
  - `Adds_missing_dependency_first`
  - `Dependency_already_applied_not_added`
  - `Conflict_with_applied_is_blocking`
  - `Revert_of_depended_on_tweak_is_blocking`
  - `HighestTier_and_Restart_are_maxima`
  - `Breaks_and_warnings_aggregated_with_titles`
  - `NotApplicable_in_set_is_blocking`
  - `Dependency_cycle_is_blocking_not_stack_overflow`
- [ ] **Step 2:** Run `--filter FullyQualifiedName~BatchPlannerTests` → expect FAIL.
- [ ] **Step 3:** Implement. Use a DFS with a visiting set for ordering and cycle detection.
- [ ] **Step 4:** Run → expect PASS.
- [ ] **Step 5:** Commit `feat(core): change set and batch planner`.

---

### Task 8: Batch executor, restore-point gate, revert service

**Files:**
- Create: `src/ApexRig.Core/System/IRestorePoints.cs`, `src/ApexRig.Core/Engine/{BatchExecutor.cs,RevertService.cs}`
- Create: `tests/ApexRig.Core.Tests/Fakes/FakeRestorePoints.cs`
- Test: `tests/ApexRig.Core.Tests/Engine/BatchExecutorTests.cs`, `RevertServiceTests.cs`

**Interfaces — Produces:**

```csharp
public enum RestorePointOutcome { Created, RateLimited, Disabled, Failed }
public sealed record RestorePointResult(RestorePointOutcome Outcome, string? Detail);
public interface IRestorePoints {
    RestorePointResult TryCreate(string description);
    void EnableOnSystemDrive();
    int? GetCreationFrequencyMinutes();     // null = value absent (Windows default 1440)
    void SetCreationFrequencyMinutes(int? minutes);
}
public enum RestorePointChoice { Default, EnableSystemRestore, LiftLimitOnce, OwnBackup }

public enum ItemOutcome { Applied, Reverted, Failed, SkippedTargetMissing }
public sealed record ItemResult(string TweakId, ItemOutcome Outcome, string? Error);
public enum BatchOutcome { Completed, CompletedWithErrors, BlockedNoRestorePoint }
public sealed record BatchResult(Guid BatchId, BatchOutcome Outcome, RestorePointResult RestorePoint,
    IReadOnlyList<ItemResult> Items, RestartKind Restart);

public sealed class BatchExecutor {
    BatchExecutor(IActionHandler h, IJournal j, IRestorePoints rp, IShellControl shell, InteractiveUser? user, TimeProvider time);
    BatchResult Execute(BatchPlan plan, RestorePointChoice choice);
}
public sealed class RevertService {
    RevertService(IActionHandler h, IJournal j);
    ChangeSet RevertBatch(Guid batchId);      // builds a ChangeSet of Revert for that batch's tweaks
    ChangeSet RevertAll();                    // every tweak with revertible Befores
}
```

**Execute algorithm** (it decides the ordering, so it's spelled out):

1. Throw `InvalidOperationException` if `plan.Blocking` is non-empty.
2. Append `BatchStarted`.
3. Handle the restore point according to `choice`:
   - `EnableSystemRestore`: call `EnableOnSystemDrive()`, then `TryCreate`.
   - `LiftLimitOnce`: read the frequency, then:
     1. journal a `Before` (`TweakId=null`, `Detail="SystemRestorePointCreationFrequency"`, with a `RegistrySnapshot` of the original),
     2. set 0,
     3. `TryCreate`,
     4. restore the original frequency in a `finally` block.
   - Otherwise: `TryCreate`.
4. Append a `RestorePoint` entry with the outcome.
5. If the outcome isn't `Created`, `plan.HighestTier == Critical` and `choice != OwnBackup`: append `BatchCompleted` and return `BlockedNoRestorePoint` with no Items.
6. If `choice == OwnBackup`, append `OwnBackupAcknowledged`.
7. For each change:
   - **Apply**, for each action in order:
     - if Detect is TargetMissing, skip it;
     - otherwise Capture, append `Before` (with `Target` = `"machine"` or the user SID, and `ActionIndex`), then Apply.
     - Afterwards, append `Applied` (or `Failed` with the exception message, then continue to the next tweak).
     - If every action was TargetMissing, the item is `SkippedTargetMissing`.
   - **Revert:** if the journal has revertible Befores for the tweak, call Restore on each (newest first) and append `Reverted` per Before. Otherwise call ApplyDefault on each action and append `Reverted` with `Detail="default"`.
8. If `plan.Restart == Explorer` and at least one item succeeded, call `shell.RestartExplorer()`.
9. Append `BatchCompleted`. The result is `Completed` if no items failed, else `CompletedWithErrors`.

- [ ] **Step 1: Write failing tests** in `BatchExecutorTests`:
  - `Writes_Before_prior_to_apply`: the fake registry throws on Write. Assert the journal contains `Before` then `Failed`, in that order, and the item outcome is `Failed`.
  - `Critical_blocked_when_rate_limited`: `FakeRestorePoints` returns `RateLimited`. Assert `BlockedNoRestorePoint` and that the registry is untouched.
  - `Advanced_continues_when_rate_limited_and_reports_it`
  - `OwnBackup_allows_critical_and_journals_acknowledgement`
  - `LiftLimitOnce_sets_zero_then_restores_original_even_if_create_throws`
  - `EnableSystemRestore_calls_enable_before_create`
  - `Missing_target_item_skipped_rest_continue` **(Review Focus 4)**
  - `Revert_without_journal_uses_windows_default`
  - `Explorer_restarted_once_when_restart_is_explorer`
- [ ] **Step 2: Write failing tests** in `RevertServiceTests`:
  - `RevertBatch_after_crash_restores_orphan_befores`: a journal with `BatchStarted` and `Before`, no `Applied`. Execute the returned ChangeSet. Assert the registry is back to its original value. **(Review Focus 2)**
  - `RevertAll_covers_all_unreverted_tweaks`
- [ ] **Step 3:** Run `--filter "FullyQualifiedName~BatchExecutorTests|FullyQualifiedName~RevertServiceTests"` → expect FAIL.
- [ ] **Step 4:** Implement.
- [ ] **Step 5:** Run → expect PASS. Then run the whole suite: `dotnet test tests/ApexRig.Core.Tests` → expect all pass.
- [ ] **Step 6:** Commit `feat(core): batch executor with restore-point gate and revert`.

---

### Task 9: Windows implementations — registry, services, tasks, Explorer

**Files:**
- Create: `src/ApexRig.Windows/{RegistryAccess.cs,ServiceAccess.cs,ScheduledTaskAccess.cs,ShellControl.cs,Native/Advapi32.cs}`
- Test: `tests/ApexRig.Integration/{RegistryAccessTests.cs,ServiceAccessTests.cs,ScheduledTaskAccessTests.cs}`

**Interfaces:**
- Consumes: the Task 3 interfaces, and `InteractiveUser` (Task 5).
- Produces:
  - `RegistryAccess(InteractiveUser? user)`: `RegHive.User` maps to `Registry.Users.OpenSubKey(user.Sid + "\\" + path)`; `Machine` maps to `RegistryView.Registry64` HKLM.
  - `ServiceAccess()`: read the start type through `ServiceController.StartType` plus `HKLM\SYSTEM\CurrentControlSet\Services\<name>\DelayedAutostart` for `AutomaticDelayed`. Write through P/Invoke `ChangeServiceConfigW` and `ChangeServiceConfig2W(SERVICE_CONFIG_DELAYED_AUTO_START_INFO)`. Access denied becomes `UnauthorizedAccessException` with the service name.
  - `ScheduledTaskAccess()`: late-bound COM `Schedule.Service` (`Type.GetTypeFromProgID`), then `GetFolder` / `GetTask`. A missing task returns `null`.
  - `ShellControl(InteractiveUser? user)`: terminate `explorer.exe` processes in `user.SessionId` only (no-op when `user` is null). Windows' `AutoRestartShell` relaunches Explorer in the user's own session. Wait up to 5 s for it to reappear. If it doesn't, throw with the message "Explorer did not restart — sign out and back in."

Integration tests run only when `APEXRIG_VM=1` (use xunit v3 `Assert.SkipUnless`). They're non-destructive and work on throwaway values or keys under `SOFTWARE\ApexRig-Test`, or on a throwaway scheduled task created by the test.

- [ ] **Step 1: Write the integration tests:**
  - `Registry_roundtrip_all_kinds_machine`
  - `Registry_user_hive_writes_under_HKU_sid_not_HKCU`: use the resolver from Task 10 when available; until then, use the current user's SID. Assert the value appears at `HKEY_USERS\<sid>\...`.
  - `Service_read_start_type_of_known_service`: `Spooler` is non-null.
  - `Service_missing_returns_null`
  - `Task_enable_disable_roundtrip_on_test_task`
- [ ] **Step 2:** In an elevated terminal, run `$env:APEXRIG_VM=1; dotnet test tests/ApexRig.Integration` → expect FAIL (types missing).
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run the same command → expect PASS. Without `APEXRIG_VM`, expect all skipped.
- [ ] **Step 5:** Commit `feat(windows): registry, service, task and shell access`.

---

### Task 10: Windows implementations — user, conditions, OS info, restore points, data paths

**Files:**
- Create: `src/ApexRig.Windows/{InteractiveUserResolver.cs,LiveConditions.cs,WindowsInfo.cs,RestorePoints.cs,SecureDirectory.cs}`, `src/ApexRig.Core/Storage/{DataPaths.cs,AppSettings.cs}`
- Test: `tests/ApexRig.Core.Tests/Storage/DataPathsTests.cs`, `tests/ApexRig.Integration/{RestorePointsTests.cs,InteractiveUserTests.cs,SecureDirectoryTests.cs}`

**Interfaces — Produces:**

```csharp
public sealed record DataPaths(string Root, bool IsPortable) {
    string JournalFile => Path.Combine(Root, "journal.jsonl");
    string SettingsFile => Path.Combine(Root, "settings.json");
    static DataPaths Resolve(string exeDirectory, string programDataRoot);   // portable if exeDir\ApexRig-Data exists or exeDir\portable.flag exists
}
public sealed record AppSettings(bool AdvancedMode, bool AdvancedIntroShown, string Theme) {  // Theme: "system" | "dark" | "light"
    static AppSettings Load(string path);        // missing or corrupt => defaults (false, false, "system")
    void Save(string path);
}
```

**Windows classes:**

- `InteractiveUserResolver : IInteractiveUserResolver`
  - Find `explorer.exe` in `WTSGetActiveConsoleSessionId()`. If there's no console session (RDP), use the session of the newest `explorer.exe`.
  - Call `OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION)`, `OpenProcessToken(TOKEN_QUERY)`, `GetTokenInformation(TokenUser)`, then `SecurityIdentifier` / `NTAccount`.
  - Return `null` if no `explorer.exe` is found.
- `LiveConditions : ILiveConditions`, one evaluation per condition:
  - `network.activeIsWifi`: an `Up` `NetworkInterface` of type `Wireless80211` that has an IPv4 gateway.
  - `hardware.hasWifiAdapter`: any `Wireless80211` interface.
  - `power.isLaptop`: WMI `Win32_SystemEnclosure.ChassisTypes` ∈ {8,9,10,14,30,31,32}, or a battery is present.
  - `power.onBattery`: `GetSystemPowerStatus().ACLineStatus == 0`.
  - `security.bitlockerOn`: WMI `root\cimv2\Security\MicrosoftVolumeEncryption` `Win32_EncryptableVolume` for C: has `ProtectionStatus == 1`.
  - `virtualization.hypervisorPresent`: `Win32_ComputerSystem.HypervisorPresent`.
  - `gpu.nvidiaPresent`: a `Win32_VideoController` `PNPDeviceID` containing `VEN_10DE`.
  - Unknown ids throw `ArgumentException`.
- `WindowsInfo`: `Build` comes from `HKLM\...\CurrentVersion\CurrentBuildNumber`. `Edition` comes from `EditionID` (`Core*` → Home, `Professional*` → Pro, `Enterprise*`, `Education*`, else Other).
- `RestorePoints : IRestorePoints`, through WMI `root\default`:
  1. Read `max(SequenceNumber)` of `SystemRestore` instances.
  2. Call `SystemRestore.CreateRestorePoint(description, 12, 100)`.
  3. Map the return value:
     - 0 with a higher max sequence → `Created`
     - 0 with no new point → `RateLimited` **(Review Focus 1)**
     - 1058 → `Disabled`
     - anything else → `Failed(code)`
  - `EnableOnSystemDrive` calls `SystemRestore.Enable("C:\\")`.
  - Frequency is read and written at `HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\SystemRestore\SystemRestorePointCreationFrequency` (DWORD, minutes).
- `SecureDirectory.EnsureAdminOnly(string path)`: create the directory and set a protected DACL granting FullControl to `BUILTIN\Administrators` and `NT AUTHORITY\SYSTEM` only. Skip this in portable mode, because the user owns that folder.

- [ ] **Step 1: Write failing unit tests** in `DataPathsTests`:
  - `Portable_when_data_folder_exists`
  - `Portable_when_flag_file_exists`
  - `Installed_uses_programdata_subfolder`: Root = `<programData>\ApexRig-Control`.
  - `AppSettings_corrupt_file_returns_defaults`
- [ ] **Step 2: Write the integration tests** (behind `APEXRIG_VM`):
  - `RestorePoint_second_create_within_limit_reports_RateLimited`: create twice in a row, and the second must be `RateLimited` (with frequency at its default). **(Review Focus 1)**
  - `InteractiveUser_resolves_to_explorer_owner`
  - `SecureDirectory_denies_users_write`: inspect the ACL and assert no `BUILTIN\Users` rule.
- [ ] **Step 3:** Run `dotnet test tests/ApexRig.Core.Tests --filter FullyQualifiedName~DataPathsTests` → expect FAIL. Implement, then rerun → expect PASS.
- [ ] **Step 4:** In an elevated VM terminal, run `$env:APEXRIG_VM=1; dotnet test tests/ApexRig.Integration` → expect PASS.
- [ ] **Step 5:** Commit `feat(windows): interactive user, live conditions, restore points, data paths`.

---

### Task 11: App shell, DI, theming, title, Advanced switch, Dashboard

**Files:**
- Create: `src/ApexRig.App/{App.xaml,App.xaml.cs,app.manifest,Hosting.cs}`, `Shell/{MainWindow.xaml,MainWindow.xaml.cs,MainWindowViewModel.cs}`, `Pages/{DashboardPage.xaml(.cs),DashboardViewModel.cs,SettingsPage.xaml(.cs),SettingsViewModel.cs}`
- Test: `tests/ApexRig.App.Tests/Shell/MainWindowViewModelTests.cs`

**Interfaces:**
- Consumes: everything in Core and Windows.
- Produces:
  - `Hosting.Build(string exeDir) -> IHost`, which registers:
    - every Core/Windows service as a singleton,
    - the `Catalog` (loaded and validated at startup; any `ValidationError` shows a fatal error dialog listing the errors and exits),
    - `InteractiveUser?`,
    - `DataPaths`, `AppSettings`, `ChangeSet`.
  - `MainWindowViewModel`:
    - `string TitleText` = `"ApexRig-Control — Tweaking: {AccountName}"`, or `"ApexRig-Control — Per-user tweaks unavailable (no signed-in user found)"`
    - `bool AdvancedMode` (persists to settings)
    - `event EventHandler? AdvancedIntroRequested` (raised the first time AdvancedMode turns on while `!AdvancedIntroShown`)

**Layout:**
- `Wpf.Ui.Controls.FluentWindow` with Mica, `NavigationView` (left) and these pages:
  - Dashboard
  - Tweaks
  - History & Restore
  - Settings (footer)
- The title bar holds the title text and a `ToggleSwitch` labeled "Advanced".
- Theme follows `AppSettings.Theme` (`ApplicationThemeManager`; "system" uses `SystemThemeWatcher`).
- **Dashboard** shows:
  - Windows build and edition
  - Tweaking user
  - data location (Portable/Installed)
  - counts of Applied tweaks per tier
  - an "Incomplete changes detected" InfoBar when `JournalQueries.IncompleteBatches` is non-empty, linking to History

- [ ] **Step 1: Write failing tests:**
  - `Title_shows_account_name`
  - `Title_when_no_user_explains_unavailable`
  - `Turning_advanced_on_first_time_raises_intro_once`
  - `AdvancedMode_persists_to_settings_file` (temp directory)
- [ ] **Step 2:** Run `dotnet test tests/ApexRig.App.Tests --filter FullyQualifiedName~MainWindowViewModelTests` → expect FAIL.
- [ ] **Step 3:** Implement the view-models and the shell XAML. `app.manifest` sets `requireAdministrator` and Windows 10/11 `supportedOS` GUIDs.
- [ ] **Step 4:** Run the tests → expect PASS. Then run `dotnet run --project src/ApexRig.App` (accept UAC) → expect the window to open with Mica, four nav items, and the correct "Tweaking:" title.
- [ ] **Step 5:** Commit `feat(app): shell, theming, advanced switch, dashboard`.

---

### Task 12: Tweaks page — cards, filters, search, Pending bar

**Files:**
- Create: `src/ApexRig.App/Tweaks/{TweakCardViewModel.cs,TweakFilters.cs,PendingBarViewModel.cs}`, `Pages/{TweaksPage.xaml(.cs),TweaksViewModel.cs}`
- Test: `tests/ApexRig.App.Tests/Tweaks/TweaksViewModelTests.cs`, `PendingBarViewModelTests.cs`

**Interfaces — Produces:**

```csharp
public sealed partial class TweakCardViewModel : ObservableObject {
    TweakDefinition Definition; TweakStatus Status;
    bool IsOn { get; set; }       // shows the current state, overlaid with any pending change; setting it stages or unstages in ChangeSet
    bool IsPending; bool IsEnabled;  // IsEnabled false when NotApplicable
    string? NotApplicableText;    // e.g. "Requires Windows 11 build 26100 or later", "Wi-Fi adapter not found", "Not found on this PC"
}
public sealed record TweakFilter(string Search, string? Category, Tier? Tier, string? Affects, TweakState? State, Evidence? Evidence, bool ShowNotApplicable);
public sealed partial class TweaksViewModel : ObservableObject {
    ObservableCollection<string> Categories; ObservableCollection<TweakCardViewModel> VisibleCards;
    TweakFilter Filter { get; set; }  // re-filters on change
    void Refresh();                   // reruns StateDetector.DetectAll
}
public sealed partial class PendingBarViewModel : ObservableObject {
    int Count; Tier HighestTier; RestartKind Restart; bool IsVisible; bool CanApply;
    IAsyncRelayCommand ApplyCommand;  // calls ApplyFlow (Task 13)
    IRelayCommand DiscardCommand; IRelayCommand ReviewCommand;
}
```

**Rules:**
- Toggling a NotApplied card on stages `Apply`. Toggling an Applied card off stages `Revert`. Toggling back to the current state removes the entry.
- Partial counts as "off": toggling on stages `Apply`.
- With `AdvancedMode == false`, Advanced and Critical cards are hidden, and the matching staged items are kept but the bar shows "+N hidden advanced changes".
- Search matches `Title`, `Description`, `Id` and `Tags`, case-insensitive.
- NotApplicable cards are hidden unless `ShowNotApplicable`.

**Card XAML:**
- Title, toggle, tier badge (Safe neutral, Advanced amber, Critical red)
- evidence badge, restart icon with tooltip
- description
- an Expander "What this affects / What it breaks" listing `Breaks`, `Affects` and `Implications`
- one `InfoBar` per active warning (High = error style, Medium = warning style)
- a "Getting this back needs internet" label when `NeedsInternet`
- a Partial badge, and a Not-applicable reason line

- [ ] **Step 1: Write failing tests:**
  - `Toggle_on_stages_apply_and_back_unstages`
  - `Toggle_off_applied_stages_revert`
  - `Partial_toggle_on_stages_apply`
  - `Advanced_hidden_when_mode_off`
  - `Search_matches_tags_and_id`
  - `NotApplicable_card_disabled_with_reason_text`
  - `Pending_bar_shows_highest_tier_and_reboot`
  - `Pending_bar_hidden_when_empty`
- [ ] **Step 2:** Run `dotnet test tests/ApexRig.App.Tests --filter FullyQualifiedName~Tweaks` → expect FAIL.
- [ ] **Step 3:** Implement. Virtualize the card list (`VirtualizingStackPanel`, recycling mode) so 250+ cards scroll smoothly.
- [ ] **Step 4:** Run the tests → expect PASS. Then run the app manually → expect cards rendered from the real catalog and the Pending bar appearing on toggle.
- [ ] **Step 5:** Commit `feat(app): tweaks page with filters and pending bar`.

---

### Task 13: Apply flow — Review, Critical, restore-point-blocked and Result dialogs

**Files:**
- Create: `src/ApexRig.App/Apply/{ApplyFlow.cs,IDialogService.cs,DialogService.cs,ReviewDialog.xaml,CriticalDialog.xaml,RestorePointBlockedDialog.xaml,ResultDialog.xaml}`, `Controls/HoldToConfirmButton.cs`
- Test: `tests/ApexRig.App.Tests/Apply/ApplyFlowTests.cs`

**Interfaces — Produces:**

```csharp
public interface IDialogService {
    Task<bool> ConfirmReview(BatchPlan plan);                          // the Review dialog; Advanced/Critical show warnings inline
    Task<bool> ConfirmCritical(IReadOnlyList<TweakDefinition> critical);   // worst case + recovery per tweak; hold-to-confirm 3 s
    Task<RestorePointChoice?> ResolveRestorePointBlocked(RestorePointResult r);  // null = cancel
    Task ShowResult(BatchResult r);
}
public sealed class ApplyFlow {
    ApplyFlow(BatchPlanner planner, BatchExecutor exec, IDialogService dialogs, ChangeSet set, Func<Task> refresh);
    Task<BatchResult?> RunAsync();    // null = cancelled
}
```

**`RunAsync` sequence:**
1. Plan the batch.
2. If there are blocking problems, show them in Review with Apply disabled.
3. `ConfirmReview`.
4. If the batch contains a Critical tweak, `ConfirmCritical`.
5. Execute with `Default` on a background thread.
6. If the result is `BlockedNoRestorePoint`, call `ResolveRestorePointBlocked`, then re-execute with the chosen choice (or cancel).
7. `ShowResult`, clear the applied items from the ChangeSet (keep failed ones staged), then `refresh()`.

**Dialog contents:**
- **RestorePointBlockedDialog** shows the reason (`RateLimited`: "Windows only allows one restore point every 24 hours"; `Disabled`: "System Restore is off on this PC") and three buttons:
  1. "Turn on System Restore and continue" (only when `Disabled`)
  2. "Allow one extra restore point now"
  3. a checkbox "I have my own backup — proceed anyway" that enables a Continue button
- **ResultDialog** shows per-item outcomes, whether a restore point was created, and the restart requirement with a "Restart now" button (Reboot) or "Sign out now" (SignOut). These are only clickable, never automatic.

- [ ] **Step 1: Write failing tests** with a fake `IDialogService` and the Core fakes:
  - `Cancel_at_review_executes_nothing`
  - `Critical_requires_second_confirmation`
  - `Blocked_then_OwnBackup_reexecutes_and_applies`
  - `Blocked_then_cancel_leaves_changeset_intact`
  - `Failed_items_remain_staged_after_result`
- [ ] **Step 2:** Run `--filter FullyQualifiedName~ApplyFlowTests` → expect FAIL.
- [ ] **Step 3:** Implement. `HoldToConfirmButton` fills a progress bar over 3 s while pressed (mouse or Space), resets on release, and raises `Confirmed`.
- [ ] **Step 4:** Run → expect PASS.
- [ ] **Step 5:** Manual check in a VM: stage one Safe and one Critical test tweak, then Apply. Expect the Review → Critical (hold) → Result sequence. Apply again immediately. Expect the RestorePointBlocked dialog because of the rate limit.
- [ ] **Step 6:** Commit `feat(app): apply flow and safety dialogs`.

---

### Task 14: History & Restore page

**Files:**
- Create: `src/ApexRig.App/Pages/{HistoryPage.xaml(.cs),HistoryViewModel.cs}`
- Test: `tests/ApexRig.App.Tests/Pages/HistoryViewModelTests.cs`

**Interfaces:**
- Consumes: `JournalQueries`, `RevertService`, `ApplyFlow`.
- Produces: `HistoryViewModel`:
  - `ObservableCollection<BatchRow> Batches` (time, tweak titles, restore-point outcome, own-backup flag, incomplete flag)
  - `RevertBatchCommand(BatchRow)`
  - `RevertAllCommand`
  - `bool HasIncomplete`
  - `int CorruptLinesSkipped`

Reverting loads the ChangeSet from `RevertService` into the shared `ChangeSet`, then runs `ApplyFlow`, so reverts go through the same review and restore-point path. A banner appears for incomplete batches: "A previous apply was interrupted. Review and revert it." A separate warning appears when `CorruptLinesSkipped > 0`.

- [ ] **Step 1: Write failing tests:**
  - `Incomplete_batch_flagged_and_banner_shown` **(Review Focus 2)**
  - `RevertBatch_stages_reverts_and_runs_flow`
  - `RevertAll_stages_every_unreverted_tweak`
  - `Corrupt_lines_warning_visible` **(Review Focus 3)**
- [ ] **Step 2:** Run `--filter FullyQualifiedName~HistoryViewModelTests` → expect FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run → expect PASS.
- [ ] **Step 5:** Commit `feat(app): history and restore page`.

---

### Tasks 15–18: Catalog content (~80 entries)

Each content task follows the same cycle:

- [ ] **Step 1:** Write the YAML file(s) using the Task 1 format.
- [ ] **Step 2:** Run `dotnet test tests/ApexRig.Catalog.Tests` → expect PASS. The test project (created in Task 15) loads the embedded catalog and asserts that `CatalogValidator.Validate(...)` is empty, that ids are unique, and that the entry count is ≥ the running target.
- [ ] **Step 3:** In a 24H2 or 25H2 VM, with `APEXRIG_VM=1`, run `dotnet test tests/ApexRig.Integration --filter Category=CatalogRoundTrip` → expect PASS. This parameterized test (created in Task 15) iterates over every applicable entry: detect → apply → detect == Applied → revert → detect == the original state.
- [ ] **Step 4:** Commit `content(catalog): <categories>`.

**Content rules** (every entry):
- `description` says what it changes mechanically.
- `implications` says what the user will notice.
- `breaks` lists every known side effect.
- `evidence` is honest: performance claims without measurement are `reported` or `disputed`.
- Set `editions` when a policy is ignored on some editions. For example, `AllowTelemetry=0` is honored only on Enterprise/Education. On Pro, use 1 and say so.
- Verify every registry path, service name and task path on a 24H2 VM before committing. Never copy an entry from a tweak list without checking it.

**Task 15 — Privacy & Telemetry + AI features (target running total ≥ 22).** Also creates `ApexRig.Catalog.Tests` and the `CatalogRoundTrip` integration test.
- *Privacy:*
  - diagnostic data level (policy)
  - tailored experiences
  - advertising ID
  - activity history (publish/upload)
  - app launch tracking
  - inking and typing personalization
  - feedback frequency
  - online speech recognition
  - location (system-wide policy, Advanced)
  - Connected User Experiences service `DiagTrack` (Advanced)
  - `dmwappushservice` (Advanced)
  - CEIP scheduled tasks (`\Microsoft\Windows\Customer Experience Improvement Program\*`)
  - Application Experience tasks (`Microsoft Compatibility Appraiser`, `ProgramDataUpdater`)
  - `DiskDiagnosticDataCollector`
  - Windows Error Reporting (Advanced)
- *AI features:*
  - Copilot app/taskbar (policy)
  - Recall snapshots (`DisableAIDataAnalysis`)
  - Click to Do
  - AI actions in File Explorer context menu
  - Bing in Start search
  - search highlights
  - Edge Copilot sidebar (policy)

**Task 16 — Performance & Gaming + GPU & Display + Input (running total ≥ 42).**
- *Performance & Gaming:*
  - Game Mode on/off (default on; explain that off rarely helps)
  - Game DVR / background recording
  - Xbox Game Bar
  - fullscreen optimizations (global, Advanced, `disputed`)
  - `SystemResponsiveness` (Advanced)
  - MMCSS Games task priorities (Advanced, `disputed`)
  - `Win32PrioritySeparation` (Advanced, `disputed`)
  - power throttling (Advanced; laptop warning)
  - startup delay for apps
  - background apps global policy
- *GPU & Display:*
  - Hardware-accelerated GPU scheduling (reboot)
  - windowed-game optimizations
  - MPO disable (Advanced; explain the flicker fix vs latency trade-off)
  - variable refresh rate for windowed games
  - auto HDR
- *Input:*
  - Enhance pointer precision (mouse acceleration)
  - Sticky/Filter/Toggle Keys shortcuts
  - keyboard repeat delay/rate
  - touch-keyboard auto-invoke
  - mouse hover time

**Task 17 — Services + Scheduled Tasks + Network + Windows Update (running total ≥ 62).**
- *Services* (all Advanced unless noted):
  - `WlanSvc` (the spec example)
  - `SysMain` (`disputed`; explain the SSD and HDD differences)
  - `WSearch` (breaks Start, Outlook and Explorer search)
  - Print Spooler (breaks printing and PDF printer)
  - `Fax`
  - `MapsBroker`
  - `RetailDemo`
  - Xbox services `XblAuthManager` / `XblGameSave` / `XboxNetApiSvc` (breaks Game Pass, Xbox app and cloud saves)
  - Bluetooth Support Service (`bthserv`; breaks all Bluetooth devices, including mice/headsets; warn when `power.isLaptop`)
  - `WbioSrvc` (breaks Windows Hello fingerprint/face)
  - `TabletInputService` (breaks touch keyboard and pen)
- *Scheduled Tasks:*
  - Defrag/optimize (Advanced; explain SSD TRIM)
  - Maps update
  - Family Safety monitor
- *Network:*
  - Nagle-related TCP settings are **excluded** (no effect on modern games; don't ship placebo)
  - Delivery Optimization peer-to-peer
  - network throttling index (Advanced, `disputed`)
  - LLMNR (Advanced)
  - NetBIOS-over-TCP is out (it's per-adapter, which needs a primitive this phase lacks)
- *Windows Update:*
  - driver updates via Windows Update (Advanced)
  - auto-restart with signed-in users
  - feature-update deferral (Pro+)
  - Microsoft Store auto-update (Advanced)

**Task 18 — Visual Effects & Desktop + Taskbar & Start + File Explorer + Context Menu + Notifications + Edge (running total ≥ 80).**
- *Visual Effects & Desktop:*
  - transparency
  - animations
  - menu show delay
  - Snap layouts flyout
  - desktop icon spacing (`cosmetic`)
  - wallpaper JPEG quality
  - show "This PC" on the desktop
- *Taskbar & Start:*
  - widgets
  - Task View button
  - Search box style
  - left alignment
  - Start recommendations
  - Start recently-added apps
  - taskbar end-task option
  - seconds on clock
- *File Explorer:*
  - show file extensions
  - hidden files
  - open to This PC
  - compact view
  - Gallery and Home nav entries
  - recent and frequent files in Quick Access
- *Context Menu:*
  - classic (full) right-click menu on Windows 11 (`restart: explorer`)
- *Notifications:*
  - tips and suggestions
  - welcome experience
  - Focus defaults
  - lock-screen notifications
- *Edge:*
  - startup boost
  - background running after close
  - shopping assistant
  - sidebar (all via policy keys)

---

### Task 19: Final verification

- [ ] **Step 1:** Run `dotnet build ApexRig.sln -c Release` → expect 0 warnings, 0 errors.
- [ ] **Step 2:** Run `dotnet test ApexRig.sln` → expect all unit and catalog tests pass and integration tests skipped.
- [ ] **Step 3:** In a fresh 24H2 VM (and a 25H2 VM if available), elevated, run `$env:APEXRIG_VM=1; dotnet test tests/ApexRig.Integration` → expect all pass.
- [ ] **Step 4: Manual checklist in the VM**, as a standard user who elevates with admin credentials:
  1. The title shows the *standard* user.
  2. Applying an Explorer tweak changes *that* user's Explorer.
  3. On Wi-Fi, the WLAN card shows the red warning.
  4. Applying a Critical tweak twice within 24 hours shows the blocked dialog. "Own backup" proceeds, and the History page shows the acknowledgement.
  5. Kill the process mid-apply with Task Manager, relaunch, and the incomplete banner appears. Revert restores the values.
  6. "Revert all" returns every tweak to its original state.
  7. Portable mode: create `portable.flag` beside the exe, relaunch, and `ApexRig-Data\journal.jsonl` appears.
- [ ] **Step 5:** Commit any fixes, then tag `v0.1.0-phase1`.
