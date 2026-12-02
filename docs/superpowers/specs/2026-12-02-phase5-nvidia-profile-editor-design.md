# ApexRig-Control — Phase 5: NVIDIA Profile Editor

Builds on the main spec (`2026-12-01-apexrig-control-design.md`, §6.2, §7.9). Follows the Phase 3 pattern
(dynamic tweaks for power/MSI) for how changes are staged, applied, journaled and reverted.

## 1. Intent

Let people see and change NVIDIA driver profile settings (what NVIDIA Profile Inspector does) inside ApexRig,
with ApexRig's safety: every change previewed, restore-pointed, journaled and revertible, and every curated setting
explained honestly.

The owner wants all three uses — **explore every setting**, **set system-wide defaults**, **tune specific games** —
and **exploring is what the page opens on**.

## 2. Spike findings (2026-12-02, RTX 5080 Laptop GPU, driver 32.0.16.2114)

A throwaway read-only console spike called `nvapi64.dll` directly via `nvapi_QueryInterface`:
- All needed functions resolved with the NVAPI SDK ids: Initialize `0x0150E828`, DRS_CreateSession `0x0694D52E`,
  DRS_LoadSettings `0x375DBD6B`, DRS_GetCurrentGlobalProfile `0x617BFF9F`, DRS_GetProfileInfo `0x61CD6FD6`,
  DRS_GetNumProfiles `0x1DAE4FBC`, DRS_EnumSettings `0xAE3039DA`, DRS_EnumAvailableSettingIds `0xF020614A`,
  DRS_GetSettingNameFromId `0xD61CBE6E`, DRS_DestroySession `0xDAD9CFF8`.
- Struct sizes: `NVDRS_SETTING` v1 = 12320 bytes, `NVDRS_PROFILE` v1 = 4116 bytes (version = size | 1<<16).
- 8051 profiles load. The global ("Base Profile") had 8 settings explicitly set (DLSS-FG/Streamline overrides,
  most likely from the NVIDIA App).
- `EnumSettings` returns only settings **set** on a profile. `EnumAvailableSettingIds` returns the driver's
  **128 public** settings, all with driver-provided names. Hidden settings (no public name) appear only when a
  profile sets them — that is what Profile Inspector's name list is for.
- Reading needs no admin; writing does (the app is elevated anyway).

## 3. Goals

- **Explore view (opens first):** a profile picker defaulting to the global profile, and a searchable list of every
  setting: the 128 public ones plus any setting the profile sets. Each row: name (driver name, else Profile Inspector
  name, else "Unknown setting"), hex id, current value, driver default, a **Changed** marker, and where the value
  comes from (this profile / global / driver default). Filters: search text, "changed only". Read-only unless
  Advanced mode (same rule as the Interrupts page).
- **Curated view:** ~25 commonly tuned settings with explanation, implications, evidence level (measured / reported /
  disputed / cosmetic), tier, and friendly value labels — e.g. Low Latency Mode, Power management mode, Max frame
  rate, Shader cache size, Texture filtering quality, Threaded optimization, V-Sync, G-SYNC, Background max frame rate.
  Edits the global profile.
- **Games view:** search the profiles (fast over 8000+), show which ones the user (or another tool) changed, and
  edit a profile with both the curated and the raw list.
- **Safety:** every change becomes a dynamic tweak (like Power/MSI) staged in Pending, with preview, restore point
  (Critical only), journal and History revert. Revert puts back the exact previous state, including "not set".
- **Export/import** a profile's ApexRig-changed settings as a small JSON file; import stages changes into Pending
  (never writes directly) and is size-capped and strictly validated (untrusted input to an elevated app).
- **Dangerous settings** (curated list) are Critical with recovery text; unknown hidden settings are Advanced.
- The page is **hidden on PCs without an NVIDIA GPU** or without `nvapi64.dll`.

## 4. Non-goals (this phase)

- Creating or deleting profiles, adding/removing apps to profiles. (Profiles NVIDIA ships cover nearly every game;
  editing existing ones is the 90% case.)
- Editing string/binary settings — shown read-only.
- AMD/Intel. The driver builder (Phase 6).

## 5. Anti-goals

- Writing to the driver without the user seeing the change in Pending first.
- A change ApexRig can't put back exactly (including deleting a setting that wasn't set before).
- Claims about FPS gains a setting doesn't deliver (disputed effects say so).
- Shipping Profile Inspector code or binaries. Only its MIT-licensed setting-name data, attributed.

## 6. Approaches considered

| | Approach | Trade-off |
|---|---|---|
| **A (chosen)** | Call `nvapi64.dll` directly via `nvapi_QueryInterface`, ids/structs from NVIDIA's MIT-licensed NVAPI SDK | Most code, fully ours and testable; proven by the spike |
| B | NvAPIWrapper.Net | Less code; unmaintained since ~2021, partial DRS, uncertain on 50-series |
| C | Drive Profile Inspector | Ruled out by the main spec (third-party binary) |

Owner picked **A**.

## 7. Design

### 7.1 Native access (`ApexRig.Windows/Nvidia`)

- `NvApi` resolves function pointers once via `nvapi_QueryInterface`; a missing function → feature unavailable
  (page hidden, reason logged), never a crash.
- `NvidiaDrs : INvidiaDrs` wraps one DRS session per operation (create → load → work → [save] → destroy), so
  ApexRig never holds the driver's settings store open, and changes made by the NVIDIA App between operations
  are seen.
