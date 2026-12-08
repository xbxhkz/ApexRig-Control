# ApexRig-Control — Phase 9b: AMD Driver Tab

Builds on Phase 9a (`2026-12-08-phase9a-amd-gpu-settings-design.md`, the AMD page) and Phase 6
(`2026-12-02-phase6-nvidia-driver-builder-design.md`, the NVIDIA Driver tab and deep clean).

## 1. Intent

Give Radeon owners what NVIDIA owners already have on the Driver tab: find the right AMD driver, download it safely,
and install just the driver without AMD's extra software, with ApexRig's safety rules (signed packages from AMD only,
a restore point first, every step explained, undo information in History). It's for other people: the owner has no
AMD card, so nothing that installs or removes a driver can be tested here.

## 2. What is known (research 2026-12-08)

- **Lookup:** AMD publishes no version API. Other tools read the newest Adrenalin version from the installer file
  names on `https://www.amd.com/en/support/download/drivers.html`
  ([winget PR](https://github.com/microsoft/winget-pkgs/pull/112415)). The page can change at any time.
- **Download:** `drivers.amd.com` refuses requests without a `Referer` of `https://www.amd.com/`
  ([AMD FAQ](https://www.amd.com/en/resources/support-articles/faqs/Download-Incomplete.html)). AMD also offers a small
  "minimal setup" web installer that downloads the rest itself — useless to ApexRig; only the full offline package
  works.
- **Installer switches are undocumented.** Community reports: `-install`, `-view:3` for "driver only" (unverified,
  [Guru3D](https://forums.guru3d.com/threads/invoke-amd-software-minimal-install-type-without-setup-exe.453053/));
  one user found `-install` silently installed nothing
  ([AMD Community](https://community.amd.com/t5/pc-drivers-software/trouble-using-cmd-to-silent-install-radeon-software/m-p/603452/highlight/true)).
  AMD's 2019 command-line PDF couldn't be read here.
- **Driver-only install via Windows:** the full package unpacks with 7-Zip; its display driver is an ordinary INF
  package that Windows' own `pnputil /add-driver <inf> /install` can install. The exact folder layout changes between
  releases (not verified here).
- **AMD Cleanup Utility** is interactive only (asks to reboot into Safe Mode); it can't be automated
  ([AMD GPU-601](https://www.amd.com/en/resources/support-articles/faqs/GPU-601.html)).
- **Unproven here, needs a Radeon:** that the newest package's display INF installs cleanly with pnputil and the card
  works afterwards (ADLX, Vulkan, OpenGL included); which folders hold the INF; whether a driver-only install still
  ships ADLX (`amdadlx64.dll`), which the AMD page's Curated tab needs.

## 3. Goals

- A **Driver** tab on the AMD page (hidden when the page is):
  1. Shows the AMD graphics card, its hardware ID and the installed driver version.
  2. Finds the newest Adrenalin driver from AMD's site. If that fails, the user can pick an installer they downloaded
     from AMD themselves ("Use a file I downloaded"), which goes through exactly the same checks.
  3. Downloads it to a working folder the user picks (default: the drive with most free space), with progress.
  4. **Verifies** it: Authenticode valid, signer organisation `Advanced Micro Devices, Inc.`
  5. **Unpacks** it (7-Zip) and checks that the package's display driver INF lists this PC's card (its
     `PCI\VEN_1002&DEV_xxxx` ID). A package that doesn't is refused with a plain message.
  6. **Install, switched off for now** (owner's decision): the install controls are visible but disabled, with the
     warning "Installing isn't switched on yet: ApexRig hasn't been tested on a Radeon card. Until it is, use AMD's
     installer below — ApexRig has already checked it's AMD's and fits your card." A build switch turns them on.
     When on:
     - **Driver only (slim):** installs only the display driver INF with pnputil; no AMD Software app. The ApexRig
       AMD page covers its settings.
     - **Clean install:** first removes the older AMD display driver packages from the Windows driver store (only
       ones signed by AMD, class Display, not the one being installed), then installs.
  7. **Open AMD's installer** (always available after verification): runs the verified package's own setup with no
     switches, so the user makes the choices in AMD's own window. This is the useful path while install is off.
  8. **Deep clean** for AMD (Safe Mode removal, DDU-style), reusing ApexRig's existing deep-clean engine, behind the
     same build switch as NVIDIA's deep clean (off).
- **Safety rules (same as NVIDIA):** restore point required before ApexRig installs or removes a driver (Critical
  tier, overrides as for other Critical changes); recorded in History with recovery text (Device Manager → Display
  adapters → Roll back driver, or the restore point); HTTPS from `*.amd.com` only, size-capped at 3 GB; signature
  re-checked right before anything from the package runs, from an admin-only working folder; at least 6 GB free
  checked before download; working folder offered for deletion afterwards.

## 4. Non-goals

- Choosing AMD Software components (AMD's installer has no component list ApexRig can drive; driver-only covers the
  "no extras" case).
- Older driver versions or a version list (AMD's site shows only the current release per branch; the "file I
  downloaded" path covers older ones).
- Radeon Pro / workstation drivers, chipset drivers, Ryzen Master, laptops whose maker locks the driver (the INF check
  refuses those cleanly).
- Automating AMD Cleanup Utility.

## 5. Anti-goals

- Installing or removing anything on a Radeon PC before it has been tested on one (the build switch stays off).
- Running any file that isn't AMD-signed, or that changed after it was checked.
- A package for the wrong card reaching the install step.
- Hanging or crashing when AMD's page changes: lookup fails with "Couldn't find the driver on AMD's site" and points
  at "Use a file I downloaded".
- Changing NVIDIA's Driver tab or deep-clean behaviour (the deep-clean code is reworked, its behaviour isn't).

## 6. Approaches (designer's pick: A; owner handed over the how)

- **A. AMD pipeline beside NVIDIA's, driver-only install via pnputil (chosen).** New `AmdDriver` code for lookup,
  signature, INF check and install; reuses generic pieces as they are (7-Zip extractor, disk space, restore points,
  journal, admin-only folder, downloader core, deep-clean runner). pnputil is Windows-documented, so the riskiest step
  depends on Windows, not on undocumented AMD switches.
- B. Drive AMD's Setup.exe with community switches (`-install -view:3`) — keeps AMD's logic but the switches are
  unverified and reported to fail silently.
- C. Make the NVIDIA Driver tab vendor-neutral — rewrites working code around an AMD shape nobody has seen.

## 7. Design

### 7.1 Core (`ApexRig.Core/AmdDriver`)

- `AmdDriverPage.Parse(html)` → newest Adrenalin full-package link + version, from the drivers page (regex over
  `https://drivers.amd.com/drivers/...adrenalin...exe` links; ignores "minimalsetup"). Pure function, tested with
  saved page samples.
- `AmdInf.SupportedIds(infText)` → the `PCI\VEN_1002&DEV_xxxx` IDs a display INF lists (models sections); and
  `AmdInf.Supports(ids, hardwareId)`.
- `AmdDriverPipeline` (like `DriverBuildPipeline`): steps Check space → Download (or copy the picked file) → Verify →
  Extract → Find display INF → Check card → (Install | Open AMD's installer). Install = restore point → journal
  Before (installed AMD display packages) → optional clean removal → pnputil add → journal result.
- `AmdDriverInstall.Enabled` from an MSBuild property `AmdDriverInstallEnabled` (default false), like
  `DeepCleanPreflight.EnabledInBuild`.
- **Deep clean becomes vendor-neutral (owner: build it now).** Today the engine is NVIDIA-only throughout (planner
  constants, `DriverStore` signer reads, `NvidiaLeftovers`, `DeepCleanState`/`Preflight.Launch` carrying an NVIDIA
  `DriverPlan`, `DeepCleanRunner` verifying with `INvidiaSignature` and finishing with NVIDIA's setup). It is
  reworked around a **vendor rule** and a **finish step**:
  - `DeepCleanVendor` rule: signer organisation, driver-store provider names, services, folders, registry keys,
    leftover text. `Nvidia` holds exactly today's values; `Amd` is new (AMD services/folders/keys from AMD's Cleanup
    Utility documentation and DDU's AMD list, each sourced in a comment).
  - Finish step (in normal Windows after the Safe Mode removal): NVIDIA = today's NVIDIA setup run; AMD = pnputil
    install of the verified display INF (driver only), re-verified with `AmdSignature`.
  - `DeepCleanState` gets a `Vendor` field; a state file without one (written by 0.9.x or earlier) is read as NVIDIA,
    so an interrupted NVIDIA deep clean still finishes after updating.
  - **NVIDIA behaviour must not change:** every existing deep-clean test stays green unmodified except for
    constructor/type plumbing, and a new test pins that the NVIDIA rule equals the old constants.
  - Gating: NVIDIA deep clean = deep-clean switch (as today); AMD deep clean = deep-clean switch **and**
    `AmdDriverInstallEnabled`.

### 7.2 Windows (`ApexRig.Windows/AmdDriver`)

- AMD downloader: `Referer: https://www.amd.com/`, final URL must be HTTPS on `*.amd.com`, 3 GB cap, no partial file.
- `AmdSignature.IsSignedByAmd(file)` (WinVerifyTrust + signer organisation, like `NvidiaSignature`).
- `PnpUtil`: `/enum-drivers` (exists for deep clean), `/add-driver <inf> /install`, `/delete-driver oemNN.inf
  /uninstall`; exit codes mapped (0 ok, 3010 reboot needed).
- Card info: the AMD adapter from Phase 9a's `AmdAdapter` plus hardware ID and `DriverVersion` from the same key.

### 7.3 App

- `AmdDriverViewModel` + a Driver tab on `AmdPage`, laid out like NVIDIA's Driver tab: card box, "Find newest
  driver" / "Use a file I downloaded…", working folder, progress + plain log, then the install box (disabled with the
  warning while switched off) and "Open AMD's installer".
- Lookup runs only when the tab is opened (like NVIDIA).

### 7.4 Testing

- Core: page parsing (current sample, changed layout → null, minimalsetup ignored), INF parsing (models sections,
  comments, multiple IDs, no IDs), pipeline with fakes (wrong signer, wrong card, disk full, cancelled download, pnputil
  failure → journal and message, clean-removal skips non-AMD and the new package), deep-clean AMD rule and finish
  step, NVIDIA rule equal to the old constants, old state file without a vendor read as NVIDIA.
- Windows: downloader refuses non-AMD redirects; signature check on a non-AMD signed file is false.
- App: install controls disabled with the warning when the switch is off; "Open AMD's installer" only after
  verification; "Use a file I downloaded" goes through the same checks.
- Hardware-only (skip-gated): real package parse + pnputil install, run once on a Radeon before the switch is turned
  on.

## 8. Decided by the owner

- Full parity with NVIDIA's Driver tab: lookup, download, slim install, clean install, deep clean (phase 9 brief).
- Driver source: scrape AMD's page, with a fallback to a user-downloaded file.
- Install features ship **switched off with a warning** until tested on a real Radeon.
- Separate AMD page (9a), driver tab is 9b.
- AMD deep clean is built now: the deep-clean engine is made vendor-neutral in 9b (switched off for AMD).

## 9. Calls made by the designer (open to change)

- Approach A: driver-only via pnputil rather than AMD's Setup switches.
- "Open AMD's installer" is offered while install is off, after ApexRig has verified the file and the card.
- Install controls are visible but disabled (not hidden), so people see what's coming and why.
- Clean install = remove older AMD display packages from the driver store; no attempt to reset ADLX settings.
- One build switch for AMD install (`AmdDriverInstallEnabled`). AMD deep clean needs **both** that switch and the
  deep-clean switch, so turning deep clean on for NVIDIA never enables removal on an untested Radeon.
- 3 GB download cap (AMD's full package is ~1.5–2 GB); 6 GB free space, as NVIDIA.
- **Page visibility changes:** the AMD page shows whenever a present display device is `VEN_1002`, even when AMD's
  driver is missing or broken (Basic Display Adapter); the Driver tab works there, the other tabs show their reasons.
  Card info (name, hardware ID, driver version) comes from the device inventory, not the UMD key.
- **Two AMD GPUs (Ryzen iGPU + Radeon):** the card is the one ADLX picks (discrete), else the first non-integrated
  `VEN_1002` device. The INF check is for that card. Clean install removes only AMD-signed display packages bound to
  that card and not bound to any other present device.
- **"Open AMD's installer"** runs the extracted `Setup.exe` (re-verified) from the admin-only working folder, never the
  self-extracting download. It counts as a driver install: restore point first and a History entry with recovery text
  (no automatic undo — AMD's installer did the work).
- **Older cards on AMD's separate branch** (Polaris/Vega): lookup returns the main Adrenalin package only; the INF
  check refuses it with "This driver doesn't support your card — AMD publishes a separate driver for it. Download it
  from AMD and use 'Use a file I downloaded'."
- **ADLX check:** after extraction, if the package has no `amdadlx64.dll`, Driver only shows "the AMD page's Curated
  tab may stop working with a driver-only install".
- **Up to date:** after download, the package INF's `DriverVer` is compared with the installed `DriverVersion` (both
  Windows driver numbering) and shown as newer / same / older. Before download, both versions are just shown.

## 10. Hardware checklist (before switching `AmdDriverInstallEnabled` on)

Run on a real Radeon PC (ideally one with a Ryzen iGPU too), with a restore point and AMD's own installer at hand:

- [ ] **pnputil install works:** "Install driver only" on the extracted display INF completes (exit 0 or 3010), the card
  comes back on the new driver (Device Manager shows the package's DriverVer), games run.
- [ ] **INF folder layout:** the display INF is found under `Packages\Drivers\Display\…` and is the one that lists the
  card; the audio INF is never picked.
- [ ] **Signer of the store packages:** `DriverStore.Signer` (first `.sys`, else `.cat`) reads
  `O="Advanced Micro Devices, Inc."` for AMD's display package. If it reads Microsoft's WHQL publisher instead, clean
  install and deep clean remove nothing (fails safe) and the AMD rule needs the WHQL case before they're useful.
- [ ] **Catalog check:** `AmdSignature.IsDriverCatalogTrusted` accepts the package's `.cat` (AMD or Microsoft WHQL).
- [ ] **ADLX after driver-only:** with a driver-only install, does `amdadlx64.dll` load (Curated tab available)?
- [ ] **AMD service names:** which of `AMD External Events Utility`, `amdfendr`, `amdfendrmgr`, `AMD Crash Defender
  Service`, `amdlog` exist; is the kernel service `amdkmdag`?
- [ ] **Leftover paths (deep clean):** Radeon Software's folders and keys are under `AMD\CNext`, `AMD\CIM`, `AMD\CN` and the
  shader-cache folders, and nothing of AMD's chipset software or Ryzen Master is there (the allowlist was narrowed to
  these on purpose; see the plan ledger).
- [ ] **iGPU + dGPU:** clean install leaves the iGPU's package alone; deep clean is refused when the package doesn't list
  the iGPU.
- [ ] **Which package:** AMD's landing page links only the minimal-setup stub, so the lookup takes the full package from
  that version's release notes (`…-win11-c.exe` for 26.11.2), while a card's own page may offer another variant
  (`…-win11-b.exe` on the RX 9070 XT's page). Check that the release-notes package lists your card; if it doesn't,
  ApexRig refuses it as the wrong card and the user falls back to "Use a file I downloaded".
- [ ] **Blocker before switching deep clean on — its result and recovery screen:** the AMD tab doesn't yet read the deep
  clean's state file. Before `AmdDriverInstallEnabled` turns deep clean on, port NVIDIA's `CheckDeepCleanState` / Finish /
  Abandon / result banner to the AMD tab (vendor-aware: AMD wording, AMD work folder, and a portable-journal merge that
  never clears NVIDIA's History). Until then, an AMD deep clean's result and an unfinished run would show nowhere.
