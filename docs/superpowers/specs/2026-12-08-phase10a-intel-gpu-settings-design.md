# ApexRig-Control — Phase 10a: Intel GPU settings (Curated, Explore, Games)

Builds on the main spec (`2026-12-01-apexrig-control-design.md`) and mirrors Phase 9a
(`2026-12-08-phase9a-amd-gpu-settings-design.md`). Phase 10b (Intel driver: lookup, download, install) gets its own
design after this one ships.

## 1. Intent

The owner wants Intel graphics to get the same abilities ApexRig gives NVIDIA and AMD cards, **for other people** who
run ApexRig on hardware the owner doesn't have — the third of the three GPU phases the owner asked for (CPU, then AMD,
then Intel). This phase covers the settings half: see every driver setting, change system-wide defaults with honest
explanations, and tune specific games — with ApexRig's safety rules (preview, restore point, journal, revert).

Unlike AMD, the owner's laptop has an Intel GPU (Arrow Lake "Intel(R) Graphics", `PCI\VEN_8086&DEV_7D67`, driver
32.0.101.6629, `ControlLib.dll` present), so the settings can be checked on real hardware — an integrated GPU, not an
Arc card.

## 2. Findings (2026-12-08)

- **IGCL** (Intel Graphics Control Library, `igcl_api.h`, documented at
  https://intel.github.io/drivers.gpu.control-library/) ships with Intel's driver as `ControlLib.dll`
  (`System32`, from the driver store). Entry points: `ctlInit(ctl_init_args_t*, ctl_api_handle_t*)`, `ctlClose`,
  adapter enumeration, `ctlGetSupported3DCapabilities(adapter, ctl_3d_feature_caps_t*)` and
  `ctlGetSet3DFeature(adapter, ctl_3d_feature_getset_t*)`. Plain C functions with versioned structs — callable from C#
  with `NativeLibrary` and function pointers; no C++ build.
- **3D features** (`ctl_3d_feature_t`): frame pacing, endurance gaming (max FPS on battery), frame limit, anisotropic
  filtering, CMAA, texture filtering quality, adaptive tessellation, sharpening filter, MSAA, gaming flip modes
  (vsync / speed frame / smooth sync / capped), adaptive sync plus, app profiles and profile details (Intel's own game
  profile tiers), emulated 64-bit atomics, VRR windowed blt, global-or-per-app, low latency (off / on / on + boost),
  frame generation (XeSS FG override), prebuilt shader download, live state, frame generation control.
- **Per-game scope is documented:** `ctl_3d_feature_getset_t.ApplicationName` — "if this is an empty string then this
  will get/set global settings … should contain only the name of the application and not the system specific path".
  Each feature's details carry `PerAppSupport`, `ConflictingFeatures` (a mask of features it can't be on with), and
  misc flags (DX9/DX11/DX12/Vulkan, live change).
- **Platforms:** "IGCL api's are available on all Alderlake-P and higher platforms." Older Intel graphics (11th gen
  and earlier, older UHD) have no IGCL.
- **Raw driver values** sit directly in the display adapter's class key
  (`HKLM\SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}\NNNN`), not in a `UMD`
  subkey: 187 values on the owner's laptop, most of them INF-installed defaults (e.g. `AdaptiveVsyncEnable`,
  `Display1_DisableAsyncFlips`). The owner's laptop also has a **stale key** `0000` for a GPU no longer present
  (`DEV_46A3`): the key must be found from the present device, not by scanning for `VEN_8086`.
