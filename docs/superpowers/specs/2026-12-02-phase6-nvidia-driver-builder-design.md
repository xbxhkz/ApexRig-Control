# ApexRig-Control — Phase 6: NVIDIA Driver Builder

Builds on the main spec (`2026-12-01-apexrig-control-design.md` §6.2, §7.8) and the Phase 5 NVIDIA page.

## 1. Intent

Let people install an NVIDIA driver without the parts they don't want (NVIDIA App, telemetry, recording, background
services), like NVCleanInstall, inside ApexRig and with its safety rules: only NVIDIA-signed packages from NVIDIA's
servers, a restore point first, every step explained, and a fallback when the slim install is refused.

## 2. Spike findings (2026-12-02, driver 621.47 for RTX 5080 Laptop GPU; read-only)

- **Lookup:** `https://gfwsl.geforce.com/services_toolkit/services/com/nvidia/services/AjaxDriverService.php?func=DriverManualLookup`
  with `pfid` (product id, from `https://www.nvidia.com/Download/API/lookupValueSearch.aspx?TypeID=3`; RTX 5080
  Laptop GPU = 1074), `osID=135`, `languageCode=1033`, `dch=1`, `isWHQL=1`, `beta=0`, `numberOfResults=N` returns
  version, name, `DownloadURL` (https://us.download.nvidia.com/...), size and release date. `psid` isn't required.
- **Package:** 1.04 GB, Authenticode **Valid**, signer `CN=NVIDIA Corporation`, DigiCert chain, timestamped.
  7-Zip extracts it (3.9 GB, 18 top-level folders).
- **Components** are folders, each with a `.nvi` XML (name, `hidden`, `requires`/`after`/`uninstalls`).
  `setup.cfg` has a `<deselect>` list and a `<manifest>` of core files; setup finds components by scanning folders.
- **No signature or checksum covers `setup.cfg` or the `.nvi` files** in the offline package. The installer engine
  (NVI2.dll) does flag "package tampering" when a manifest lists a missing file, and checks signed checksums only for
  files it downloads at install time (none in this package).
- **Dependencies:** `Display.Driver` requires nothing. `Display.NvApp` requires NvTelemetry, ShadowPlay, NvBackend,
  MessageBus, NvContainer.Session, NvCPL, NvDLISR. NvCPL (Control Panel) requires NvContainer.Session + LocalSystem.
  NvTelemetry is required only by the App and NvBackend.
- **CLI flags seen** in NVI2: `-s`/`-silent`, `-n`, `-i`. No `-clean` string found.
- **Space:** download + extraction ≈ 5 GB. The dev PC's C: had 3.9 GB free.
- **Unproven:** that setup.exe accepts a folder-stripped package. Owner chose to skip the live install test for now.

## 3. Goals

- A **Driver** tab on the NVIDIA page:
  1. Shows the GPU and installed driver version.
  2. Lists available Game Ready and Studio (DCH, WHQL) drivers for this GPU, newest first, with release dates.
  3. The user picks a version, components and a working folder.
  4. ApexRig downloads, verifies, extracts, strips, and installs silently, showing progress and a plain log.
- **Components** with explanations and defaults:
  - Display driver: on, required.
  - NVIDIA Control Panel (and its NvContainer services): on.
  - PhysX: on.
  - NVIDIA App, ShadowPlay/recording, telemetry, FrameView SDK, NvDLISR, App-only containers: off.
  - HD Audio, USB-C, NVPCF: shown only when the PC has matching hardware (from `ListDevices.txt` / device
    inventory), default on when present.
- **Dependency safety:** choices are closed over `requires` — turning one on turns on what it needs (shown), and
  turning off something others need turns those off too (shown). The display driver can't be removed.
- **Fallback (B):** if the slim install fails, ApexRig explains and offers "install the full package, then remove the
  unwanted parts" (NVIDIA's own uninstall entries, silent), with the same component choices.
- **Safety rules:**
  - **Before installing:** a restore point is required (Critical tier, with overrides as for other Critical
    changes). The install is recorded in History, with recovery text: roll back in Device Manager → Display
    adapters, or use the restore point.
  - **Downloads:** HTTPS from `*.download.nvidia.com` only, size-capped at 2 GB, and Authenticode-verified (Valid,
    signer organisation NVIDIA Corporation) before extraction.
  - **Before launch:** setup.exe and NVI2.dll are re-verified right before launch, from a working folder made
    admin-only, so the files can't be swapped between check and run.
  - **Disk space:** the working folder needs at least 6 GB free, checked before downloading. The user can pick any
    drive; the default is the drive with the most free space. The folder is offered for deletion after install.

## 4. Non-goals

- Removing every trace of old drivers (DDU-style clean). The installer's own upgrade path is used.
- Beta/OEM/laptop-vendor drivers, non-DCH, Windows 10.
- Automatic re-runs on new drivers, scheduled updates.
- Editing anything inside the display driver folder (INF/catalogs are Microsoft-signed; never touched).

## 5. Anti-goals

- Running any executable that isn't validly signed by NVIDIA Corporation.
- Leaving a PC without a working display driver without telling the user exactly how to recover.
- Downloading from anywhere but NVIDIA, or shipping NVIDIA binaries.

## 6. Approaches considered

| | Approach | Trade-off |
|---|---|---|
| **A (chosen)** | Strip the package (remove component folders + references), then run NVIDIA's installer silently | Unwanted parts never installed; stripped install not yet proven |
| **B (fallback)** | Install everything, then uninstall the extras | Always works; extras run briefly, may leave tasks/services, NVIDIA can re-add them |
| C | Download + verify, open NVIDIA's own "Custom install" | Simple; doesn't remove telemetry/background services |

Owner picked **A, falling back to B**.

## 7. Design

### 7.1 Core (`ApexRig.Core/NvidiaDriver`)
- `DriverCatalogClient` (lookup; strict JSON parsing, response cap, only `https://*.download.nvidia.com/` URLs accepted).
- `PackageComponents`: parse `.nvi` files → `(Name, Folder, Hidden, Requires[])`; `Close(selection)` dependency
  closure; `Strip(root, keep)` removes folders of unselected components and any `setup.cfg` / `.nvi` manifest
  references to them, then `Validate(root)` checks every remaining manifest file exists (the same check NVI2 does).
- `ComponentReference` YAML: friendly names, explanations, defaults, hardware conditions per component name.

### 7.2 Windows (`ApexRig.Windows/NvidiaDriver`)
- Downloader (HttpClient, progress, cancel, resume not required), Authenticode verifier (WinVerifyTrust + signer
  organisation check), 7-Zip extraction via a bundled `7za.exe` (LGPL, attributed; SHA-256 pinned in code and
  checked before use), installer runner (`setup.exe -s -n`, elevated already, exit code + NVIDIA log path captured),
  fallback uninstaller (NVIDIA uninstall entries from the registry, silent).

### 7.3 App
- NVIDIA page **Driver** tab: GPU/current version, version list, component checklist with explanations and
  dependency notes, folder picker with free-space check, a step list with progress, a log, and Cancel.
- The install runs through `ApplyFlow`-style confirmation (Critical dialog, restore point) but is not a toggle tweak:
  History shows an "NVIDIA driver 621.47 installed (slim: …)" entry with recovery text.

### 7.4 Testing
- Unit: lookup parsing (good, oversized, non-NVIDIA URL, malformed), component parsing and dependency closure on a
  synthetic fixture package (folders + `.nvi` + `setup.cfg`), strip + validate (reference removal, missing-file
  detection), hardware conditions, 7za hash pin.
- Integration (gated, read-only): live lookup for this GPU; Authenticode check of a downloaded package if present.
- Manual (owner): slim install on a real PC; fallback path by forcing a failure (e.g. a deliberately broken
  package) on a VM.

## 8. Decided by the owner

- Approach A with fallback B.
- Read-only spike done; live install test skipped for now.
- Component defaults as proposed (driver, Control Panel, PhysX on; App, ShadowPlay, telemetry, FrameView, NvDLISR
  off; HD Audio/USB-C/NVPCF by hardware).

## 9. Calls made by the designer (open to change)

- Lives as a Driver tab on the NVIDIA page.
- Bundled `7za.exe` for extraction (proven by the spike; .NET libraries may not handle NVIDIA's BCJ2/LZMA2 SFX).
- 6 GB free-space minimum; default working folder on the drive with the most space.
- Restore point required (Critical), recorded in History with Device Manager rollback as recovery.
- Studio drivers offered alongside Game Ready; no beta drivers.
- Builder check done by the designer (usage limits), not a separate reviewer.
