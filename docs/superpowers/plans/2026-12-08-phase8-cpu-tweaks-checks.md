# Phase 8: Intel and AMD CPU Tweaks, Checks and Warnings — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** ApexRig identifies the CPU and shows Intel CPU / AMD CPU categories holding vendor tweaks and a new kind of item, the check, with a Dashboard note when a check finds a problem.

**Architecture:** CPU facts are read once in `ApexRig.Windows` and parsed/evaluated by pure code in `ApexRig.Core` (new `ApexRig.Core.Cpu` namespace), which also feeds new `KnownConditions`. Checks are YAML text (`catalog/cpu-checks.yaml`) plus code logic keyed by id; the App shows them as cards above the tweak cards of their category and summarises problems on the Dashboard.

**Tech Stack:** C# / .NET 10, WPF + WPF-UI, CommunityToolkit.Mvvm, YamlDotNet, xUnit v3 + Shouldly.

**Spec:** `docs/superpowers/specs/2026-12-08-phase8-cpu-tweaks-checks-design.md`

## Global Constraints

- Windows 11 24H2+ (build 26100), x64. No new NuGet dependencies.
- Every tweak: evidence tier, plain implications, exact undo (existing validator rules apply).
- Anti-goal: no snake oil. A claim that can't be verified against the source named in the spec is dropped, not softened.
- Anti-goal: a wrong check. "Couldn't tell" is `Unknown` with a reason, never `Ok`.
- Anti-goal: alarm without a fix. Every check has `fix` text.
- The other vendor's category is hidden, not shown disabled. Unknown vendor: both hidden.
- YAML references reject unknown keys with file and line, like `PowerSettingsReference`.
- 0 build warnings; `dotnet test` passes in every project.
- Commit messages end with `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`.

## Review Focus

1. **Owner's PC is "Intel(R) Core(TM) Ultra 9 275HX"** (Core Ultra, hybrid, mobile): Intel CPU category shows, the Vmin check card is hidden, the hybrid tweak shows. Pinned in Task 1 and Task 4 tests.
2. **Raptor Lake mobile names (e.g. "13th Gen Intel(R) Core(TM) i9-13980HX")** must not count as desktop. Pinned in Task 1.
3. **`Update Revision` missing or too short** (VMs, unusual firmware): Vmin check → Unknown with reason, never Ok, never a crash. Pinned in Task 1 and Task 3.
4. **Registry/WMI read failure in `CpuInfo`**: facts degrade to `Unknown` vendor (both categories hidden, no Dashboard note), app still starts. Pinned in Task 2.
5. **Search with checks**: a search term filters check cards too, and checks never appear under a category they don't belong to or in the "Pending only" view. Pinned in Task 4.

---

### Task 1: CPU facts, model parsing and the CPU reference

**Files:**
- Create: `src/ApexRig.Core/Cpu/CpuFacts.cs`, `src/ApexRig.Core/Cpu/CpuModel.cs`, `src/ApexRig.Core/Cpu/CpuReference.cs`, `catalog/cpu-reference.yaml`
- Modify: `src/ApexRig.Core/ApexRig.Core.csproj` (exclude `cpu-reference.yaml` from the tweak glob; embed as `reference/cpu-reference.yaml`)
- Test: `tests/ApexRig.Core.Tests/Cpu/CpuModelTests.cs`, `tests/ApexRig.Catalog.Tests/CpuReferenceTests.cs`

