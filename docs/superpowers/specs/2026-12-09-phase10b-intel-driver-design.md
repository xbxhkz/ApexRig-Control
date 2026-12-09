# ApexRig-Control — Phase 10b: Intel Driver Tab

Date: 2026-12-09. Follows Phase 10a (Intel settings page) and mirrors Phase 9b (AMD Driver tab). The owner said "just
dive in": every how-choice below is the designer's call, open to change.

## 1. Intent

Give the Intel page a Driver tab: check that an Intel graphics driver package is really Intel's and fits this PC's Intel
GPU, show whether it's newer than the installed one, then install it with the same safety as the NVIDIA and AMD tabs
(Critical confirmation, restore point, History entry, recovery text).

## 2. What is known (research 2026-12-09)

- **Four driver families**, by GPU generation: Arc + Core Ultra (32.0.101.9xxx, intel.com download 785597),
  11th–14th Gen (32.0.101.70xx, download 864990), 7th–10th Gen (31.0.101.21xx, security fixes only), 6th Gen.
- **intel.com refuses automated requests** (403 to a plain HTTPS GET). Intel publishes no version API. ApexRig does not
  try to get around that protection.
- **Intel's installer** is a signed `.exe` with silent switches (`-s`, `--overwrite`, documented in its readme); it can
  be opened with 7-Zip, and the display driver is an ordinary INF (`iigd_dch.inf`) whose model lines list
  `PCI\VEN_8086&DEV_xxxx`.
- **Test hardware:** Core Ultra 9 275HX laptop, Intel Graphics (DEV_7D67, 32.0.101.6629) beside an RTX 5080 laptop GPU.
  Unproven here: the exact layout of the newest package after 7-Zip extraction, and a pnputil install of its INF.

## 3. Goals

- The tab shows the Intel GPU (the one IGCL drives, else the first Intel display device) and its installed driver.
- **"Open Intel's download page"**: opens, in the user's browser, the page for the GPU's driver family: Arc discrete or a
  Core Ultra CPU → Arc & Core Ultra page; an 11th–14th Gen Core CPU → that page; anything else → Intel's Driver & Support
  Assistant page.
- **"Use a file I downloaded…"**: copy into an admin-only working folder → Intel Corporation signature → 7-Zip extract →
  find a display INF that lists the GPU → package version vs installed (Newer / Same / Older / Unknown). Nothing from the
  package runs before these checks pass.
- **"Open Intel's installer"**: re-checks the signature, makes a restore point, journals, then starts the checked package
  copy for the user to click through.
- **"Install driver only"** (pnputil `/add-driver /install`), behind a new build switch `IntelDriverInstallEnabled`
  (default false) until tested on hardware, exactly like AMD's.
- Delete the working folder, Cancel, a log, the same result bars as AMD.

## 4. Non-goals

- Finding the newest version automatically (no source ApexRig may read).
- Clean install / deep clean for Intel: on laptops and Intel-only PCs the Intel GPU drives the screen, and the deep clean
  engine has no Intel rule. Later phase if wanted.
- Intel Graphics Software / Driver & Support Assistant management.

## 5. Anti-goals

- Running anything from a package that isn't validly signed by Intel Corporation, or before the GPU check passes.
- Installing a driver whose catalog isn't signed by Intel or Microsoft's hardware publisher.
- Changing the driver without a restore point (unless the user chose "I have my own backup").

## 6. Approaches (designer's pick: A)

- **A. Local-file pipeline beside AMD's (chosen).** New `IntelDriver` code reusing pnputil, 7-Zip, disk-space, restore-
  point and journal pieces, with the family page opened in the browser. Small, honest about what ApexRig can know.
- B. Scrape intel.com for the newest version — refused by the site; working around bot protection is out.
- C. Generalise the AMD pipeline into one vendor-neutral pipeline first — less duplication, but reworks tested AMD code
  for a feature whose Intel side can't yet be hardware-tested; revisit when both switches are on.

## 7. Design

- **Core `ApexRig.Core/IntelDriver`:** `IntelGpu(Name, HardwareId, DriverVersion)`, `IIntelGpuInfo`, `IntelGpus`
  (hardware id from a PNP id, choose by IGCL name); `IntelDriverFamily` + `IntelDriverPages.For(isArc, cpuName)`;
  `IntelInf.SupportedIds` (VEN_8086 model lines; version/compare reuse `AmdInf`); `IIntelSignature`;
  `IntelDriverSwitch`; `IntelDriverPipeline` (Prepare, OpenIntelInstaller, Install) journaling like AMD's.
- **Windows `ApexRig.Windows/IntelDriver`:** `IntelSignature` (Authenticode subject `O=Intel Corporation`; catalogs Intel
  or WHQL), `IntelGpuInfo` (Win32_VideoController), `IntelInstallerLauncher`.
- **App:** `IntelDriverViewModel` and a Driver tab on the Intel page (AMD tab's layout); wired in Hosting and
  PageRegistrations; the self-test resolves the view model.
- **Testing:** pipeline and parsing tests with fakes (signature, extractor, pnputil, disk, restore points, journal);
  view-model tests; a live signature test on a Windows file.

## 8. Hardware checklist (before switching `IntelDriverInstallEnabled` on)

1. Download the newest Arc & Core Ultra package; "Use a file I downloaded" passes all checks on the test laptop.
   **Done 2026-12-09** with `gfx_win_101.9175.exe` (opt-in test `Real_package_prepares_for_this_gpu`,
   `APEXRIG_INTEL_PACKAGE=<path>`). Finding: the bundled 7za.exe can't open Intel's package (a PE whose payload only
   7z.dll's PE handler reads), so Intel packages use the full 7-Zip 26.06 console (`SevenZipFull`: 7z.exe + 7z.dll,
   both hash-pinned). The display INF is `Graphics\iigd_dch.inf` (UTF-16), catalog `igdlh.cat` (WHQL).
   Owner then installed 32.0.101.9175 on the test laptop's Intel Graphics with Intel's `Installer.exe -s` after a
   restore point (outside ApexRig): exit 0, no restart; ApexRig's live Intel tests pass on the new driver.
2. "Open Intel's installer" opens Intel's installer; History shows the entry and restore point.
3. With the switch on in a local build, "Install driver only" installs the INF with pnputil and the display recovers.