- Intel GPUs are `VEN_8086` in `Win32_VideoController.PNPDeviceID`. Nearly every Intel-CPU PC has one, including
  most gaming PCs that game on an NVIDIA or AMD card (the owner's laptop is one).

## 3. Goals

- An **Intel** page in the sidebar beside NVIDIA and AMD, shown when **an Intel discrete GPU (Arc) is present, or
  Intel graphics is the only GPU** — and on any PC with an Intel GPU when **Settings → "Show the Intel graphics page"**
  is on (off by default). The owner chose this so NVIDIA and AMD gamers aren't shown a page for graphics they don't
  game on, while nobody is locked out.
- **Curated tab** (opens first): the IGCL 3D features the GPU reports as supported, each with an explanation,
  implications, evidence level (measured / reported / disputed / cosmetic), tier, and friendly value labels, the same
  shape as `amd-settings.yaml`. Unsupported features are hidden.
- **Explore tab:** every raw value in the adapter's class key: name (known name where we have one, else the raw name),
  current value, a **Changed** marker where a known default exists, search and "changed only" filters. Works on every
  Intel generation (no IGCL needed).
- **Games tab:** pick or add a game by executable name and set the curated features that support per-app scope for
  it, through IGCL's documented per-application calls.
- Every change goes through a dynamic tweak source (`IntelTweakSource`): preview, restore point, journal with the
  before value, revert, persisted requests (capped and re-validated on load).
- A **condition `gpu.intelPresent`** so catalog tweaks and checks can require an Intel GPU.
- The page says plainly, once, what it was tested on: "Tested on Intel integrated graphics only, not on an Arc card —
  please report anything that looks wrong."

## 4. Non-goals and anti-goals

- **Non-goals:** the driver tab (Phase 10b); overclocking, power and fan control (IGCL's `ctlOverclock*` / power
  APIs); display settings (IGCL display, 3D LUT, scaling, color); media/video settings; Intel Graphics Software
  features that aren't driver settings; values in the class key's subkeys (`KMD`, `DXVA`, `MemoryManager`, …).
- **Anti-goals:**
  - Writing a value ApexRig can't revert exactly. Every write records the previous value (or "absent") first.
  - Leaving a half-applied change if IGCL refuses a write: the apply fails visibly and anything already written in that
    apply is reverted.
  - Crashing or hanging when `ControlLib.dll` is missing, older than expected, or reports a version ApexRig doesn't
    know: the tab shows "Intel driver settings aren't available: <reason>".
  - Loading a `ControlLib.dll` from anywhere but `System32` (DLL planting).
  - Claiming a setting works when it might not: Explore names that are community-sourced say so.

## 5. Approaches (owner chose 3)

- 1. IGCL only — documented and per-game, but older Intel graphics and broken drivers get nothing, and Explore shows
  only what IGCL exposes.
- 2. Registry only — every generation, but every name undocumented, likely overwritten by Intel Graphics Software, no
  real per-game support.
- **3. Both (chosen): IGCL for Curated and Games, the class key for Explore** — the same split as the AMD page (ADLX +
  UMD). The parts that change game settings stay on Intel's documented route; older Intel graphics still get Explore
  now and the Driver tab in 10b.

Also decided: a separate Intel page (as AMD was), Phase 10 split into **10a settings** (this) and **10b driver**, no
C++ in the project.

## 6. Design

### 6.1 Platform layer (`ApexRig.Windows/Intel`)

- `IgclSettings : IIntelSettings` — loads `ControlLib.dll` by full path from `Environment.SystemDirectory` with
  `NativeLibrary.TryLoad`, calls `ctlInit` with ApexRig's API version, enumerates adapters, and picks **the first
  discrete adapter (not `CTL_ADAPTER_PROPERTIES_FLAG_INTEGRATED`), else the first integrated one**. Reads
  `ctlGetSupported3DCapabilities` once and exposes each curated feature as a typed key with supported, per-app
  support, conflicting features, read (global or per app) and write, plus its valid range or choices. `ctlClose` on
  dispose.
- `IntelClassKey : IIntelRawSettings` — finds the adapter's class key **from the present device** (the device's
  `Driver` property / the `{4d36e968…}\NNNN` its PnP node points at), never by scanning `MatchingDeviceId`. Reads and
  writes values at the key's top level only.
- Every native call is wrapped: a missing export, a non-success `ctl_result_t`, a version mismatch, or an exception
  gives "unavailable" with a reason, never a crash. Both are behind interfaces in `ApexRig.Core/Platform` with
  `No…` null objects, like `NoNvidia` and the AMD ones.

### 6.2 Catalog content