**Interfaces — Produces:**
- `public enum CpuVendor { Unknown, Intel, Amd }`
- `public sealed record CpuFacts(CpuVendor Vendor, string Name, uint? Microcode, bool IsHybrid, bool? AmdVcacheServiceInstalled)` with `public static CpuFacts Unknown { get; }` (vendor Unknown, name "", rest null/false).
- `public static class CpuModel`: `CpuVendor VendorFrom(string? vendorIdentifier)` (`GenuineIntel`/`AuthenticAMD`, else Unknown); `string? IntelCoreModel(string name)` (e.g. `"14900K"`, `"13980HX"`, null for Core Ultra/non-Core); `bool IsRaptorLakeDesktop(string name)` (model starts `13`/`14`, 5 digits, suffix in `""`,`K`,`KF`,`KS`,`F`,`T`; mobile suffixes `H`,`HX`,`P`,`U` excluded); `string? AmdModel(string name)` (e.g. `"9950X3D"`); `uint? MicrocodeFrom(byte[]? updateRevision)`.
- `public sealed record CpuReference(IReadOnlySet<string> RaptorLakeAffected, IReadOnlySet<string> RaptorLakeUnaffected, uint VminFixMicrocode, IReadOnlySet<string> AmdDualCcdX3d)`; `public static class CpuReferences { const string ResourceName = "reference/cpu-reference.yaml"; CpuReference LoadEmbedded(); CpuReference LoadFromYaml(string fileName, string yaml); }`

- [ ] **Step 1: Record real inputs.** On this PC run `reg query "HKLM\HARDWARE\DESCRIPTION\System\CentralProcessor\0" /v ProcessorNameString` and `/v "Update Revision"` and `/v VendorIdentifier`. Use those exact strings/bytes in the tests below. Confirm the Intel `Update Revision` layout: the revision is the little-endian `uint` at bytes 4–7 of the 8-byte value; compare with the microcode version shown by `Get-CimInstance Win32_Processor` / HWiNFO-style tools if available, and note the evidence in the commit message.
- [ ] **Step 2: Gather Intel's lists.** From Intel's Vmin Shift root-cause posts and affected-processor list (community.intel.com), write `catalog/cpu-reference.yaml` with keys `raptorLakeAffected` (model numbers like `14900K`), `raptorLakeUnaffected`, `vminFixMicrocode: 0x12F` (or the latest Intel names at build time), `amdDualCcdX3d: [7900X3D, 7950X3D, 9900X3D, 9950X3D]` plus any later dual-CCD X3D models AMD lists. Each list gets a `# source:` comment with the URL. A model that can't be sourced is left out (it then reads Unknown).
- [ ] **Step 3: Write failing tests** in `CpuModelTests`:
  - `Owners_core_ultra_is_intel_not_raptor_lake`: `IntelCoreModel("Intel(R) Core(TM) Ultra 9 275HX")` is null; `IsRaptorLakeDesktop(...)` false.
  - `Raptor_lake_desktop_names`: true for `"13th Gen Intel(R) Core(TM) i9-13900K"`, `"14th Gen Intel(R) Core(TM) i7-14700"`, `"14th Gen Intel(R) Core(TM) i5-14600KF"`; false for `"13th Gen Intel(R) Core(TM) i9-13980HX"`, `"13th Gen Intel(R) Core(TM) i7-1365U"`, `"12th Gen Intel(R) Core(TM) i9-12900K"`.
  - `Amd_model`: `"AMD Ryzen 9 9950X3D 16-Core Processor"` → `"9950X3D"`; `"AMD Ryzen 7 9800X3D 8-Core Processor"` → `"9800X3D"`; `"Intel..."` → null.
  - `Microcode_from_update_revision`: the recorded bytes from Step 1 → the recorded value; `null`, `[]` and a 4-byte array → null.
  - `Vendor_from_identifier`: `GenuineIntel`→Intel, `AuthenticAMD`→Amd, `null`/`"Other"`→Unknown.
  - `CpuReferenceTests.Embedded_reference_loads` (non-empty lists, `VminFixMicrocode > 0`) and `Unknown_key_is_rejected_with_line` (mirrors `PowerReferenceTests`).
- [ ] **Step 4: Run** `dotnet test tests/ApexRig.Core.Tests --filter "FullyQualifiedName~Cpu"` and `tests/ApexRig.Catalog.Tests --filter CpuReference` → FAIL (types missing).
- [ ] **Step 5: Implement** the types above. `CpuReferences` follows `PowerSettingsReference.LoadFromYaml` (allowed-key set, `CatalogLoadException` with line).
- [ ] **Step 6: Run** the same tests → PASS. `dotnet build` → 0 warnings.
- [ ] **Step 7: Commit** `feat(core): CPU facts and model reference`.

