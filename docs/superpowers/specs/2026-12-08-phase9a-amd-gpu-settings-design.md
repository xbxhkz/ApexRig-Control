# ApexRig-Control — Phase 9a: AMD GPU settings (Explore, Curated, Games)

Builds on the main spec (`2026-12-01-apexrig-control-design.md`) and mirrors Phase 5
(`2026-12-02-phase5-nvidia-profile-editor-design.md`). Phase 9b (AMD driver: lookup, download, slim install, clean
install, deep clean) gets its own design after this one ships.

## 1. Intent

The owner wants AMD graphics cards to get the same abilities ApexRig gives NVIDIA cards, **for other people** who run
ApexRig on hardware the owner doesn't have. This phase covers the settings half of the NVIDIA page: see every driver
setting, change system-wide defaults with honest explanations, and tune specific games — with ApexRig's safety rules
(preview, restore point, journal, revert).

The owner chose **full parity** (not a reduced AMD page), **a separate AMD page** beside the NVIDIA page, and to build
**Games on the undocumented route** knowing it can't be checked on a real Radeon before release.

## 2. Findings (2026-12-08, research only — no AMD hardware available)

- **ADLX** (AMD Device Library eXtra, ships with the driver as `amdadlx64.dll`, MIT SDK on GitHub) is AMD's documented
  settings API. `IADLX3DSettingsServices` exposes, per GPU: Anti-Lag, Chill, Boost, Radeon Image Sharpening, Enhanced
  Sync, Wait for Vertical Refresh, Frame Rate Target Control, Anti-Aliasing (mode, method, level), Morphological AA,
  Anisotropic Filtering, Tessellation, and Reset Shader Cache. Each has `IsSupported`, getters, setters and ranges.
  **System-wide only** — ADLX has no per-application scope. Interfaces are COM-like (vtables), callable from C# with
  function pointers the way NVAPI is called today; no C++ build is needed. Entry point: exported `ADLXInitialize`.
- **ADL** (the older AMD Display Library, `atiadlxx.dll`, public C header) has documented
  `ADL2_ApplicationProfiles_*` functions: the driver's own per-program profiles (create a profile, assign it to an
  executable, read/write its properties). This is AMD's equivalent of NVIDIA's profile database. **The property names
  and values inside the profiles are not documented**; community sources and the driver's own predefined profiles are
  the only reference.
- Adrenalin keeps a separate per-game list in `%LOCALAPPDATA%\AMD\CN\gmdb.blb` (forum-documented only). Whether
  Adrenalin shows or overwrites driver profiles written through ADL can't be checked without a Radeon.
- **Raw driver settings** live under the display adapter's class key
  (`HKLM\SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}\NNNN\UMD`), as named
  values. Undocumented, but readable without any AMD library.
- AMD GPUs are `VEN_1002` in `Win32_VideoController.PNPDeviceID`; this includes Ryzen APU graphics.

## 3. Goals

- An **AMD** page in the sidebar, shown only when an AMD GPU with AMD's driver is present (the same rule as the NVIDIA
  page and the CPU categories). Laptops with AMD integrated graphics and an NVIDIA GPU see both pages.
- **Curated tab** (opens first): the ADLX settings above, each with an explanation, implications, evidence level
  (measured / reported / disputed / cosmetic), tier, and friendly value labels, the same shape as
  `nvidia-settings.yaml`. Settings the GPU doesn't support (`IsSupported` false) are hidden. Reset Shader Cache is an
  action button, not a tweak (it changes nothing to revert).
- **Explore tab:** every raw driver setting under the adapter's `UMD` key: name (known name where we have one, else the
  raw value name), current value, a **Changed** marker where a known default exists, search and "changed only"
  filters. Read-only unless Advanced mode (same rule as NVIDIA Explore and Interrupts). DWORD and string values only.
- **Games tab:** list the driver's application profiles (ADL), pick or add a game by executable, and set the curated
  settings that have a known per-profile property for that game. Built on ADL's documented functions with the
  undocumented property names, from a reference file in the catalog (`amd-profile-properties.yaml`), each entry with
  its source.
- Every change goes through a dynamic tweak source (`AmdTweakSource`, like `NvidiaTweakSource`): preview, restore
  point, journal with the before value, revert, persisted requests (capped and re-validated on load).
- A **condition `gpu.amdPresent`** so catalog tweaks and checks can require an AMD GPU.
- The page says plainly, once, that AMD support was built without testing on a real AMD card (until someone has).

## 4. Non-goals and anti-goals