- `catalog/intel-settings.yaml` — curated IGCL features (feature, title, evidence, tier, description, implications,
  recommended, value labels, sources). Not curated (never shown): app profiles / profile details (Intel's own tiers),
  emulated 64-bit atomics (developer), live state (status, not a setting), global-or-per-app (internal switch), and
  frame generation control until its meaning is sourced.
- `catalog/intel-raw-names.yaml` — known class-key value names with a friendly name, a known default when sourced,
  and source. Unknown values still show, by raw name.
- Validators like the AMD ones: unknown keys rejected with a line number, sources required.

### 6.3 Changes and revert

`IntelTweakSource : IDynamicTweakSource`, category "Intel driver settings", ids `intel.<scope>.<feature>` where scope
is `global`, `app-<hash of executable name>`, or `raw`. The before value is a snapshot of the feature **and of every
feature in its `ConflictingFeatures` mask** (IGCL may switch those off as a side effect); revert restores the whole
snapshot. For raw values the before value records type + bytes, or "absent" (revert deletes it). Requests persist in
`intel-requests.json` (capped at 500, re-validated on load).

### 6.4 UI

`IntelPage` with three tabs in this order: **Curated** (opens first), **Explore**, **Games**. It reuses the NVIDIA and
AMD row styles. Unavailable states show the reason per tab. The tested-on note sits under the page title.
Navigation gets an `IntelAvailable` flag beside the NVIDIA and AMD ones; the Settings page gets the "Show the Intel
graphics page" switch (persisted with the other settings, applied without restarting).

### 6.5 Testing

- Fakes for `IIntelSettings` and `IIntelRawSettings` drive every view model and tweak source test (apply, revert,
  conflicting-feature snapshot, refused write rolls back, unsupported feature hidden, unavailable reason shown,
  visibility rule including the Settings switch).
- Native-layer tests run when an Intel GPU with IGCL is present (they run on the owner's laptop; skipped elsewhere).
  Read tests always; **write tests** change a harmless global feature and restore it in the same test, gated like the
  admin tests.
- Struct sizes and field offsets pinned in tests against `igcl_api.h`.
- Before release, the owner's laptop gets a manual pass: change one curated feature globally and for one game, check
  it in Intel Graphics Software, revert, check again.

### 6.6 Settled (calls marked *[call]* are the designer's, open to the owner's correction)

1. **Editing is Advanced-mode only on every tab**, as on the NVIDIA and AMD pages. Normal mode reads only.
2. **Explore value types.** *[call]* Same as AMD: DWORD, string, and binary values holding UTF-16 text are editable;
   other binary values show read-only as hex. Writes keep the original registry type. Raw changes are marked
   **restart: reboot**.
3. **Games list.** *[call]* If IGCL can enumerate applications that have per-app settings, the Games tab lists them
   (with "changed by you or another tool" like NVIDIA/AMD). If it can't (to be checked on the laptop in the first
   task), the list shows the games ApexRig has changed, plus "Add a game" by executable name — the tab says why the
   list can't show other tools' changes.
4. **Executable names.** *[call]* Per IGCL's rule, only the file name is passed (`game.exe`), never a path. Names are
   validated (no path separators, ends in `.exe`, ≤ the struct's length limit) before any call.
5. **Visibility details.** *[call]* "Intel graphics is the only GPU" means every present display adapter in
   `Win32_VideoController` is `VEN_8086` (Microsoft Basic Display / remote adapters ignored). Discrete is decided by
   IGCL's integrated flag when IGCL works, else by a known Arc device-id range in the catalog.
6. **Parity extras are in scope:** export/import of a game's changed settings in its own `intel` format, same size cap
   and strict validation as the NVIDIA and AMD exports.
7. **The global-or-per-app switch.** *[call]* The first task checks on the laptop whether per-game values take effect
   while `CTL_3D_FEATURE_GLOBAL_OR_PER_APP` isn't `PER_APP`. If they need it: turning it on is its own journaled step
   (like AMD's create+assign), applied before a game's first ApexRig change and reverted after its last one — and
   only if ApexRig turned it on (if another tool already had it on, ApexRig leaves it alone). The preview says
   "Turns on Intel's per-game settings". If they don't need it, ApexRig never touches it.
8. **Undoing a game Intel had no settings for (owner chose A).** The first task checks on the laptop whether IGCL can
   remove an application's per-app entry. If it can, revert removes the entry ApexRig created (exact, like AMD). If it
   can't, ApexRig still allows the change: the before value is what the per-app read returned, revert writes it back,
   and the preview says "Undo sets this game back to <value> rather than removing its entry." The journal records
   which of the two happened, so History says the same.
9. **IGCL version.** *[call]* ApexRig targets the `igcl_api.h` major version current at build time and accepts any
   `ControlLib.dll` with the same major version (newer minor versions included); a different major version makes the
   tabs show "Intel driver settings aren't available: this driver's control library is version X, ApexRig supports
   Y". Features are decided per feature from `ctlGetSupported3DCapabilities` — one the driver doesn't report (e.g.
   frame generation on an older driver) is simply hidden; one ApexRig doesn't know is ignored.

## 7. Left to the builder

Exact struct layouts and enum values (from `igcl_api.h`), the adapter-enumeration call's exact name and shape, which
curated features to seed and their evidence (sourced), how many raw names to seed, and row layout details.
