# Phase 9b AMD Driver Tab Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A Driver tab on the AMD page that finds, downloads, verifies and card-checks the newest Radeon driver, opens AMD's installer, and has a driver-only install, clean install and AMD deep clean built but switched off until tested on a Radeon.

**Architecture:** New `ApexRig.Core/AmdDriver` (page parsing, INF parsing, pipeline) and `ApexRig.Windows/AmdDriver` (downloader, signature, pnputil, card info), reusing the generic NVIDIA-driver pieces as they are (7-Zip extractor, disk space, restore points, journal, admin-only folder). The deep-clean engine (`ApexRig.Core/NvidiaDriver/DeepClean`, `ApexRig.Windows/NvidiaDriver/DeepClean`) is reworked around a `DeepCleanVendor` rule and an `IDeepCleanFinish` step, keeping NVIDIA's behaviour identical.

**Tech Stack:** C#/.NET 10, WPF + WPF-UI, CommunityToolkit.Mvvm, xUnit v3 + Shouldly.

**Spec:** `docs/superpowers/specs/2026-12-08-phase9b-amd-driver-design.md`

## Global Constraints

- No new NuGet packages. No C++.
- NVIDIA Driver tab and NVIDIA deep-clean **behaviour must not change**: existing NVIDIA tests stay green, changed only for constructor/type plumbing.
- Build switch `AmdDriverInstallEnabled` (MSBuild, default `false`, exposed as `AssemblyMetadata` `ApexRig.AmdDriverInstallEnabled`, like `DeepCleanEnabled`). AMD deep clean requires **both** `DeepCleanEnabled` and `AmdDriverInstallEnabled`.
- Warning copy (exact): "Installing isn't switched on yet: ApexRig hasn't been tested on a Radeon card. Until it is, use AMD's installer below — ApexRig has already checked it's AMD's and fits your card."
- Downloads: HTTPS, final host `amd.com` or a subdomain of it, `Referer: https://www.amd.com/`, cap 3 GB (`3L * 1024 * 1024 * 1024`), no partial file left. Free space ≥ 6 GB before download.
- Signer organisation exactly `Advanced Micro Devices, Inc.` (Authenticode valid).
- AMD vendor id token `VEN_1002`; a deep clean or clean install touches only class **Display** devices and AMD display driver packages.
- Never build with `--no-build`; run tests per project (`dotnet test tests/<Project>`).
- Version `0.10.0`.

## Review Focus

1. **AMD's download refused (HTML page instead of the exe, or a redirect off amd.com):** download fails with "AMD's site refused the download — try 'Use a file I downloaded'", no file left behind. Test in Task 3.
2. **Package for a different card (older Polaris/Vega card, OEM-locked laptop):** refused at the INF check before anything from the package runs, with the separate-branch message. Tests in Tasks 2 and 4.
3. **Two AMD display devices (Ryzen iGPU + Radeon):** clean install removes only packages bound to the chosen card and to no other present device; AMD deep clean is refused when another `VEN_1002` display device's hardware id isn't in the new package's INF. Tests in Tasks 4 and 6.
4. **An NVIDIA deep-clean state file written by 0.9.x (no `Vendor` member) found after updating:** read as NVIDIA and finished exactly as before. Test in Task 5.
5. **Install switch off:** no path runs pnputil add/delete or stages an AMD deep clean, even if the command is invoked directly (pipeline guard, not just a disabled button). Tests in Tasks 4 and 7.

---

### Task 1: AMD card info and page visibility

**Files:**
- Create: `src/ApexRig.Core/AmdDriver/AmdCard.cs`, `src/ApexRig.Windows/AmdDriver/AmdCardInfo.cs`
- Modify: `src/ApexRig.App/Amd/AmdViewModel.cs` (`Available`), `src/ApexRig.App/Hosting.cs`, `src/ApexRig.App/DebugFakeAmd.cs`, `tests/ApexRig.TestFakes/FakeAmd.cs`
- Test: `tests/ApexRig.Core.Tests/AmdDriver/AmdCardTests.cs`, `tests/ApexRig.App.Tests/Amd/AmdViewModelTests.cs`