- **Non-goals:** the driver tab (Phase 9b); overclocking, fan curves, power limits and tuning (ADLX `IADLXGPUTuning`
  — risk of damage and out of ApexRig's scope); display settings (FreeSync, Virtual Super Resolution, GPU scaling);
  editing `gmdb.blb`; HDMI/DP audio; Radeon Software features that aren't driver settings (recording, overlays).
- **Anti-goals:**
  - Writing a value ApexRig can't revert exactly. Every write records the previous value (or "absent") first.
  - Leaving a half-applied change if ADLX or ADL refuses a write: the apply fails visibly, and anything already written
    in that apply is reverted, the same as every other tweak.
  - Crashing or hanging when AMD's DLLs are missing, old, or a different version than expected: the page hides or
    shows "AMD driver settings aren't available: <reason>".
  - Claiming a setting works when it might not: Games entries and Explore names marked as community-sourced say so.

## 5. Approaches (owner chose A)

- **A. Separate AMD page (chosen).** Same tabs as NVIDIA, its own view models; NVIDIA code untouched. Shared pieces
  (journal, dynamic tweak source plumbing, help-text format) are reused as they are.
- B. One "Graphics" page with a vendor switch — rebuilds the working NVIDIA page around an interface guessed before
  AMD's real shape is known.
- C. Copy the NVIDIA page — fixes would have to be made twice.

Also decided: Phase 9 is split into **9a settings** (this) and **9b driver**; no C++ in the project.

## 6. Design

### 6.1 Platform layer (`ApexRig.Windows/Amd`)

- `AdlxSettings : IAmdSettings` — loads `amdadlx64.dll` with `NativeLibrary.TryLoad`, calls `ADLXInitialize`, walks
  `IADLXSystem → GPUs → I3DSettingsServices`. One GPU: the first AMD discrete GPU, else the first AMD GPU. Exposes
  each curated setting as a typed key with `IsSupported`, `Read`, `Write`, and its valid range or choices.
- `AdlProfiles : IAmdProfiles` — loads `atiadlxx.dll`, `ADL2_Main_Control_Create`, then the
  `ADL2_ApplicationProfiles_*` functions: list profiles, find the profile for an executable, create a profile and
  assign an executable, read/write/remove a property, `System_Reload` after writes.
- `UmdRegistry : IAmdRawSettings` — finds the adapter's class key by matching the GPU's PNP device id, reads and
  writes values under `UMD`.
- Every native call is wrapped: a missing export, a failure code, or an exception gives "unavailable" with a reason,
  never a crash. All three are behind interfaces in `ApexRig.Core/Platform` with `No…` null objects, like `NoNvidia`.

### 6.2 Catalog content

- `catalog/amd-settings.yaml` — curated ADLX settings (key, title, evidence, tier, description, implications,
  recommended, value labels, sources).
- `catalog/amd-profile-properties.yaml` — for each curated setting that can be set per game: the ADL property name,
  value mapping, and source URL. Settings without an entry don't appear on the Games tab.
- `catalog/amd-umd-names.yaml` — known `UMD` value names with a friendly name, a known default when sourced, and
  source. Unknown values still show, by raw name.
- Validators like the NVIDIA ones: unknown keys rejected with a line number, sources required.

### 6.3 Changes and revert

`AmdTweakSource : IDynamicTweakSource`, category "AMD driver settings", ids `amd.<scope>.<key>` where scope is
`global`, `profile-<hash of executable>`, or `umd`. The before value is recorded per id; revert writes it back (or
removes the value/property if it was absent). Requests persist in `amd-requests.json` (capped at 500, re-validated).

### 6.4 UI

`AmdPage` with three tabs in this order: **Curated** (opens first), **Explore**, **Games**. It reuses the NVIDIA page's
row styles. Unavailable states show the reason. A one-line note under the page title: "Built without testing on an
AMD card — please report anything that looks wrong."

### 6.5 Testing

- Fakes for `IAmdSettings`, `IAmdProfiles`, `IAmdRawSettings` drive every view model and tweak source test (apply,
  revert, refused write rolls back, unsupported setting hidden, unavailable reason shown).
- Native-layer tests run only when an AMD GPU is present (skipped otherwise, like the admin-gated tests), so they
  exist for whoever has one.
- Struct layouts and function signatures checked against the ADLX and ADL SDK headers, pinned in tests (sizes and
  offsets), since they can't be checked against a live driver here.
- The release notes and PR say AMD settings were tested only with fakes.

### 6.6 Settled after the builder check (calls marked *[call]* are the designer's, open to the owner's correction)

1. **Editing is Advanced-mode only on every tab** (Curated, Explore, Games), as on the NVIDIA page
   (`NvidiaViewModel.CanEdit = AdvancedMode`). Normal mode reads only.
2. **Games: adding a game.** *[call]* If the executable already has a driver profile (AMD's predefined or another
   tool's), ApexRig edits that profile's properties in place, recording each property's before value (like editing an
   NVIDIA predefined game profile). If it has none, ApexRig creates a profile named `ApexRig: <exe>` and assigns the
   executable. The create+assign is its own journaled step, applied before the property writes and reverted after them
   (when the last ApexRig change for that game is reverted, the profile and assignment are removed). If a property
   write fails after the profile was created, the rollback removes the profile too.
3. **UMD value types.** *[call]* Explore shows DWORD, string, and **binary values that hold UTF-16 text** (shown and
   edited as text). Writes keep the value's original registry type and the before value records type + bytes, so
   revert is exact. Other binary values are shown read-only as hex. UMD changes are marked **restart: reboot** — when
   the driver re-reads them is unknown without hardware, and a reboot is always enough.
4. **Multi-value and linked ADLX features.** *[call]* One curated row and one tweak id per **feature** (e.g. Chill =
   on/off + min FPS + max FPS). The before value is a snapshot of the whole feature, **plus the features ADLX can
   switch off as a side effect** (Anti-Lag, Chill and Boost are snapshotted together whenever any of them changes;
   ADLX exposes per-feature `IsSupported`/`IsEnabled` so the group's state can be read before and after). Revert
   restores the whole snapshot.
5. **Partial availability.** *[call]* The AMD page shows when an AMD GPU (`VEN_1002`) is present and at least one of
   ADLX, ADL or the UMD key works. Each tab shows its own "not available: <reason>" when its backend fails. Navigation
   gets a separate `AmdAvailable` flag beside the NVIDIA one.
6. **Parity extras are in scope** (the owner chose full parity): the Games tab's "changed by you or another tool" list,
   and **export/import** of a game's changed settings, with the same size cap and strict validation as the NVIDIA
   export, in its own `amd` format (not interchangeable with NVIDIA exports).

## 7. Left to the builder

Exact ADLX vtable ordering (from the SDK headers), the first-GPU rule for multi-AMD-GPU systems, how many UMD names
to seed, row layout details, and which community sources are good enough for `amd-profile-properties.yaml` (two
independent sources, or one plus AMD's own predefined profiles, per entry).