- Core interface (`ApexRig.Core.Platform.INvidiaDrs`): `IsAvailable`, `Profiles()` (name, isPredefined,
  app count, settings count), `GlobalProfileName`, `Settings(profile)`, `AvailableSettings()` (id, name, valid
  values with names), `Read(profile, id)` → `(uint? value, bool isSet)`, `Write(profile, id, uint)`,
  `Unset(profile, id)` (restores the driver default), `Save()` included in write/unset.
- Profiles are addressed by **name** (DRS handles are per-session). DWORD settings only for writes.

### 7.2 Engine

- New action `NvidiaSettingAction(string Profile, uint SettingId, uint Value)` and snapshot
  `NvidiaSnapshot(string Profile, uint SettingId, uint? OriginalValue)` (null = was not set → revert calls `Unset`).
- `ActionDispatcher` gains `INvidiaDrs` (null-object default like `NoPowerAccess`); the executor's
  snapshot/catalog match checks profile + setting id.
- Windows Defaults never touches NVIDIA settings (same rule as power).

### 7.3 Dynamic tweaks

- `NvidiaTweakSource : IDynamicTweakSource` — `Request(profile, settingId, value)`, persisted in the data folder
  (`nvidia-requests.json`, validated on load) like Power/MSI. Id: `nvidia.<first 10 hex of SHA-256(profile)>.<id hex>`.
  Title: "<profile>: <setting name> → <value label>". Tier from the curated reference, else Advanced; Critical
  entries carry recovery text. `Restart`: None (most settings apply on next game launch; the card says so).

### 7.4 Reference data

- `catalog/nvidia-settings.yaml`: the curated ~25, with id, title, description, implications, evidence, tier,
  value labels (value → label), optional recommended value, and Critical entries with recovery.
- `catalog/nvidia-setting-names.xml` (or converted YAML): Profile Inspector's `CustomSettingNames.xml` (MIT),
  fetched once from its repository, reviewed, converted to id → name (+ value labels where present), attributed in
  THIRD-PARTY-NOTICES. Used only for names/labels of settings the driver doesn't name.

### 7.5 UI

- New nav item "NVIDIA" after Interrupts (icon from WPF-UI, verified to exist), visible only when available.
- Page tabs: **Explore** (default) · **Curated** · **Games**. Explore lists via virtualization (fast with
  thousands of rows). An editor per row: a value picker when labels are known, otherwise a hex/decimal box with
  validation; "Stage change" adds to Pending. "Reset to driver default" stages an Unset.
- Same glass style as Power/Interrupts.

### 7.6 Testing

- Fake `INvidiaDrs` for engine/source/view-model tests: capture/apply/revert incl. not-set → set → revert unsets;
  persistence round trip and hostile file entries; Windows Defaults excludes NVIDIA; page hidden when unavailable.
- Integration tests (gated `APEXRIG_VM`, real NVIDIA GPU, read-only by default): profiles load, global profile
  readable, 128+ available settings named. A write round trip on a throwaway setting in a scratch profile only under
  `Gate.VmAdmin`.
- Self-test: NVIDIA availability is reported (PASS or SKIP "no NVIDIA GPU"), never FAIL on a non-NVIDIA runner.

## 8. Decided by the owner

- Approach A, after the read-only spike.
- All three uses; the page opens on Explore.
- (Main spec) global + per-game profiles, curated + raw views, export/import, journaled changes, dangerous flags
  Critical, Profile Inspector name data reused with attribution.

## 9. Calls made by the designer (open to change)

- Changes go through Pending like power/MSI (not instant writes like Profile Inspector).
- Explore is read-only until Advanced mode.
- No profile create/delete or app management this phase.
- DWORD settings editable; string/binary read-only.
- One DRS session per operation; profiles addressed by name.
- Curated view edits the global profile; game tuning happens in the Games view.

## 10. Builder questions settled by the designer

(The reviewer subagent was cut off by a usage limit; the designer did the builder read.)

- **Which "global" profile.** The user can pick a different global profile than "Base Profile"; Curated and the
  Explore default use whatever `DRS_GetCurrentGlobalProfile` returns, and the page says which one by name.
- **Curated setting ids and values** come from NVIDIA's MIT-licensed NVAPI SDK header `NvApiDriverSettings.h`
  (ids, value names), cross-checked against the 128 driver-provided names on the dev PC.
- **Profile renamed or removed** (driver update, clean install, NVIDIA App): its tweaks disappear on refresh and a
  revert is Skipped with a plain message, the same as a deleted power plan. A clean driver install resets values;
  ApexRig then shows those tweaks as not applied — it never silently re-applies.
- **Settings another tool keeps rewriting** (e.g. the NVIDIA App's DLSS overrides): ApexRig shows the current value
  honestly; if it changes behind ApexRig's back the tweak reads "not applied". The Explore view labels settings
  ApexRig didn't set so users can tell.
- **"Which games were changed"** needs every profile's settings; it's loaded once in the background with a progress
  indicator and cached until the next refresh (the spike loaded 8051 profile headers instantly; settings are larger).
- **Export scope:** the non-default DWORD settings of one profile (what the user sees as Changed), not just
  ApexRig's. Import stages only settings whose ids are DWORD and known (public or Profile Inspector named), capped
  at 1 MB / 500 entries.
- **Profile Inspector data:** fetched once by the builder from its GitHub repository at a pinned commit, read in full
  before committing, converted, and attributed. No network access at build or run time.