---

### Task 2: Reading the CPU on Windows, and CPU conditions

**Files:**
- Create: `src/ApexRig.Core/Platform/Cpu.cs` (interface), `src/ApexRig.Windows/CpuInfo.cs`, `src/ApexRig.Core/Cpu/CpuConditions.cs`
- Modify: `src/ApexRig.Core/Catalog/CatalogValidator.cs` (`KnownConditions`), `src/ApexRig.Windows/LiveConditions.cs`, `src/ApexRig.App/Hosting.cs` (register `ICpuInfo` singleton and `CpuReference`), `src/ApexRig.App/Tweaks/TweakCardViewModel.cs` (`RequirementText` for the new conditions), `tests/ApexRig.TestFakes/FakePlatform.cs` (`FakeCpuInfo`)
- Test: `tests/ApexRig.Core.Tests/Cpu/CpuConditionsTests.cs`, `tests/ApexRig.Integration/CpuInfoTests.cs`

**Interfaces — Consumes:** Task 1 types. **Produces:**
- `public interface ICpuInfo { CpuFacts Facts { get; } }` (read once, cached; never throws).
- `KnownConditions.CpuIntel = "cpu.intel"`, `CpuAmd = "cpu.amd"`, `CpuIntelHybrid = "cpu.intelHybrid"`, `CpuAmdDualCcdX3d = "cpu.amdDualCcdX3d"`, `CpuRaptorLakeDesktop = "cpu.raptorLakeDesktop"`, all added to `KnownConditions.All`.
- `public static class CpuConditions { static bool Evaluate(string conditionId, CpuFacts facts, CpuReference reference); }` (throws `ArgumentException` for non-cpu ids). `cpu.intelHybrid` = Intel && IsHybrid; `cpu.amdDualCcdX3d` = Amd && model in `AmdDualCcdX3d`; `cpu.raptorLakeDesktop` = Intel && `IsRaptorLakeDesktop(Name)`.
- `LiveConditions` gains a constructor `LiveConditions(ICpuInfo cpu, CpuReference reference)` and routes `cpu.*` ids to `CpuConditions.Evaluate`. Update its other construction sites (`Hosting.cs:138` and any tests).

