# ApexRig-Control — Phase 7: NVIDIA Clean Install

Builds on Phase 6 (`2026-12-02-phase6-nvidia-driver-builder-design.md`) and the main spec (§7.8 NVIDIA driver builder,
"options such as clean install").

## 1. Intent

When a new NVIDIA driver goes on, nothing left over from the old one (settings, extras, caches, old driver packages)
should be able to affect it. The owner's words: "the ability to perform a clean install so it does not have any
leftovers that may do something to the new install."

## 2. Findings (2026-12-02, package 621.47, read-only)

- NVIDIA's package **does** support a clean install. `setup.cfg` `<options>` maps `<bool name="clean"
  property="CleanInstall"/>`, and `Display.Driver/DisplayDriver.nvi` runs `CheckIfCleanInstall`, then (when
  `IsCleanInstall`) deletes the NGX/DLSS model caches under `%ProgramData%\NVIDIA\NGX\models\…`. The Control Panel
  package removes a user-installed NVCPL appx when `Global:CleanInstall`. The command-line form is believed to be
  `setup.exe -clean` (option names become `-<name>`, like `-s`/`-n`); **unproven until the first VM run** (§9).
  Phase 6's "no `-clean` string" note looked only inside NVI2.dll.
- NVIDIA's clean install resets the driver's profile database to defaults. It does **not** uninstall NVIDIA
  components that were installed earlier but aren't in the new package (e.g. an NVIDIA App from an old full install).
- ApexRig's NVIDIA profile changes are dynamic tweaks with ids `nvidia.<profile hash>.<setting id>` whose journal
  `Before` entries stay "revertible" until a matching `Reverted` entry exists (`JournalQueries.RevertibleBefores`).
- The app always runs elevated (`requireAdministrator`); the portable exe can live in a user-writable folder.

## 3. Goals

- **Install type** on the Driver tab, chosen before Download:
  - **Clean install** (default): NVIDIA's clean install plus ApexRig's extra cleanup (§5.1).
  - **Keep my settings**: today's Phase 6 behaviour (upgrade over the current driver).
  - **Deep clean first** (checkbox, off by default, only with Clean install): removes every NVIDIA driver, component,
    service, folder and setting from Windows in Safe Mode, then installs clean (§5.2). Critical.
- History records which kind of install happened, and NVIDIA profile changes cleared by a clean install stop being
  revertible.
- Works with the slim (stripped) install and with the fallback (full install, then remove extras).

## 4. Non-goals and anti-goals

- **Non-goals:** AMD/Intel driver removal; cleaning other GPU vendors' leftovers; removing NVIDIA drivers for
  devices other than the GPU's display, HD Audio, USB-C/PPC and NVPCF functions (e.g. NVIDIA network/storage drivers on
  old boards); scheduling or automatic re-runs; Windows Update driver-blocking policy changes.
- **Anti-goals (failure even if it "works"):**
  - The PC left stuck booting into Safe Mode, or at a BitLocker recovery screen the user wasn't warned about.
  - Running anything during the restarts from a location a standard user could have replaced.
  - Running any executable that isn't NVIDIA-signed, Windows' own (`pnputil`, `bcdedit`, `manage-bde`, `shutdown`,
    `sc`) or ApexRig's own copy; downloading anything from anywhere but NVIDIA.
  - Deleting non-NVIDIA driver packages, or NVIDIA folders/keys outside a fixed allowlist.
  - "Revert" in History writing old NVIDIA profile values over a freshly reset driver.

## 5. Behaviour

### 5.1 Clean install (A)

Runs inside the existing pipeline, after `RestorePoint` and before/around `Install`:

1. **Remove old extras** (new step `RemoveOld`, before `Reverify`/`Install`): for every NVIDIA package listed by
   `IDriverInstaller.InstalledPackages()` that is **not** in the plan's closed `Keep` set and is not `Display.Driver`,
   uninstall it with the existing validated uninstaller (dependents first, `DriverBuildPipeline.UninstallOrder`).
   A failed uninstall is logged and the install continues (the new package's own install/clean logic still runs);
   the result message lists what couldn't be removed.
2. **Install with `-clean`**: `setup.exe -s -n -clean`. Exit codes as Phase 6 (0, 1 = reboot needed, other = failure →
   fallback offered; the fallback keeps the chosen install type).
3. **Clear shader caches** after a successful install: `DXCache`, `GLCache` and `OptixCache` under the **signed-in
   user's** `%LOCALAPPDATA%\NVIDIA\` (resolved from `IInteractiveUserResolver`, not the elevated account) and
   `%ProgramData%\NVIDIA Corporation\NV_Cache`. Missing folders are fine; locked files are skipped and reported.
   Games rebuild these on first launch.
4. **Clear ApexRig's NVIDIA profile changes** from History, with no journal format change: in a batch of its own
   (`BatchStarted` detail `NVIDIA clean install: settings reset`), journal for every revertible `Before` of every
   `nvidia.*` tweak a `Reverted` entry with `TweakId`, `ActionIndex` and **Detail = that Before's batch id** (the
   format `RevertibleBefores` already matches), then `BatchCompleted`. History labels a batch whose `BatchStarted`
   detail starts with `NVIDIA clean install` as **"Cleared by clean install"** (not "Undo") with no Revert button.
   The install `Note` says "(clean; removed: …; NVIDIA settings reset to defaults)".
5. **If `-clean` isn't accepted** (§9 proof): Clean install still resets NVIDIA settings by calling NvAPI
   `NvAPI_DRS_RestoreAllDefaults` through the existing DRS session after the install, plus steps 1, 3 and 4. The
   package's `setup.cfg` options are never edited. The user-facing wording stays true either way.

"Keep my settings" skips 1, 3 and 4 and installs without `-clean`.

### 5.2 Deep clean (C)

Opt-in checkbox; Critical tier (hold-to-confirm dialog listing the worst case below); off by default every time the
tab opens.

**Worst case shown to the user:** the PC restarts twice, once into Safe Mode with a basic display; if the final
install fails, Windows runs on its basic display driver (low resolution, no games) until a driver is installed; Roll
Back Driver is no longer available — recovery is the restore point, or running ApexRig's Driver tab again.

**Preflight (normal Windows, before anything changes):**
- Package downloaded, signature-verified, extracted, stripped and validated (the normal pipeline up to `Validate`).
- Refused on a laptop running on battery (`power.onBattery`).
- Refused if a restart is already pending (Windows Update / CBS / PendingFileRenameOperations).
- **BitLocker:** if the system drive is protected, ask permission to suspend protection for 2 restarts
  (`manage-bde -protectors -disable C: -RebootCount 2`); declining cancels the deep clean.
- Restore point (same Critical rules and overrides as Phase 6).
- **Staging (admin-only):** copy ApexRig's own exe (portable: the single exe; installed: it already lives in admin-only
  Program Files and is used in place) and a state file into the work folder (already `SecureDirectory.EnsureAdminOnly`).
  The state file holds: plan (release, keep set, work folder), install type, batch id, stage, and the path of the
  verified extracted package.
- Register the **deep-clean boot service** (below), set `bcdedit /set {current} safeboot minimal`, journal the stage,
  restart.

**How ApexRig runs across the restarts — no logon needed.** RunOnce was rejected: it only runs when an
administrator logs on, raises a UAC prompt in normal Windows, and Safe Mode often refuses Windows Hello PINs, which
could leave a PIN-only user stuck in Safe Mode. Instead, ApexRig registers a temporary Windows service
`ApexRigDeepClean` (own-process, start = automatic, runs as LocalSystem, binary = the staged exe with
`--driver-deep-clean-service "<state file>"`) and adds it to
`HKLM\SYSTEM\CurrentControlSet\Control\SafeBoot\Minimal\ApexRigDeepClean` (value `Service`) so it starts in
Safe Mode. It runs at boot before anyone logs on, in Safe Mode and in normal Windows alike. Its last action deletes
itself (service + SafeBoot key). The service writes progress to the state file; a user-visible window is shown by the
app when someone opens it (and Windows' own sign-in screen appears normally meanwhile).

**Safe Mode stage (service, no UI):**
1. **First action, before anything else:** `bcdedit /deletevalue {current} safeboot`. From this point the next
   restart is a normal one whatever happens.
2. Uninstall every NVIDIA package in the Uninstall registry (`{B2FE1952-…}_*`, validated as in Phase 6).
3. For each present NVIDIA device of class Display, Media (HD Audio function), USB (USB-C/PPC) and the NVPCF device
   (`VEN_10DE` / `ACPI\NVDA*`): `pnputil /remove-device <id>`.
4. For every driver-store package whose provider is NVIDIA and whose class is Display, Media, USB, System (NVPCF) or
   SoftwareComponent: `pnputil /delete-driver oemNN.inf /uninstall /force`. Inventory comes from
   `pnputil /enum-drivers` (parsed) or SetupAPI; packages are matched by provider "NVIDIA" **and** an NVIDIA-signed
   catalog, never by name alone.
5. Stop and delete leftover NVIDIA services from a fixed allowlist (e.g. `NVDisplay.ContainerLocalSystem`,
   `NvContainerLocalSystem`, `NvTelemetryContainer`, `FvSvc`, `nvlddmkm` service key only if its driver package is gone).
6. Delete a fixed allowlist of folders (`%ProgramFiles%\NVIDIA Corporation`, `%ProgramFiles(x86)%\NVIDIA Corporation`,
   `%ProgramData%\NVIDIA Corporation`, `%ProgramData%\NVIDIA`, each user profile's `%LOCALAPPDATA%\NVIDIA` and
   `%LOCALAPPDATA%\NVIDIA Corporation`) and registry keys (`HKLM\SOFTWARE\NVIDIA Corporation`,
   `HKLM\SOFTWARE\WOW6432Node\NVIDIA Corporation`, each loaded user hive's `Software\NVIDIA Corporation`). Never
   follow reparse points; skip and report anything locked.
7. Write the stage, restart (`shutdown /r /t 0`). The service stays registered and runs again in normal Windows.

Each step writes the state file and the journal before it starts.

**Interrupted Safe Mode stage (power cut, crash):** because `safeboot` was cleared first, the next boot is normal
Windows and the still-registered service runs again. It never re-enters Safe Mode (no Safe Mode loops, and the
BitLocker suspension only needs 2 restarts). It finishes the remaining removal steps in normal Windows (driver
packages still in use are deleted with `pnputil /delete-driver /uninstall /force`, which Windows completes; locked
files are reported), then continues with the install stage below, and the result lists anything that couldn't be
removed.

**Normal Windows stage (service, state = installing):** re-verify setup.exe and NVI2.dll signatures (they sat on
disk across two restarts), install with `-s -n -clean` (as LocalSystem, the way managed deployments run NVIDIA's silent install), clear
caches for every user profile and History as in §5.1, journal the `Note` ("(deep clean; …)"), write the final state,
remove the service and its SafeBoot key, and delete the staged exe copy last (scheduled with
`MoveFileEx(…, MOVEFILE_DELAY_UNTIL_REBOOT)` since it is the running binary). The next time ApexRig opens, the Driver
tab shows the result with the step list, the NVIDIA log path on failure, and what to do next. If the install fails: Windows' basic display driver is
running; the result says so and offers to retry the install or run the fallback (full package) directly.

**Escape hatches:**
- If the service doesn't start in Safe Mode (service or exe removed by something else), Safe Mode is still on for the
  next boot. The
  BitLocker-suspension and restore-point dialogs say how to leave it: run `bcdedit /deletevalue {current} safeboot` in
  an admin Command Prompt, or `msconfig` → Boot → untick Safe boot. The Critical dialog shows the same text.
- On every normal start, ApexRig checks for an unfinished deep-clean state file and shows a banner on the Driver tab
  with the stage and a "Finish" / "Abandon" choice.

## 6. Approaches considered

| | Approach | Trade-offs |
|---|---|---|
| **A (chosen, default)** | NVIDIA's `-clean` + uninstall old extras + clear caches | NVIDIA-supported, low risk, keeps Roll Back Driver; leaves old driver packages in the driver store. |
| B | A + delete old driver-store packages in normal Windows | Slightly cleaner; removes Roll Back Driver, the recovery the app points to. Rejected. |
| **C (chosen, opt-in)** | Safe Mode removal of everything NVIDIA, then A | Most thorough; two restarts, Safe Mode and BitLocker risks; Roll Back Driver gone. |

For C, two ways were weighed: **ApexRig does the removal itself (chosen, owner left the call to Claude)** vs
**downloading and running Display Driver Uninstaller (DDU)**. DDU is proven, but isn't NVIDIA-signed and would be
downloaded from a third party, breaking two Phase 6 safety rules, and ApexRig would depend on its command-line options.

## 7. Architecture

- **Core:** `DriverInstallType { Clean, KeepSettings }` + `bool DeepClean` on `DriverPlan`; new `DriverStep`s
  `RemoveOld`, `ClearCaches`; `IDriverInstaller.InstallAsync(root, clean, ct)`; `DeepCleanState` record + JSON
  (strict, size-capped, in the admin-only work folder); `DeepCleanPlanner` (pure: which devices, driver packages,
  services, folders and keys to remove, from inventories); `NvidiaHistory.ClearProfileChanges(journal)`.
- **Windows:** `DeepCleanService` (register/unregister + SafeBoot\Minimal key; the exe's service entry point uses
  `System.ServiceProcess`), `DriverStore` (enumerate NVIDIA driver packages with provider + signer, delete), `DeviceRemover`
  (`pnputil /remove-device`), `SafeBoot` (bcdedit set/delete), `BitLockerSuspend`
  (manage-bde, status), `PendingRestart` check, `NvidiaLeftovers` (services, folders, keys; allowlist only).
- **App:** Driver tab install-type radio + deep-clean checkbox and Critical confirmation; `--driver-deep-clean-service`
  entry (no UI, runs the stages) in `App.OnStartup`/`Program`; Driver tab result/unfinished-state banner from the state
  file; History label for "Cleared by clean install" batches.

## 8. Constraints

- Everything Phase 6 requires still holds (NVIDIA-only downloads, signature checks, admin-only work folder,
  restore point, journal Note).
- Windows tools are invoked by full path from `%SystemRoot%\System32`, never through `PATH`.
- No change to Windows Update policy, no driver-search settings changes.

## 9. Testing

- **Unit:** install-type defaults and argument lists (`-clean` only for Clean); `RemoveOld` picks only unkept,
  installed packages and never `Display.Driver`; History clearing makes `nvidia.*` befores non-revertible and leaves
  other tweaks alone; `DeepCleanPlanner` from fake inventories (only NVIDIA provider + NVIDIA-signed packages; non-NVIDIA
  and Microsoft basic display untouched; allowlist only); state file round-trip and rejection of tampered/oversized
  files; resume from every stage; the Safe Mode stage clears `safeboot` before any other action (ordering test);
  preflight refusals (battery, pending restart, BitLocker declined).
- **Integration (gated, read-only):** NVIDIA driver-store inventory on this PC; BitLocker status read; pending-restart
  read.
- **Order:** prove `-clean` first. Without an NVIDIA GPU, setup.exe may refuse before reading options, so the proof is
  the first owner run of Clean install on the real PC (Clean install falls back to §5.1 step 5 if needed, so the default
  is never blocked on it). The deep clean ships after its VM round trip.
- **VM (owner or Claude on a VM with an NVIDIA GPU passthrough, or any VM for the Safe Mode/boot-service/bcdedit
  mechanics):** confirm `setup.exe -s -n -clean` is accepted (exit 0/1) and resets profiles; full deep clean round
  trip; power cut (VM reset) during each Safe Mode step → no Safe Mode loop, resume or clear report.
- **Manual (owner, real PC):** clean install from the Driver tab; deep clean once, with BitLocker if enabled.

## 10. Decisions

- Default install type: Clean (A). Deep clean (C): opt-in checkbox, Critical, off every time.
- C is implemented by ApexRig with Windows' own tools (Claude's call, owner delegated it).
- Roll Back Driver is preserved by A and lost by C (stated in C's warning).
- NVIDIA profile changes are marked cleared (not reverted) after any clean install.
- Claude's calls after the builder check: "cleared" is journaled as `Reverted` entries in a labelled batch (no schema
  change); the deep clean runs as a temporary boot-time LocalSystem service registered for Safe Mode (no logon, UAC
  or PIN dependency); an interrupted Safe Mode stage finishes in normal Windows and never re-enters Safe Mode; if
  `-clean` is refused, settings are reset through NvAPI DRS instead of editing `setup.cfg`.
- Claude's calls: refuse C on battery and with a pending restart; ask before suspending BitLocker; stage the exe in
  the admin-only work folder; clear `safeboot` as the first Safe Mode action; allowlists for services, folders, keys.