**Interfaces:**
- Produces:
  - `public sealed record AmdCard(string Name, string HardwareId, string? DriverVersion);` — `HardwareId` like `PCI\VEN_1002&DEV_7550` (upper-case, from the PNP device id's first two `&` tokens).
  - `public interface IAmdCardInfo { IReadOnlyList<AmdCard> All(); }` (Win32_VideoController rows whose `PNPDeviceID` has the `VEN_1002` token, like `GpuInfo`).
  - `public static class AmdCards { public static string? HardwareIdFrom(string pnpDeviceId); public static AmdCard? Choose(IReadOnlyList<AmdCard> all, string? adlxGpuName); }` — `Choose`: name match with `adlxGpuName` (trimmed, case-insensitive), else first.
  - `AmdViewModel.Available(IAmdAdapter, IAmdSettings, IAmdProfiles, bool amdCardPresent)` — true when `amdCardPresent` or the old rule.
  - `FakeAmdCards : IAmdCardInfo` with a `Cards` list.

- [ ] **Step 1: Failing tests:** `HardwareIdFrom` (`PCI\VEN_1002&DEV_7550&SUBSYS_...\4&1` → `PCI\VEN_1002&DEV_7550`; non-AMD → null; `VEN_1002` only in the instance suffix → null); `Choose_prefers_adlx_name_else_first`; App: `Page_shows_for_amd_card_without_driver` (adapter not present, `NoAmdSettings`, `NoAmdProfiles`, one card → `IsAvailable` true, Curated/Games/Explore show their reasons).
- [ ] **Step 2: Run** `dotnet test tests/ApexRig.Core.Tests` and `tests/ApexRig.App.Tests` — Expected: FAIL (types missing).
- [ ] **Step 3: Implement.** `AmdViewModel` takes `IAmdCardInfo` (constructor parameter after `adapter`); MainWindow keeps reading `AmdViewModel.IsAvailable`.
- [ ] **Step 4: Run** — Expected: PASS.
- [ ] **Step 5: Commit** `feat(amd): card info; AMD page shows for any AMD card`

### Task 2: AMD driver page and INF parsing

**Files:**
- Create: `src/ApexRig.Core/AmdDriver/AmdDriverPage.cs`, `src/ApexRig.Core/AmdDriver/AmdInf.cs`
- Test: `tests/ApexRig.Core.Tests/AmdDriver/AmdDriverPageTests.cs`, `tests/ApexRig.Core.Tests/AmdDriver/AmdInfTests.cs`, sample `tests/ApexRig.Core.Tests/AmdDriver/drivers-page-sample.html` (hand-made from the link shapes in the spec; embedded or copied to output)

**Interfaces:**
- Produces:
  - `public sealed record AmdRelease(string Version, Uri Url);`
  - `AmdDriverPage.Parse(string html) → AmdRelease?` — newest link matching `https://drivers.amd.com/drivers/…adrenalin…\.exe` (case-insensitive), skipping any containing `minimalsetup`; version = the `\d+\.\d+\.\d+` in the file name; highest version wins; null when none.
  - `AmdInf.SupportedIds(string infText) → IReadOnlySet<string>` — every `PCI\VEN_1002&DEV_xxxx` (normalised upper-case, `&SUBSYS…`/`&REV…` stripped) in model-section lines; `;` comments ignored.
  - `AmdInf.DriverVer(string infText) → Version?` — from `DriverVer = mm/dd/yyyy,a.b.c.d` in `[Version]`.
  - `AmdInf.Supports(IReadOnlySet<string> ids, string hardwareId) → bool`.
  - `public enum DriverComparison { Newer, Same, Older, Unknown }` and `AmdInf.Compare(Version? package, string? installed) → DriverComparison`.
  - Messages (exact): `AmdInf.WrongCard` = "This driver doesn't support your card — AMD publishes a separate driver for it. Download it from AMD and use 'Use a file I downloaded'."

- [ ] **Step 1: Failing tests:** page — newest full package picked, minimalsetup ignored, changed layout (no links) → null, http (not https) link ignored, link on another host ignored; INF — ids from two model sections, commented line ignored, SUBSYS stripped, no ids → empty, `DriverVer` parsed, missing → null; `Compare` newer/same/older/unknown (installed null or unparsable).
- [ ] **Step 2: Run** `dotnet test tests/ApexRig.Core.Tests` — Expected: FAIL.
- [ ] **Step 3: Implement** (pure functions, `GeneratedRegex`).
- [ ] **Step 4: Run** — Expected: PASS.
- [ ] **Step 5: Commit** `feat(core): AMD driver page and INF parsing`

### Task 3: Windows pieces — downloader, signature, pnputil

**Files:**
- Create: `src/ApexRig.Windows/AmdDriver/AmdDownloader.cs`, `src/ApexRig.Windows/AmdDriver/AmdSignature.cs`, `src/ApexRig.Windows/AmdDriver/PnpUtil.cs`, `src/ApexRig.Core/AmdDriver/AmdDriverPlatform.cs` (interfaces)
- Test: `tests/ApexRig.Integration/AmdDriverPlatformTests.cs`

**Interfaces:**
- Produces (Core):
  - `public interface IAmdDownloader { Task DownloadAsync(Uri url, string file, IProgress<double> progress, CancellationToken ct); }` — throws `InvalidOperationException` with the Review Focus 1 message for non-amd.com hosts/redirects, `text/html` responses, or files under 1 MB; over-cap message "The package is larger than 3 GB, which isn't a driver package."
  - `public interface IAmdSignature { bool IsSignedByAmd(string file); }`
  - `public interface IPnpUtil { int AddDriver(string inf); int DeleteDriver(string oemInf); }` — exit codes (0 ok, 3010 reboot); `IReadOnlyList<StoreDriver> EnumDrivers()` reused from `DriverStore`.
  - `public interface IAmdDriverStore { IReadOnlyList<(string OemInf, IReadOnlyList<string> BoundHardwareIds)> AmdDisplayPackages(); }` — AMD-signed (`IsDriver(DeepCleanVendor.Amd, …)`, Task 5), class Display, with the hardware ids of present devices using each.
- Windows: `AmdDownloader(HttpMessageHandler)` sets `Referer`; `AmdSignature` reuses `NvidiaSignature.SignerSubject` and matches `O=Advanced Micro Devices, Inc.`; `PnpUtil` runs `%windir%\System32\pnputil.exe` with `/add-driver "<inf>" /install` and `/delete-driver <oemNN.inf> /uninstall` (oem name validated by the `oem[0-9]+\.inf` rule).

- [ ] **Step 1: Failing tests:** downloader with a stub handler — redirect to `example.com` refused; `text/html` response refused with the Review Focus 1 message and no file left; `Referer` header sent; cancelled → no file. `AmdSignature.IsSignedByAmd` on `notepad.exe` → false. `PnpUtil.DeleteDriver("../x.inf")` → throws `ArgumentException` (no process started).
- [ ] **Step 2: Run** `dotnet test tests/ApexRig.Integration` — Expected: FAIL.
- [ ] **Step 3: Implement.** Declare `IAmdDriverStore` here; its Windows implementation (`AmdDriverStore`, using `DriverStore` + the AMD rule) is written in Task 5.
- [ ] **Step 4: Run** — Expected: PASS.
- [ ] **Step 5: Commit** `feat(windows): AMD downloader, signature check, pnputil`

### Task 4: AMD driver pipeline

**Files:**
- Create: `src/ApexRig.Core/AmdDriver/AmdDriverPipeline.cs`, `src/ApexRig.Core/AmdDriver/AmdDriverSwitch.cs`
- Modify: `Directory.Build.props` (`AmdDriverInstallEnabled` property + `AssemblyMetadata`)
- Test: `tests/ApexRig.Core.Tests/AmdDriver/AmdDriverPipelineTests.cs`, fakes in `tests/ApexRig.TestFakes/FakeAmdDriver.cs`

**Interfaces:**
- Consumes: Task 1 `AmdCard`, Task 2 parsing, Task 3 interfaces, `IPackageExtractor`, `IDiskSpace`, `IRestorePoints`, `IJournal`, `SecureDirectory.EnsureAdminOnly` (as a delegate, like `DriverBuildPipeline`).
- Produces:
  - `AmdDriverSwitch.InstallEnabled` (assembly metadata), `AmdDriverSwitch.DeepCleanEnabled => InstallEnabled && DeepCleanPreflight.EnabledInBuild`.
  - `public enum AmdDriverStep { Space, Download, Verify, Extract, FindDriver, CheckCard, RestorePoint, RemoveOld, Install, Done }`
  - `public sealed record AmdPrepared(string WorkFolder, string Extracted, string Inf, string SetupExe, Version? PackageVersion, DriverComparison Comparison, bool HasAdlx);`
  - `public sealed record AmdDriverResult(bool Success, bool RebootNeeded, string Message, RestorePointResult? RestorePointBlocked = null);`
  - `AmdDriverPipeline` with `event Action<AmdDriverStep,string>? Progress` and:
    - `Task<AmdPrepared> PrepareAsync(AmdRelease? release, string? localFile, AmdCard card, string workFolder, CancellationToken ct)` — exactly one of release/localFile; space (6 GB) → download or copy → verify → extract to `<work>\extracted` (admin-only) → find the display INF (the INF under the extracted tree whose `SupportedIds` contains the card; refuses with `AmdInf.WrongCard` when none) → `HasAdlx` = any `amdadlx64.dll` in the tree. Throws `InvalidOperationException` with plain messages.
    - `Task<AmdDriverResult> OpenAmdInstallerAsync(AmdPrepared p, RestorePointChoice rp, CancellationToken ct)` — re-verify `SetupExe` → restore point → journal Before (`amd.driver`, installed version) → start `SetupExe` (no switches) via an injected `Func<string, Task<int>>` launcher → journal entry with recovery text.
    - `Task<AmdDriverResult> InstallAsync(AmdPrepared p, bool clean, RestorePointChoice rp, CancellationToken ct)` — **throws `InvalidOperationException` when `!AmdDriverSwitch.InstallEnabled`** (constructor flag `installEnabled` defaulting to the switch, so tests can turn it on); re-verify INF folder's catalog via `IAmdSignature` on the `.cat` → restore point → journal → if `clean`: delete packages from `IAmdDriverStore` bound to the card and bound to no other present device → `AddDriver(inf)` → result (3010 → `RebootNeeded`).
  - Recovery text (exact): "Device Manager → Display adapters → your Radeon → Properties → Driver → Roll Back Driver, or the restore point made before the change."

- [ ] **Step 1: Failing tests:** wrong signer → refused before extract; wrong card → `WrongCard` and nothing after; < 6 GB → refused before download; cancelled download → no extract; local file goes through verify/extract/card checks; `HasAdlx` true/false; `InstallAsync` with switch off → throws and fakes record no pnputil call; switch on + clean with iGPU bound to another package → only the dGPU-only package deleted, a package shared with the iGPU kept; pnputil add returns 1 → failure message + journal shows failure; `OpenAmdInstallerAsync` → restore point taken, launcher called with the re-verified setup path, journal entry written; setup re-verify fails → launcher not called.
- [ ] **Step 2: Run** `dotnet test tests/ApexRig.Core.Tests` — Expected: FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** — Expected: PASS.
- [ ] **Step 5: Commit** `feat(core): AMD driver pipeline (install switched off)`

### Task 5: Deep clean vendor rule and state vendor

**Files:**
- Create: `src/ApexRig.Core/NvidiaDriver/DeepClean/DeepCleanVendor.cs`
- Create: `src/ApexRig.Windows/AmdDriver/AmdDriverStore.cs` (implements Task 3's `IAmdDriverStore`)
- Modify: `DeepCleanPlanner.cs`, `DeepCleanState.cs`, `DeepCleanInventory.cs` (if needed), `src/ApexRig.Windows/NvidiaDriver/DeepClean/DriverStore.cs`, `NvidiaLeftovers.cs` (→ vendor-driven; keep the file/class name for NVIDIA, add AMD folders/keys via the rule), `DeepCleanPlatform.cs` (Windows), `IDeepCleanPlatform` (`Inventory(DeepCleanVendor)`, `RemoveLeftovers(DeepCleanPlan, DeepCleanVendor)`)
- Test: `tests/ApexRig.Core.Tests/NvidiaDriver/DeepCleanVendorTests.cs`, existing planner/state tests

**Interfaces:**
- Produces:
  - `public enum DeepCleanVendorKind { Nvidia, Amd }`
  - `public sealed record DeepCleanVendor(DeepCleanVendorKind Kind, string Name, IReadOnlyList<string> Providers, string Organization, string VendorToken, string? AcpiPrefix, IReadOnlyList<string> Services, IReadOnlySet<string> DriverClasses, IReadOnlySet<string> DeviceClasses, IReadOnlyList<string> MachineKeys, string UserKey, IReadOnlyList<string> UserLocalFolders, IReadOnlyList<string> ProgramFolders, IReadOnlyList<string> ProgramDataFolders, string? KernelService)` with `static Nvidia` (today's exact constants: providers `NVIDIA`/`NVIDIA Corporation`, org `NVIDIA Corporation`, `VEN_10DE`, `ACPI\NVDA`, services, classes, keys, folders, `nvlddmkm`) and `static Amd`:
    - Providers `Advanced Micro Devices, Inc.`, `AMD`, `ATI Technologies Inc.`; org `Advanced Micro Devices, Inc.`; `VEN_1002`; no ACPI prefix.
    - DriverClasses and DeviceClasses **`Display` only** (never chipset/System/Media — Ryzen chipset drivers are AMD-signed).
    - Services `AMD External Events Utility`, `amdfendr`, `amdfendrmgr`, `AMD Crash Defender Service`, `amdlog`; kernel service `amdkmdag`. Each with a source comment (DDU AMD list / AMD Cleanup Utility docs); unknown names on a PC are simply absent.
    - Keys `HKLM\SOFTWARE\AMD`, `HKLM\SOFTWARE\ATI Technologies`, WOW6432Node twins; user key `Software\AMD`; folders `Program Files\AMD`, `ProgramData\AMD`, `%SystemDrive%\AMD`, `AppData\Local\AMD`.
  - `DeepCleanPlanner.Plan(inv, programFiles, programFilesX86, programData, DeepCleanVendor? vendor = null)` (null = NVIDIA) and `DeepCleanPlanner.IsDriver(DeepCleanVendor, StoreDriver?)`; `IsNvidiaDriver(d)` kept as `IsDriver(Nvidia, d)`.
  - `DeepCleanState` gains a trailing optional parameter `DeepCleanVendorKind Vendor = DeepCleanVendorKind.Nvidia`; `CurrentVersion` stays 1; a file without `Vendor` reads as NVIDIA.

- [ ] **Step 1: Failing tests:** `Nvidia_rule_equals_old_constants` (assert each member against literal values copied from today's planner); `Amd_plan_removes_only_amd_display` (AMD display device + AMD display package + AMD chipset package class System + NVIDIA package → only the AMD display ones); `Amd_signer_must_be_amd` (provider AMD, signer Microsoft WHQL → not removed); `State_without_vendor_reads_as_nvidia` (a JSON literal in today's exact format); `State_round_trips_amd_vendor`.
- [ ] **Step 2: Run** `dotnet test tests/ApexRig.Core.Tests` — Expected: FAIL.
- [ ] **Step 3: Implement.** Existing NVIDIA planner/state tests must pass unchanged.
- [ ] **Step 4: Run** `dotnet test tests/ApexRig.Core.Tests` and `tests/ApexRig.Integration` — Expected: PASS.
- [ ] **Step 5: Commit** `refactor(deep-clean): vendor rule (NVIDIA unchanged) and AMD rule`

### Task 6: Deep clean finish step, AMD launch and iGPU guard

**Files:**
- Create: `src/ApexRig.Core/NvidiaDriver/DeepClean/DeepCleanFinish.cs` (`IDeepCleanFinish`, `NvidiaFinish`), `src/ApexRig.Core/AmdDriver/AmdDeepCleanFinish.cs`
- Modify: `DeepCleanRunner.cs`, `DeepCleanPreflight.cs`, `src/ApexRig.App/Hosting.cs`, `src/ApexRig.App/Nvidia/DeepCleanSupport.cs` (plumbing only)
- Test: `tests/ApexRig.Core.Tests/NvidiaDriver/DeepCleanRunnerTests.cs` (existing, plumbing), `tests/ApexRig.Core.Tests/AmdDriver/AmdDeepCleanTests.cs`

**Interfaces:**
- Produces:
  - `public interface IDeepCleanFinish { DeepCleanVendor Vendor { get; } bool Verify(string extracted); Task<(bool Ok, bool Reboot, string Message)> InstallAsync(DeepCleanState state, CancellationToken ct); string BasicDisplay { get; } }` — `NvidiaFinish` wraps today's code (installer, signature, shader caches; message texts unchanged).
  - `DeepCleanRunner(ISafeBoot, IDeepCleanService, IDeepCleanPlatform, IReadOnlyList<IDeepCleanFinish> finishes, IJournal, TimeProvider, string? installedExe = null)` — picks the finish by `state.Vendor`; NVIDIA's uninstall-entry step runs only for NVIDIA. A state whose vendor has no registered finish → stops like an unreadable state (Safe Mode off, service removed).
  - `DeepCleanPreflight.Launch(DeepCleanRequest request, Func<bool> askBitLocker, string appExe, bool portable)` with `public sealed record DeepCleanRequest(DeepCleanVendorKind Vendor, string ReleaseVersion, IReadOnlyList<string> Keep, string WorkFolder, string Extracted)`; today's `Launch(DriverPlan, …)` maps to it (NVIDIA).
  - `AmdDeepCleanFinish(IAmdSignature, IPnpUtil)` — `Verify` re-checks the INF folder's `.cat`; `InstallAsync` = `AddDriver` on the INF recorded in `state.Keep[0]` (path inside `ExtractedPath`, re-checked).
  - `AmdDriverPipeline.DeepCleanAsync(AmdPrepared p, AmdCard card, IReadOnlyList<AmdCard> allCards, …)` — refuses when `!AmdDriverSwitch.DeepCleanEnabled`, and when another present AMD display card's hardware id isn't in the package INF ("Your PC has another AMD graphics device this driver doesn't support; a deep clean would leave it without a driver.").

- [ ] **Step 1: Failing tests:** runner with an AMD state → AMD finish called, NVIDIA uninstall step skipped, devices/drivers chosen by the AMD rule; state vendor with no finish → stops safely; NVIDIA runner tests unchanged except construction; AMD deep clean refused with switch off; refused with an unsupported iGPU; allowed (fakes, switch on) when every AMD display device is supported.
- [ ] **Step 2: Run** `dotnet test tests/ApexRig.Core.Tests` — Expected: FAIL.
- [ ] **Step 3: Implement.** The deep-clean service entry point (`--deep-clean` in `Program.cs` / `DeepCleanServiceHost`) registers both finishes.
- [ ] **Step 4: Run** `dotnet test tests/ApexRig.Core.Tests` and `tests/ApexRig.App.Tests` — Expected: PASS.
- [ ] **Step 5: Commit** `feat(deep-clean): vendor finish step and AMD deep clean (switched off)`

### Task 7: Driver tab UI

**Files:**
- Create: `src/ApexRig.App/Amd/AmdDriverViewModel.cs`
- Modify: `src/ApexRig.App/Pages/AmdPage.xaml(.cs)` (Driver tab, lookup on first open), `src/ApexRig.App/Pages/PageRegistrations.cs`, `src/ApexRig.App/Hosting.cs`, `src/ApexRig.App/DebugFakeAmd.cs` (fake card)
- Test: `tests/ApexRig.App.Tests/Amd/AmdDriverViewModelTests.cs`

**Interfaces:**
- Consumes: Tasks 1–6. Lookup HTTP via an `IAmdDriverLookup { Task<AmdRelease?> NewestAsync(CancellationToken) }` (Windows impl fetches the drivers page with a browser-like `User-Agent` and returns `AmdDriverPage.Parse`, never throws for network problems; null → message "Couldn't find the driver on AMD's site. Download it from amd.com and use 'Use a file I downloaded'.").
- Produces: `AmdDriverViewModel` with `Card`, `InstalledVersion`, `Release`, `WorkFolder`, `Log`, `Prepared`, `ComparisonText`, `InstallEnabled` (= switch), `InstallWarning` (exact Global Constraints copy, non-null when off), `DriverOnlyAdlxWarning` (non-null when `Prepared.HasAdlx` false), commands `FindNewest`, `UseLocalFile`, `Prepare`, `OpenAmdInstaller`, `InstallDriverOnly`, `InstallClean`, `DeepClean` — the three install commands refuse with `InstallWarning` when the switch is off, even when executed directly.

- [ ] **Step 1: Failing tests:** switch off → `InstallWarning` set, executing `InstallDriverOnlyCommand` stages/calls nothing (fake pipeline records no install); `OpenAmdInstaller` disabled until `Prepared` exists; `UseLocalFile` runs `PrepareAsync` with the local file; wrong-card message surfaced; comparison text "Newer than yours" / "Same as yours" / "Older than yours"; ADLX warning shown when missing.
- [ ] **Step 2: Run** `dotnet test tests/ApexRig.App.Tests` — Expected: FAIL.
- [ ] **Step 3: Implement** (layout like NVIDIA's Driver tab; install box with the warning `InfoBar` above disabled buttons).
- [ ] **Step 4: Run** — Expected: PASS.
- [ ] **Step 5: Commit** `feat(app): AMD Driver tab`

### Task 8: Version, docs, verification

**Files:** `Directory.Build.props` (0.10.0), `tests/ApexRig.App.Tests/SelfTestTests.cs` (pin "0.10.0"), `README.md` (AMD bullet: Driver tab; install switched off until tested), `src/ApexRig.App/SelfTest.cs` (resolve `AmdDriverViewModel`).

- [ ] **Step 1:** Bump and document. Add a hardware checklist section to the spec's end: pnputil install works and card runs; INF folder layout; `.cat` signer is AMD (if it's Microsoft WHQL, clean/deep clean remove nothing — fails safe, then the rule needs the WHQL case); ADLX present after driver-only; AMD service names.
- [ ] **Step 2:** `dotnet build -c Release` → 0 warnings; `dotnet test` → all pass.
- [ ] **Step 3:** `pwsh -NoProfile -File tools/Build-Release.ps1 -Version 0.10.0 -SkipTests -OutDir <scratchpad>\rel0100` → self-test PASS on both layouts.
- [ ] **Step 4:** Screenshots via `tools/Capture-Screens.ps1 -Pages AMD -Tab Driver` with `APEXRIG_FAKE_AMD=1`.
- [ ] **Step 5: Commit** `chore: version 0.10.0`