- [ ] **Step 1: Failing tests** `CpuConditionsTests`: owner's facts (`Intel`, `"Intel(R) Core(TM) Ultra 9 275HX"`, hybrid) → intel true, intelHybrid true, raptorLakeDesktop false, amd false; a 9950X3D facts → amd and amdDualCcdX3d true; 9800X3D → amdDualCcdX3d false; `CpuFacts.Unknown` → every cpu condition false; non-cpu id → throws.
- [ ] **Step 2: Integration test** `CpuInfoTests.Reads_this_pc` (not admin-gated): vendor is not Unknown, `Name` non-empty; on this PC (Intel hybrid) `IsHybrid` is true and `Microcode` is not null. Plus `Read_failure_gives_unknown`: `CpuInfo` constructed with a registry path that doesn't exist (internal constructor taking the key path) → `CpuFacts.Unknown` vendor, no exception.
- [ ] **Step 3: Run** → FAIL.
- [ ] **Step 4: Implement** `CpuInfo`: registry `HKLM\HARDWARE\DESCRIPTION\System\CentralProcessor\0` (`VendorIdentifier`, `ProcessorNameString`, `Update Revision`); hybrid from `GetLogicalProcessorInformationEx(RelationProcessorCore)` = more than one distinct `EfficiencyClass`; `AmdVcacheServiceInstalled` = `HKLM\SYSTEM\CurrentControlSet\Services\amd3dvcache` exists (null when the vendor isn't AMD). Any exception → `CpuFacts.Unknown`.
- [ ] **Step 5: Run** the tests and the full suite → PASS (existing condition tests updated for the new `All` members).
- [ ] **Step 6: Commit** `feat(windows): read the CPU and CPU conditions`.

---

### Task 3: Checks — model, YAML, logic and validation

**Files:**
- Create: `src/ApexRig.Core/Cpu/Checks.cs` (model + loader), `src/ApexRig.Core/Cpu/CpuChecks.cs` (logic), `catalog/cpu-checks.yaml`
- Modify: `src/ApexRig.Core/ApexRig.Core.csproj` (embed as `reference/cpu-checks.yaml`, excluded from the tweak glob), `src/ApexRig.App/SelfTest.cs` (references step also loads checks and the CPU reference)
- Test: `tests/ApexRig.Core.Tests/Cpu/CpuChecksTests.cs`, `tests/ApexRig.Catalog.Tests/CpuChecksContentTests.cs`

**Interfaces — Consumes:** Tasks 1–2. **Produces:**
- `public enum CheckOutcome { Problem, Ok, Unknown }`
- `public sealed record CheckDefinition(string Id, string Title, string Category, IReadOnlyList<string> Requires, Severity Severity, string Problem, string Ok, string Fix, IReadOnlyList<string> Sources)`
- `public sealed record CheckResult(string Id, CheckOutcome Outcome, string? UnknownReason)`
- `public static class CheckCatalog { const string ResourceName = "reference/cpu-checks.yaml"; IReadOnlyList<CheckDefinition> LoadEmbedded(); IReadOnlyList<CheckDefinition> LoadFromYaml(string fileName, string yaml); IReadOnlyList<ValidationError> Validate(IReadOnlyList<CheckDefinition> checks, IReadOnlySet<string> logicIds, IReadOnlySet<string> knownConditions); }`
- `public static class CpuChecks { const string RaptorLakeVmin = "check.intel.raptor-lake-vmin"; const string AmdVcacheDriver = "check.amd.vcache-driver"; IReadOnlySet<string> Ids; CheckResult Run(string id, CpuFacts facts, CpuReference reference); }`
- Category names: `public static class CpuCategories { const string Intel = "Intel CPU"; const string Amd = "AMD CPU"; static bool IsHidden(string category, CpuVendor vendor); }` (in `Checks.cs`).

YAML keys: `id, title, category, requires, severity, problem, ok, fix, sources`. Validation rules: id format `check.<vendor>.<name>`; every YAML id in `logicIds` and every logic id in YAML; all text required; `requires` conditions known; category is `Intel CPU` or `AMD CPU`; at least one source.

- [ ] **Step 1: Failing tests** `CpuChecksTests` (reference built in the test: affected `{14900K}`, unaffected `{13400}`, fix `0x12F`, dual-CCD `{9950X3D}`):
  - `Vmin_affected_old_microcode_is_problem`: `"14th Gen Intel(R) Core(TM) i9-14900K"`, microcode `0x129` → Problem.
  - `Vmin_affected_fixed_microcode_is_ok`: same, `0x12F` → Ok.
  - `Vmin_listed_unaffected_is_ok`: `"13th Gen Intel(R) Core(TM) i5-13400"` → Ok.
  - `Vmin_on_neither_list_is_unknown`: `"14th Gen Intel(R) Core(TM) i5-14400"` → Unknown, reason mentions the model isn't in ApexRig's list.
  - `Vmin_affected_unreadable_microcode_is_unknown`: 14900K, microcode null → Unknown, reason mentions microcode.
  - `Vcache_service_missing_is_problem` / `present_is_ok` / `unreadable_is_unknown` (`AmdVcacheServiceInstalled` false/true/null, 9950X3D).
  - Validator: `Yaml_id_without_logic_rejected`, `Logic_id_without_yaml_rejected`, `Unknown_condition_rejected`, `Missing_fix_rejected`.
- [ ] **Step 2: Content** `catalog/cpu-checks.yaml`: `check.intel.raptor-lake-vmin` (category Intel CPU, `requires: [cpu.raptorLakeDesktop]`, severity high; problem/fix per spec §6.6: update the BIOS from the board maker, use the Intel Default Settings profile; sources: Intel's root-cause post URL(s)); `check.amd.vcache-driver` (AMD CPU, `requires: [cpu.amdDualCcdX3d]`, medium; fix: install AMD's chipset driver from amd.com; source: AMD's chipset driver page). `CpuChecksContentTests.Embedded_checks_validate` → no errors.
- [ ] **Step 3: Run** → FAIL. **Step 4: Implement.** **Step 5: Run** → PASS; `--selftest` passes.
- [ ] **Step 6: Commit** `feat(core): CPU checks`.

---

### Task 4: Check cards and CPU categories on the Tweaks page

**Files:**
- Create: `src/ApexRig.App/Tweaks/CheckCardViewModel.cs`, `src/ApexRig.App/Services/CheckState.cs`
- Modify: `src/ApexRig.App/Tweaks/TweaksViewModel.cs`, `src/ApexRig.App/Pages/TweaksPage.xaml`, `src/ApexRig.App/Pages/PageRegistrations.cs`, `src/ApexRig.App/Hosting.cs`
- Test: `tests/ApexRig.App.Tests/Tweaks/CheckCardTests.cs`, `tests/ApexRig.App.Tests/Tweaks/TweaksViewModelTests.cs` (extend)

**Interfaces — Consumes:** Tasks 1–3. **Produces:**
- `public sealed class CheckState(ICpuInfo cpu, CpuReference reference, IReadOnlyList<CheckDefinition> checks, ILiveConditions conditions)`: `IReadOnlyList<(CheckDefinition Definition, CheckResult Result)> Visible { get; }` (only checks whose `Requires` are all true), `CpuVendor Vendor`, `void Refresh()`, `event EventHandler? Changed`. Refreshes on `CatalogState.Refreshed` (wired in Hosting).
- `public sealed class CheckCardViewModel(CheckDefinition definition, CheckResult result)`: `Title`, `Outcome`, `Text` (Problem → `Problem`, Ok → `Ok`, Unknown → `"Couldn't check: " + UnknownReason`), `Fix`, `Sources`, `bool IsProblem`, `Severity`.
- `TweaksViewModel(CatalogState, ChangeSet, SettingsStore, CheckState)`: `ObservableCollection<CheckCardViewModel> VisibleChecks`; `Categories` excludes `CpuCategories.IsHidden(c, checks.Vendor)`; cards of hidden categories never appear, even with `ShowNotApplicable`.

- [ ] **Step 1: Failing tests:**
  - `Intel_pc_shows_intel_category_only`: fake Intel facts → `Categories` contains `Intel CPU`, not `AMD CPU`; AMD tweak cards absent with `ShowNotApplicable = true`.
  - `Unknown_vendor_hides_both_categories`.
  - `Checks_follow_category_and_search`: check card shows under its category and "All categories", not under another category; a search not matching its title/problem hides it; `PendingOnly` hides all checks.
  - `Problems_sort_first`: Problem before Ok before Unknown.
  - `Owner_pc_hides_vmin_check`: facts for `"Intel(R) Core(TM) Ultra 9 275HX"` → `VisibleChecks` empty.
  - `Unknown_text_never_says_ok`: Unknown result → `Text` starts with "Couldn't check".
- [ ] **Step 2: Run** → FAIL. **Step 3: Implement**; XAML: an `ItemsControl` of check cards above the tweak cards, using the existing card style, a severity icon in place of the checkbox, an `Expander` "How to fix" with `Fix` and the source links.
- [ ] **Step 4: Run** → PASS. Screenshot the Tweaks page with a faked 14900K (Problem) and a faked 9950X3D (via `FakeCpuInfo` in a debug launch or the App test world); attach to the task report.
- [ ] **Step 5: Commit** `feat(app): CPU categories and check cards`.

---

### Task 5: Dashboard note

**Files:**
- Modify: `src/ApexRig.App/Pages/DashboardViewModel.cs`, `src/ApexRig.App/Pages/DashboardPage.xaml`, `src/ApexRig.App/Shell/MainWindow.xaml.cs`, `src/ApexRig.App/Pages/PageRegistrations.cs`
- Test: `tests/ApexRig.App.Tests/Pages/DashboardViewModelTests.cs`

**Interfaces — Consumes:** `CheckState` (Task 4). **Produces:** `DashboardViewModel` gains `CheckState` constructor parameter, `string? CheckNote`, `bool HasCheckNote`, `string? CheckNoteCategory`, `IRelayCommand OpenCheckCommand`, `event EventHandler<string>? OpenCategoryRequested`. `MainWindow` handles it like `ReviewRequested`: `tweaks.SelectedCategory = category; Navigate(typeof(TweaksPage));`.

Note text: `"⚠ " + <highest-severity Problem check's Title> + " — see Tweaks › " + <its Category>`; more than one problem adds `" (+N more)"`.

- [ ] **Step 1: Failing tests:** `No_problem_no_note` (all Ok/Unknown → `HasCheckNote` false); `Problem_shows_note_with_category`; `Highest_severity_wins_and_counts_others`; `Open_raises_category`; `Note_updates_on_refresh`.
- [ ] **Step 2: Run** → FAIL. **Step 3: Implement**; XAML: an `InfoBar`-style glass card under the incomplete-changes InfoBar with the text and an "Open" button (glass card, since WPF-UI's InfoBar doesn't render buttons — see the update prompt's comment in `DashboardPage.xaml`).
- [ ] **Step 4: Run** → PASS. Screenshot the Dashboard with a faked Problem.
- [ ] **Step 5: Commit** `feat(app): Dashboard note for CPU checks`.

---

### Task 6: Intel hybrid scheduling tweak and Power page settings

**Files:**
- Create: `catalog/cpu-intel.yaml`
- Modify: `catalog/power-settings.yaml`, `src/ApexRig.Core/Dynamic/PowerSettingsReference.cs` (optional `requires` key → `IReadOnlyList<string> Requires` on `PowerSettingRef`), the consumer of the reference at `src/ApexRig.App/Hosting.cs:49` (pass only refs whose `Requires` are all true per `ILiveConditions`)
- Test: `tests/ApexRig.Catalog.Tests/PowerReferenceTests.cs`, `tests/ApexRig.Catalog.Tests/CatalogContentTests.cs`, `tests/ApexRig.Core.Tests/Dynamic/` (filter test)

Values (verify with `powercfg /qh` on this hybrid PC; correct them here if Windows reports otherwise): subgroup `54533251-82be-4824-96c1-47b60b740d00`; heterogeneous thread scheduling policy `93b8b6dc-0698-4d1c-9ee4-0644e900c85d`; short-running thread scheduling policy `bae08b81-2d5e-4688-ad6a-13243356654b`; choices `0 All processors, 1 Performant processors, 2 Prefer performant processors, 3 Efficient processors, 4 Prefer efficient processors, 5 Automatic`; default 5/5.

- [ ] **Step 1: Failing tests:** `Power_reference_requires_parsed`; `Hybrid_settings_hidden_without_hybrid_cpu` (filter drops them when `cpu.intelHybrid` false, keeps them when true); catalog content test that `intel.hybrid.prefer-performance-cores` exists, category `Intel CPU`, tier advanced, evidence disputed, `requires: [cpu.intelHybrid]`.
- [ ] **Step 2: Content:** two `power-settings.yaml` entries (`hetero-sched-policy`, `hetero-short-sched-policy`, kind choice, tier advanced, hidden true, `requires: [cpu.intelHybrid]`); tweak `intel.hybrid.prefer-performance-cores` in `cpu-intel.yaml`: two `powercfg.setting` actions setting AC to 2 and DC to 5, default `{ ac: 5, dc: 5 }`. Description says Windows' default (Automatic, Thread Director) usually does well and results vary by game; source: Intel's 12th gen game dev guide.
- [ ] **Step 3: Run** → FAIL. **Step 4: Implement.** **Step 5: Run** → PASS; on this PC, apply and revert the tweak once and confirm `powercfg /qh` shows the values change and return.
- [ ] **Step 6: Commit** `feat(catalog): Intel hybrid scheduling tweak`.

---

### Task 7: X3D warnings on existing tweaks

**Files:**
- Modify: `catalog/performance.yaml` (and `catalog/services.yaml` if confirmed)
- Test: `tests/ApexRig.Catalog.Tests/CatalogContentTests.cs`

- [ ] **Step 1: Confirm which tweaks matter** from AMD's own material on dual-CCD X3D (AMD's chipset driver release notes / AMD's X3D support article): AMD names Windows Game Mode and the Xbox Game Bar. Candidates: `perf.game-mode.disable` (Game Mode) and `services.xbox.disable` (only if it stops Game Bar's game detection). `perf.game-dvr.disable` and `perf.game-bar-controller.disable` only change recording and the controller button: no warning unless AMD's material says otherwise. Record the decision and source in the commit message.
- [ ] **Step 2: Failing test** `X3d_warning_on_game_detection_tweaks`: each confirmed tweak has a warning `when: cpu.amdDualCcdX3d`, severity medium.
- [ ] **Step 3: Add** the warnings: "Your AMD X3D processor uses Windows' game detection (Game Mode and Game Bar) to move games onto its cache cores. Turning this off can make games run on the slower-for-games cores."
- [ ] **Step 4: Run** → PASS. **Step 5: Commit** `content(catalog): X3D warnings on game detection tweaks`.

---

### Task 8: AMD X3D "Prefer the cache cores" tweak — owner-gated

**Files:**
- Create: `catalog/cpu-amd.yaml`, `docs/superpowers/evidence/2026-12-08-amd3dvcache-defaulttype.md`
- Modify: `catalog/cpu-checks.yaml` (`check.amd.vcache-driver` fix text mentions the tweak)
- Test: `tests/ApexRig.Catalog.Tests/CatalogContentTests.cs`

- [ ] **Step 1: Evidence file.** Read the source of the community tools that write `HKLM\SYSTEM\CurrentControlSet\Services\amd3dvcache\Preferences\DefaultType` (Coldblackice/AMD-X3D-Vcache-tray, cocafe/vcache-tray, DarthAffe/AMD3DConfigurator) and any published measurement. Record per source: which value means cache, which means frequency, the driver's default, whether the `amd3dvcacheSvc` service must restart, with links and quoted lines. State plainly where sources disagree.
- [ ] **Step 2: Failing test** `X3d_prefer_cache_tweak`: `amd.x3d.prefer-cache-cores` exists, category `AMD CPU`, tier advanced, evidence reported, `requires: [cpu.amdDualCcdX3d]`, restart `reboot` (unless the evidence shows a service restart is enough and the catalog has a matching action).
- [ ] **Step 3: Add** the tweak (`registry.set` hive machine, the evidenced value and default) and the fix-text mention. Run → PASS.
- [ ] **Step 4: Commit** `feat(catalog): AMD X3D prefer cache cores (pending owner approval)`.
- [ ] **Step 5: Owner gate.** The PR description links the evidence file. Not approved → revert this commit before merge (Tasks 1–7 don't depend on it).

---

### Task 9: Final verification

**Files:** `Directory.Build.props` (Version `0.8.0`), `tests/ApexRig.App.Tests/SelfTestTests.cs` (version pin `0.8.0`), `README.md` (Intel CPU / AMD CPU categories, checks, Dashboard note).

- [ ] `dotnet build -c Release` → 0 warnings; `dotnet test` → all pass; `ApexRig-Control.exe --selftest` → PASS.
- [ ] Launch the app on this PC: Intel CPU category shows the hybrid tweak, no Vmin card, no AMD category, no Dashboard note. Screenshot.
- [ ] PR description says Intel was tested on real hardware (Core Ultra 9 275HX) and AMD only with faked detection, and links the Task 8 evidence for owner approval.
- [ ] Commit `chore: version 0.8.0`.
