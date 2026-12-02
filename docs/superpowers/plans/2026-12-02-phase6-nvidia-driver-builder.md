# Phase 6: NVIDIA Driver Builder Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A Driver tab on the NVIDIA page that downloads an NVIDIA-signed driver, strips the components the user doesn't want, and installs it silently, falling back to "install all, then remove extras" when the slim install is refused.

**Architecture:** Pure logic in `ApexRig.Core/NvidiaDriver` (lookup parsing, `.nvi` component graph, strip/validate, the pipeline state machine over interfaces); Windows effects in `ApexRig.Windows/NvidiaDriver` (HTTP download, WinVerifyTrust, embedded `7za.exe` extraction, setup.exe and NVIDIA uninstall runners); a `DriverViewModel` + tab on the existing NVIDIA page.

**Tech Stack:** .NET 10, WPF + WPF-UI, xunit.v3 + Shouldly, 7-Zip `7za.exe` (LGPL, embedded).

**Spec:** `docs/superpowers/specs/2026-12-02-phase6-nvidia-driver-builder-design.md`

## Global Constraints

- Lookup: `https://gfwsl.geforce.com/services_toolkit/services/com/nvidia/services/AjaxDriverService.php?func=DriverManualLookup&pfid=<pfid>&osID=135&languageCode=1033&beta=0&isWHQL=1&dltype=-1&dch=1&upCRD=<0 Game Ready|1 Studio>&qnf=0&sort1=0&numberOfResults=10`; product ids from `https://www.nvidia.com/Download/API/lookupValueSearch.aspx?TypeID=3`. Responses capped at 2 MB.
- Download URLs must be `https` with host ending in `.download.nvidia.com` — checked on the lookup result **and** on the final URL after redirects. Package size cap 2 GB.
- Package must pass WinVerifyTrust and the signer certificate's `O=` must be `NVIDIA Corporation`. setup.exe and NVI2\NVI2.dll are verified again immediately before launch.
- Working folder: ≥ 6 GB free, made admin-only (`SecureDirectory.EnsureAdminOnly`), default = fixed drive with most free space, `<drive>\ApexRig-NvidiaDriver\<version>`.
- `7za.exe` (7-Zip 24.09 extra, x64) embedded as a resource, written into the working folder, SHA-256 checked against a constant before every run.
- Never modify anything inside the `Display.Driver` folder; Display.Driver can't be deselected.
- Installer: `setup.exe -s -n` (silent, no reboot); exit code 0 = success, 1 = success + reboot needed (treat as success, tell the user); any other code = failure → offer fallback.
- Fallback uninstalls run only uninstall strings from `HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{B2FE1952-0186-46C3-BAEC-A80AA35AC5B8}_<Package>` whose command is `RunDll32.EXE` + a path under `%ProgramFiles%\NVIDIA Corporation\Installer2\` ending `NVI2.DLL`, with `-silent` appended.
- Install is Critical: restore point first (same overrides as Critical tweaks); a `JournalKind.Note` entry records "NVIDIA driver <ver> installed (<slim|full fallback>; removed: …)" with recovery text.
- Commits: no `Co-Authored-By` trailer; noreply author email.

## Review Focus

1. **A lookup or redirect pointing off NVIDIA's download host** → refused before any byte is written. Pinned in Task 3 and Task 4.
2. **A package not signed by NVIDIA, or swapped after verification** (TOCTOU in the working folder) → nothing runs. Pinned in Task 4 (`Reverifies_before_launch`).
3. **Disk fills or the user cancels mid-download/extract** → pipeline stops, partial files removed, clear message, current driver untouched. Pinned in Task 5.
4. **A deselected component that a kept one requires** → closure turns it back on (shown); validation catches any manifest file left missing. Pinned in Tasks 1–2.
5. **Installer exits with a failure code** → plain message with the NVIDIA log path, fallback offered, nothing journaled as installed. Pinned in Task 5.

---

### Task 0: Component reference

**Files:** Create `catalog/nvidia-driver-components.yaml`, `src/ApexRig.Core/NvidiaDriver/ComponentReference.cs` (embedded `reference/nvidia-driver-components.yaml`, excluded from the tweak glob). Test: `tests/ApexRig.Catalog.Tests/DriverComponentsTests.cs`.

**Interfaces — Produces:** `public enum HardwareNeed { None, NvidiaHdAudio, NvidiaUsbC, Laptop }`; `public sealed record ComponentInfo(string Package, string Title, string Description, string WithoutIt, bool DefaultOn, bool Required, HardwareNeed Needs)`; `ComponentReference.LoadEmbedded()`, `LoadFromYaml(file, yaml)`, `Find(string package)`.

Entries (package names from the spike): `Display.Driver` (required), `Display.NvApp.NvCPL` "NVIDIA Control Panel" (on), `Display.PhysX` (on), `HDAudio.Driver` (on, NvidiaHdAudio), `USBC` (on, NvidiaUsbC), `NVPCF` (on, Laptop), `Display.NvApp` (off), `ShadowPlay` (off), `NvTelemetry` (off), `FrameViewSdk` (off), `NvDLISR` (off), `VirtualAudio.Driver` (off). Hidden support packages (NvContainer.*, MessageBus, NvBackend, NvPlugin.Watchdog, MSVCRuntime2019) are not listed; they follow the closure.

- [ ] Failing tests: `Loads_entries_with_unique_packages`; `Display_driver_is_required_and_on`; `Every_entry_explains_what_you_lose`; `Unknown_key_rejected_with_line` → implement → `dotnet test --project tests/ApexRig.Catalog.Tests` PASS → commit `content(nvidia-driver): component reference`.

---

### Task 1: Package components and dependency closure

**Files:** Create `src/ApexRig.Core/NvidiaDriver/PackageComponents.cs`, fixture builder `tests/ApexRig.Core.Tests/NvidiaDriver/FixturePackage.cs`. Test: `tests/ApexRig.Core.Tests/NvidiaDriver/PackageComponentsTests.cs`.

**Interfaces — Produces:** `public sealed record PackageComponent(string Name, string Folder /* relative top-level folder */, bool Hidden, IReadOnlyList<string> Requires, IReadOnlyList<string> ManifestFiles)`; `public static class PackageComponents { IReadOnlyList<PackageComponent> Read(string root); IReadOnlySet<string> Close(IReadOnlyList<PackageComponent> all, IEnumerable<string> wanted); }` — `Read` parses every `*.nvi` (depth ≤ 2) as XML with DTD processing prohibited; `${{…}}` names are skipped; `Close` adds every transitive `requires` and always includes `Display.Driver`. `FixturePackage.Create(dir)` writes a miniature package mirroring the spike's graph (Display.Driver, NvApp → NvTelemetry/ShadowPlay/…, NvCPL → NvContainer.Session/LocalSystem, PhysX, HDAudio) with `setup.cfg` and dummy manifest files.

- [ ] Failing tests: `Reads_components_and_requires`; `Close_adds_requirements_transitively` (`{Display.NvApp.NvCPL}` → includes `NvContainer.Session`, `NvContainer.LocalSystem`, `Display.Driver`); `Close_always_keeps_display_driver`; `Wanting_app_pulls_telemetry_and_shadowplay`; `Malformed_nvi_is_reported_not_crashing` (returns an error list); `Dtd_in_nvi_is_rejected` → implement → PASS → commit `feat(core): NVIDIA package components`.

---

### Task 2: Strip and validate

**Files:** Create `src/ApexRig.Core/NvidiaDriver/PackageStripper.cs`. Test: `tests/ApexRig.Core.Tests/NvidiaDriver/PackageStripperTests.cs`.

**Interfaces — Produces:** `public sealed record StripResult(IReadOnlyList<string> Removed, IReadOnlyList<string> Problems)`; `public static class PackageStripper { StripResult Strip(string root, IReadOnlySet<string> keep); IReadOnlyList<string> Validate(string root); }` — Strip deletes the top-level folder of each component not in `keep` only when **every** component in that folder is unkept (folders like NvContainer hold several), removes `<package … package="X"/>` dependency elements naming removed packages from remaining `.nvi` files and `setup.cfg`, and refuses (Problems) to touch `Display.Driver`. Validate re-reads all components and lists any manifest `<file name>` (without `${{` or wildcards) missing on disk and any `requires` naming an absent package.

- [ ] Failing tests: `Strip_removes_unkept_folders_and_references`; `Shared_folder_kept_while_any_component_in_it_is_kept`; `Display_driver_folder_never_touched`; `Validate_reports_missing_manifest_file` (delete one dummy file); `Validate_reports_requires_of_removed_package`; `Stripped_fixture_validates_clean` → implement → PASS → commit `feat(core): strip and validate NVIDIA packages`.

---

### Task 3: Driver lookup client

**Files:** Create `src/ApexRig.Core/NvidiaDriver/DriverCatalogClient.cs`. Test: `tests/ApexRig.Core.Tests/NvidiaDriver/DriverCatalogClientTests.cs`, `tests/ApexRig.Integration/DriverLookupTests.cs`.

**Interfaces — Produces:** `public enum DriverBranch { GameReady, Studio }`; `public sealed record DriverRelease(string Version, string Name, Uri Download, long? SizeBytes, DateOnly? Released, DriverBranch Branch)`; `public sealed class DriverCatalogClient(HttpMessageHandler handler, TimeSpan? timeout = null) { Task<int?> FindProductIdAsync(string gpuName, CancellationToken ct); Task<IReadOnlyList<DriverRelease>> ReleasesAsync(int pfid, DriverBranch branch, CancellationToken ct); static bool IsNvidiaDownload(Uri u); }`. GPU name match is case-insensitive exact on `<Name>` (strip a leading "NVIDIA "). Names URL-decoded. Size parsed from e.g. "1.04 GB".

- [ ] Failing tests (fake handler): `Finds_pfid_for_exact_gpu_name` (fixture XML with "GeForce RTX 5080 Laptop GPU" → 1074; "NVIDIA GeForce RTX 5080 Laptop GPU" also 1074); `Parses_releases_newest_first`; `Rejects_non_nvidia_download_urls` **(Review Focus 1:** `http://us.download.nvidia.com/…`, `https://evil.example/…`, `https://download.nvidia.com.evil.example/…`**)** dropped from results; `Oversized_or_malformed_response_returns_empty_with_no_exception`; `Studio_branch_sets_upCRD_1` (request URL). Integration (`Gate.Vm`): `Live_lookup_finds_this_gpus_driver` (uses the Win32_VideoController NVIDIA name; ≥1 release; URL passes `IsNvidiaDownload`) → implement → PASS → commit `feat(core): NVIDIA driver lookup`.

---

### Task 4: Windows effects — download, verify, extract, run

**Files:** Create `src/ApexRig.Windows/NvidiaDriver/{DriverDownloader.cs, NvidiaSignature.cs, SevenZip.cs, DriverInstaller.cs}`, embed `src/ApexRig.Windows/NvidiaDriver/7za.exe` + `THIRD-PARTY-NOTICES.txt` entry (7-Zip, LGPL-2.1, Igor Pavlov; source at 7-zip.org). Core interfaces in `src/ApexRig.Core/NvidiaDriver/DriverPlatform.cs`. Test: `tests/ApexRig.Integration/DriverPlatformTests.cs`, `tests/ApexRig.Core.Tests/NvidiaDriver/SevenZipPinTests.cs`.

**Interfaces — Produces (Core):**
- `IDriverDownloader { Task DownloadAsync(Uri url, string file, IProgress<double> progress, CancellationToken ct); }` (throws `InvalidOperationException` on non-NVIDIA final URL or > 2 GB);
- `INvidiaSignature { bool IsSignedByNvidia(string file); }`;
- `IPackageExtractor { Task ExtractAsync(string package, string destination, CancellationToken ct); }`;
- `IDriverInstaller { Task<int> InstallAsync(string root, CancellationToken ct); IReadOnlyList<string> InstalledPackages(); Task<bool> UninstallAsync(string package, CancellationToken ct); string LogFolder { get; } }`;
- `IDiskSpace { long FreeBytes(string path); IReadOnlyList<string> FixedDrives(); }`.

7za: download `7z2409-extra.7z` from `https://www.7-zip.org/a/7z2409-extra.7z` once (maintainer step, fresh empty scratch folder), extract `x64/7za.exe`, record its SHA-256 as `SevenZip.ExpectedSha256`, commit the exe + `License.txt`.

- [ ] Steps: failing tests `Embedded_7za_matches_pinned_hash` (unit) and integration (`Gate.Vm`): `Signature_accepts_nvidia_and_rejects_others` (spike package under `E:\ApexRig-spike\download` if present → true; `notepad.exe` → false; a copy with one byte flipped → false); `Extract_small_archive` (7za a/x round trip in temp); `Installed_packages_listed_from_registry` (this PC: contains `Display.Driver`); `Downloader_refuses_non_nvidia_url` → implement → PASS → commit `feat(windows): NVIDIA driver download, verify, extract and install runners`.

---

### Task 5: Build pipeline

**Files:** Create `src/ApexRig.Core/NvidiaDriver/DriverBuildPipeline.cs`, add `JournalKind.Note` (journal + History display, never revertible). Test: `tests/ApexRig.Core.Tests/NvidiaDriver/DriverBuildPipelineTests.cs` (fakes for every interface; FixturePackage as the "extracted" content).

**Interfaces — Produces:** `public enum DriverStep { CheckSpace, Download, Verify, Extract, Strip, Validate, Reverify, RestorePoint, Install, Done, Failed, Cancelled }`; `public sealed record DriverPlan(DriverRelease Release, IReadOnlySet<string> Keep, string WorkFolder, RestorePointChoice RestorePoint)`; `public sealed record DriverResult(bool Success, bool RebootNeeded, bool OfferFallback, string Message, IReadOnlyList<string> Removed)`; `public sealed class DriverBuildPipeline(IDriverDownloader, INvidiaSignature, IPackageExtractor, IDriverInstaller, IDiskSpace, IRestorePoints, IJournal, Action<string> secureFolder /* SecureDirectory.EnsureAdminOnly in the app */) { event Action<DriverStep, string>? Progress; Task<DriverResult> RunAsync(DriverPlan plan, CancellationToken ct); Task<DriverResult> RunFallbackAsync(DriverPlan plan, CancellationToken ct); }`.

- [ ] Failing tests: `Happy_path_runs_steps_in_order_and_journals_note`; `Not_enough_space_fails_before_download` (5.9 GB); `Unsigned_package_never_extracted` **(Review Focus 2)**; `Swapped_setup_after_extract_never_runs` (signature fake flips false for setup.exe at Reverify); `Cancel_during_download_removes_partial_and_reports_cancelled` **(Review Focus 3)**; `Restore_point_failure_stops_unless_overridden`; `Installer_failure_offers_fallback_and_journals_nothing` **(Review Focus 5)**; `Exit_code_1_is_success_with_reboot`; `Fallback_installs_full_then_uninstalls_unkept_in_reverse_dependency_order`; `Validation_problem_stops_before_install` → implement → PASS → commit `feat(core): NVIDIA driver build pipeline`.

---

### Task 6: Driver view model

**Files:** Create `src/ApexRig.App/Nvidia/DriverViewModel.cs`, `ComponentRow.cs`. Wire DI. Test: `tests/ApexRig.App.Tests/Nvidia/DriverViewModelTests.cs`.

**Interfaces — Produces:** `DriverViewModel(INvidiaDrs drs, DriverCatalogClient catalog, DriverBuildPipeline pipeline, IDeviceInventory devices, ILiveConditions conditions, IDiskSpace disk, SettingsStore settings, DialogService dialogs)` with `GpuName`, `CurrentVersion`, `Branch`, `Releases`, `SelectedRelease`, `Components` (rows: Title, Description, WithoutIt, IsOn, IsRequired, PulledInBy text), `WorkFolder` (+ `FreeSpaceText`, `HasEnoughSpace`), `Steps`/`CurrentStep`/`Log`, `CanBuild` (= Advanced mode && release && space && !running), commands `LoadReleasesCommand`, `BrowseFolderCommand`, `BuildCommand` (Critical confirmation via the same dialog ApplyFlow uses, restore-point choice), `CancelCommand`, `FallbackCommand`, `DeleteWorkFolderCommand`.
- Defaults from Task 0 + hardware: HD Audio on if an NVIDIA (`VEN_10DE`) PCI device with class 0x0403 exists, USB-C if class 0x0C03 NVIDIA device, NVPCF if `power.isLaptop`; otherwise those rows are hidden.
- Toggling a row recomputes the closure; rows turned on only because something needs them show "Needed by NVIDIA App" etc.

- [ ] Failing tests: `Defaults_match_reference_and_hardware`; `Turning_on_app_pulls_in_telemetry_and_shows_why`; `Display_driver_cannot_be_turned_off`; `Build_disabled_without_advanced_or_space`; `Build_runs_pipeline_and_shows_steps`; `Failure_offers_fallback_button`; `Default_work_folder_is_drive_with_most_space` → implement → PASS → commit `feat(app): NVIDIA driver builder view model`.

---

### Task 7: Driver tab

**Files:** Modify `src/ApexRig.App/Pages/NvidiaPage.xaml(.cs)` — add a fourth tab **Driver**.
- [ ] Layout: header (GPU, current version, branch toggle, release list with date and size), component checklist (title, explanation, "without it" line, pulled-in note), folder picker with free space, Critical warning text ("Replaces your graphics driver. A restore point is made first. If something goes wrong: Device Manager → Display adapters → roll back, or restore the point."), Build/Cancel, step list with progress and a log box, fallback and delete-folder buttons after the run.
- [ ] `dotnet test` the App project → PASS; `Capture-Screens.ps1 -Pages NVIDIA` + switch to Driver tab (add `-Tab` support or capture manually) → review; commit `feat(app): NVIDIA driver tab`.

---

### Task 8: Final verification

- [ ] Release build 0 warnings; full suite 0 failed; `Build-Release.ps1 -SkipTests` locally → selftest still passes (7za embedded in both layouts); integration lookup test passes.
- [ ] Version `0.6.0`; README NVIDIA bullet mentions the driver builder.
- [ ] **Manual (owner, elevated, real PC):** slim install of the newest driver with defaults → driver works, Programs list has no NVIDIA App/telemetry; History shows the note. Fallback path: on a VM with an NVIDIA GPU (or by running the fallback directly from the Driver tab after a slim install), check it installs the full package and then removes the unchecked components silently; a real installer failure can't be forced safely on the owner's PC.
