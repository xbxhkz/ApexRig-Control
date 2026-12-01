# ApexRig-Control — Design

Date: 2026-12-01
Status: Draft for approval

## 1. Intent

ApexRig-Control is a free, open-source, all-in-one Windows 11 tuning tool, released publicly. It replaces the usual pile of separate utilities (tweak scripts, power plan editors, MSI mode tools, NVCleanInstall, NVIDIA Profile Inspector) with one app.

What sets it apart is **honesty about consequences**. Every toggle explains in plain language:

- what it does,
- what else it affects,
- what it can break, for example "disabling this kills Wi-Fi" or "this stops Xbox Game Bar from recording",

before the user flips it. Where possible, the app checks those consequences against the user's actual PC. For example, it warns loudly if you're on Wi-Fi right now. The audience is the general public, including people who don't fully understand what they're changing. Safety and clarity therefore come before raw tweak count, though the tweak count should still be very large.

## 2. Goals

1. **A huge, well-documented tweak catalog.** The target is 250+ entries at 1.0, growing after release. Every entry has:
   - a description,
   - implications,
   - what it breaks and what it depends on,
   - a risk tier,
   - whether it needs a reboot,
   - the Windows versions it applies to.
2. **Risk tiers with matching friction.** Toggles queue changes, and an Apply button commits them as a batch (§7.4).
   - Safe: no extra warning on Apply.
   - Advanced: hidden behind an "Advanced" switch, with an inline warning.
   - Critical (can brick Windows or stop it booting): a blocking popup that explains the worst case and how to recover, plus a deliberate confirmation (type to confirm or hold the button). A restore point is always taken first.
3. **Everything is reversible.** Before changing anything, the app records the original value of every touched setting, so it can revert one tweak, one preset, or everything. A System Restore point is taken before each batch.
   - **Decided:** if a restore point can't be created, Safe and Advanced batches continue and the result screen reports it.
   - Batches that include a **Critical** tweak are **blocked**. The popup offers three ways forward:
     1. enable System Restore on C:,
     2. lift the 24-hour limit for this one point (`SystemRestorePointCreationFrequency`; this is shown as a change and journaled), or
     3. tick "I have my own backup — proceed anyway". Ticking it is logged in the journal.
   - Nothing changes the restore-point policy without the user's OK.
4. **Live, context-aware warnings.** Catalog entries declare conditions such as "on Wi-Fi", "laptop on battery", "BitLocker on" or "Hyper-V/WSL in use". The app checks them and raises or lowers each warning to match.
5. **One-click presets.** Built-in and user-made presets. Before applying, a preset shows the combined impact, every warning that applies, and anything that needs a reboot.
6. **Power profiles.**
   - Create and edit custom power plans, including hidden settings: core parking, boost mode, processor min/max state, USB selective suspend, PCIe link state power management, and so on.
   - Ship an ApexRig performance plan.
7. **MSI interrupt tooling.**
   - List PCI(e) devices with their current interrupt mode (line-based or MSI/MSI-X), MSI vector limit, interrupt priority and affinity policy.
   - Toggle MSI mode per device.
   - Include a reference database saying which device classes benefit and which are known to misbehave.
8. **NVIDIA driver builder** (our own NVCleanInstall-style feature):
   - Detect the GPU and list official drivers.
   - Download from NVIDIA and verify the signature.
   - Let the user choose components with checkboxes.
   - Build a slimmed package and install it, with options such as clean install.
9. **NVIDIA profile editor** (our own Profile Inspector-style feature): read and write driver profile settings through NvAPI DRS. A curated, explained list of common settings comes first, and the full raw setting list sits behind Advanced.
10. **Impact analysis.**
    - *Explained impact:* the documentation and live warnings above.
    - *Measured impact:* a "snapshot → apply → snapshot" comparison covering metrics the app can measure reliably on its own: idle RAM, process count, running-service count, timer resolution, DPC/ISR latency sample, and last boot duration.
11. **Desktop, taskbar, Start, File Explorer and context-menu tweaks** as full catalog categories.
12. **Two distributions:** a portable single exe and a normal installer.
13. **Looks professional:** a native-feeling Windows 11 Fluent UI with Mica, dark and light themes, and fast search.

## 3. Non-goals (v1)

- AMD and Intel GPU driver or profile tooling. The GPU pages are hidden on non-NVIDIA systems.
- Full in-game benchmarking: FPS capture, frame-time graphs during gameplay.
- Windows 10, and Windows 11 builds older than 24H2.
- ARM64 builds. x64 only.
- Remote or cloud catalog updates. The catalog ships inside each release.
- Accounts, cloud sync, or any server component.
- Localization. English only for v1, but strings are kept out of the code so it can be added later.
- **Fully disabling Microsoft Defender** (including Tamper Protection workarounds).
  - **Decided:** left out. Defender-disable tooling is the most common reason tweak tools get flagged as malware, and this tool is free, public and unsigned.
  - Other security trade-offs *are* in scope as **Critical**: VBS / Memory Integrity, CPU mitigations (Spectre/Meltdown), SmartScreen and similar. Each one explains the security cost plainly.

## 4. Anti-goals (failure even if it "works")

- **A tweak that silently breaks something.** Any known side effect missing from its card is a bug.
- **A change that can't be undone.** If the app can't record and restore an original value, the tweak doesn't ship.
  - **Decided exception:** removing apps, optional features and capabilities is allowed. These ship with `reversibility: needsInternet`, are at least Advanced tier, and the card says plainly "Getting this back means reinstalling from the Microsoft Store / winget / Windows Update (internet required)".
  - Revert for these is a best-effort reinstall. Failures are reported per item, and the app never claims to have reverted when it hasn't.
- **Arbitrary script execution from catalog data.** The catalog is data, not code. See §6.2.
- **Telemetry or phoning home** beyond an opt-in update check.
- **Shipping or redistributing NVIDIA, NVCleanInstall or other third-party binaries** we have no right to redistribute.
- **A cluttered "wall of toggles"** where risky things sit next to safe things with the same look.
- **Placebo presented as fact.** Descriptions must not claim FPS gains the tweak doesn't deliver. Where an effect is disputed or tiny, the card says so.

## 5. Constraints

- **Windows 11 24H2 and later**, x64. The developer machine runs an Insider build (26300), so test against release builds as well, using Windows Sandbox or a VM.
- **Admin rights are needed** for most tweaks, restore points, MSI changes, power plans and driver installs.
- **System Restore is rate-limited:** by default, at most one restore point per 24 hours. The app must handle this: create the point only if allowed, or temporarily raise the limit (`SystemRestorePointCreationFrequency`), and clearly report when a point could not be created. If System Restore is disabled, the app offers to enable it on C:.
- **Free and open source.** MIT license recommended. Any reused material from NVIDIA Profile Inspector (MIT), such as setting names and IDs, keeps its attribution.
- **No MSIX packaging.** MSIX apps get a virtualized registry and file system, which would quietly break HKCU and system writes.
- **Unsigned at first.** Code-signing the release builds is planned but budget-dependent. Until then, the README and release notes explain the SmartScreen warning.

## 6. Approaches considered

### 6.1 Language and UI stack — chosen: C# / .NET 10 (LTS) + WPF with Fluent styling

| Option | Pros | Cons | Verdict |
|---|---|---|---|
| **C# / .NET 10 + WPF** | Built-in access to registry, services, WMI, power APIs, SetupAPI, ETW. Memory-safe. Mature Fluent/Mica styling. Same stack as the developer's NetScan app. | ~70–80 MB self-contained exe | **Chosen.** The app is mostly "talk to Windows internals", which is .NET's strength. |
| Rust + Tauri | ~10 MB, memory-safe, polished web UI | Low-level `windows-rs` for hundreds of tweak types. Web UI doesn't feel native. The web-UI-to-backend bridge is extra attack surface. | Rejected |
| Rust + egui/Slint | Small, native | Can't convincingly match the Windows 11 look | Rejected |
| C++ | Full control | Memory-safety risk, slow to build | Rejected |

Security comes from practices rather than the language: verified downloads, typed actions instead of shell strings, no runtime-loaded code, signed releases.

### 6.2 NVIDIA tooling — chosen: build our own for both

- **Driver builder:** built in-house. NVCleanInstall is closed-source freeware and can't be bundled. Downloading and launching it would push users out of the app.
- **Profile editor:** built in-house on NvAPI DRS. Profile Inspector is MIT, so its setting-name reference data can be reused with attribution.

### 6.3 Impact analysis — chosen: explained for everything + lightweight measured snapshots

Full in-game benchmarking was rejected for v1. It needs a running workload, and the results are noisy enough to mislead.

## 7. Architecture

### 7.1 Solution layout

```
ApexRig-Control/
  src/
    ApexRig.App/          WPF UI (MVVM), views, view-models, theming
    ApexRig.Core/         Catalog model, schema, apply/detect/revert engine,
                          journal, presets, live-condition evaluators
    ApexRig.Windows/      Thin typed wrappers over Windows APIs: registry,
                          services, scheduled tasks, powrprof, SetupAPI/CfgMgr,
                          WMI, bcdedit, Appx, DISM optional features, restore points
    ApexRig.Nvidia/       NvAPI P/Invoke (DRS), driver catalog lookup, download,
                          signature verify, package extraction/rebuild
    ApexRig.Metrics/      Snapshot collectors (ETW DPC/ISR, RAM, processes,
                          services, timer resolution, boot time)
  catalog/                Tweak catalog source files (one file per category)
  tests/
    ApexRig.Core.Tests/   Engine tests against fake Windows layer
    ApexRig.Catalog.Tests/  Schema + content rules for every entry
    ApexRig.Integration/  Apply→detect→revert round-trips, run in VM/Sandbox
  installer/              Inno Setup script
  docs/
```

### 7.2 Elevation

**The app runs elevated** (`requireAdministrator` manifest). There is no background service and no communication between processes. *Builder's note:* this deliberately replaces the earlier idea of "normal user until apply". A split design needs an elevated helper and a channel between the two processes, and that channel is itself a privilege-escalation risk if it isn't locked down perfectly. Since almost every action needs admin, one elevated process is the smaller attack surface.

**Which user per-user tweaks target** (*my call*):

- The elevated process may not be running as the signed-in user. This happens when a standard user approves the prompt with someone else's admin credentials, and under Windows 11 Administrator Protection, where elevated processes run under a separate system-managed account.
- So the app never writes per-user settings through `HKCU`. At startup it resolves the **interactive user's SID**, from the session that owns `explorer.exe` / `WTSGetActiveConsoleSessionId`, and writes per-user actions to `HKEY_USERS\<SID>`.
- Explorer restarts are performed in that user's session.
- The title bar shows "Tweaking: <user>".
- If the interactive user can't be determined, per-user tweaks are disabled with an explanation. Machine-wide tweaks still work.

### 7.3 The tweak catalog

The catalog is data files (YAML or JSON, the builder's call) under `catalog/`. They're compiled into the app as embedded resources and validated against a schema at build time and in tests.

**Entry fields:**

- `id` (stable, never reused), `title`, `category`, `subcategory`, `tags`
- `tier`: `safe` | `advanced` | `critical`
- `description`: what it does, plain language
- `implications`: what changes for the user, good and bad
- `breaks[]`: features or capabilities that stop working, each with a short explanation
- `dependsOn[]` / `conflictsWith[]`: other tweak IDs
- `affects[]`: tags such as Networking, Audio, Gaming, Privacy, Updates, Security, Battery, Explorer, Startup
- `requiresReboot` / `requiresSignOut` / `requiresExplorerRestart`
- `appliesTo`: min/max Windows build, editions (Home/Pro), hardware conditions (laptop, NVIDIA present, etc.)
- `evidence`: `measured` | `reported` | `disputed` | `cosmetic`, shown on the card, so placebo isn't presented as fact
- `reversibility`: `exact` (the original value is restored) | `needsInternet` (app, feature or capability removal; see §4)
- `windowsDefault`: the stock Windows value for each action, per build where it differs. Required. It's used for "set to default" and for tweaks already applied before ApexRig saw them.
- `recovery`: required for `critical`. How to recover if Windows won't boot or breaks.
- `warnings[]`: live conditions, each with a condition ID and an escalated message. Example: `{ when: "network.activeIsWifi", severity: "high", message: "You're on Wi-Fi now; this will disconnect you." }`
- `actions[]`: what applying does (typed, see below)
- `detect`: how to read the current state, normally derived from the actions

**Typed action primitives (the only things the catalog can do):**

- `registry.set` / `registry.delete` (hive, path, name, type, value)
- `service.startType` (+ optional stop)
- `scheduledTask.enable` / `disable`
- `powercfg.setting` (scheme, subgroup GUID, setting GUID, AC/DC values)
- `bcd.set` / `bcd.delete`
- `appx.remove` (per user and provisioned). It records the package family name so the app can be reinstalled from the Store or with winget.
- `optionalFeature.enable` / `disable` (DISM API)
- `capability.add` / `remove`
- `explorer.restart` (post-action)
- `custom` → names a C# handler compiled into the app, for the rare tweak that can't be expressed with primitives

Nothing in the catalog runs PowerShell, cmd, or arbitrary executables. Every primitive maps to a direct API call in `ApexRig.Windows`.

### 7.4 Engine: apply, detect, revert

- **Detect:** at startup and on refresh, read the current state of every tweak in parallel and show *Applied*, *Not applied*, *Partially applied*, or *Not applicable on this PC*.
- **Staging** (*my call*):
  - Flipping toggles, or picking a preset, adds changes to a **Pending changes** bar at the bottom of the window. It shows a count, the highest tier, and a reboot indicator, and has Review and Discard buttons.
  - Nothing touches the system until **Apply**.
  - The Tweaks page and presets share this single apply path, so every batch gets one confirmation and one restore point.
- **Apply (batch):**
  1. Check dependencies and conflicts.
  2. Evaluate live conditions and show the confirmation. The friction level matches the highest tier in the batch.
  3. Create a restore point, with the rate-limit handling from §5.
  4. Write each original value to the journal *before* changing it.
  5. Apply.
  6. Re-detect to confirm.
  7. Show the results, including anything that needs a reboot.
- **Journal:** an append-only record of every change with its before and after values and a timestamp. Each entry is tagged with its target: machine-wide, or the user's SID. It lives in `%ProgramData%\ApexRig-Control\`, with admin-only ACLs, for installed builds, and in `.\ApexRig-Data\` beside the exe for portable builds. It's one journal per machine, not per profile, because the elevated account's `%LOCALAPPDATA%` may not belong to the signed-in user. The journal is what makes "revert this tweak", "revert this preset" and "revert everything" possible, even with no restore point.
- **Revert** replays the original values from the journal. For a tweak that was already applied when the app first saw it, revert means "set to the Windows default", using a default value stored in the catalog.

### 7.5 Presets

- **Built-in presets** (builder to finalize the contents): *Balanced Gaming*, *Competitive / Low Latency*, *Privacy*, *Debloat (Light)*, *Debloat (Aggressive)* (advanced), *Laptop Battery*.
- **Revert all vs Windows Defaults** (*my call*):
  - **Revert all** (History page) undoes only what ApexRig changed, using the journal.
  - **Windows Defaults** is a separate, Advanced action. It sets every applicable catalog entry to its `windowsDefault`, including settings changed by other tools. It previews the full list first like any preset, and it never reinstalls removed apps automatically.
- **User presets:** create from the current selection, then export and import as JSON. Imported presets may contain only catalog tweak IDs and values, never actions.
- **Preview** before applying: a list of changes, the combined `breaks[]`, live warnings, the highest tier, and whether a reboot is needed.

### 7.6 Power profiles page

- List, duplicate, rename, delete and activate power plans through the `powrprof` APIs.
- Show hidden settings by clearing their "hidden" attribute, and edit them with explanations taken from a small built-in reference.
- Ship an ApexRig High Performance plan built from Ultimate Performance plus tuned settings.
- On laptops, warn about battery and heat.

### 7.7 MSI interrupt page

- List PCI devices through SetupAPI/CfgMgr32: name, class, location, driver, and current interrupt type and vector count where they can be found.
- For each device, read and write `Device Parameters\Interrupt Management\MessageSignaledInterruptProperties\MSISupported`, `MessageNumberLimit`, and `Affinity Policy` (`DevicePriority`, `DevicePolicy`, `AssignmentSetOverride`).
- **Reference database** (data file): device class, typical benefit, known-problem hardware, and whether the device's driver usually enables MSI by default. A missing or wrong setting on a storage controller can stop Windows from booting, so that class is `critical` tier.
- Every change goes through the same journal and restore-point flow and needs a reboot.

### 7.8 NVIDIA driver builder

1. Detect the NVIDIA GPU(s) through PCI vendor and device ID and the installed driver version.
2. Ask NVIDIA's public driver lookup service for the available drivers: Game Ready or Studio, standard or DCH. *Builder to confirm the current endpoint.*
3. Download over HTTPS from an NVIDIA domain only, and verify the Authenticode signature (signed by NVIDIA Corporation, valid chain) before extraction.
4. Extract the package. It's a 7-Zip self-extractor. *Builder to choose:* a .NET library, if it handles NVIDIA's compression filters, or bundling the official 7-Zip `7za.exe` (LGPL, redistributable).
5. Component picker. Each component is explained, and the core display driver is required. Components include:
   - telemetry
   - NVIDIA App / GeForce Experience
   - HD Audio
   - PhysX
   - USB-C/VirtualLink
   - Shield / FrameView SDK
   - 3D Vision leftovers
6. Install options: clean install, silent, and post-install tweaks such as disabling driver telemetry tasks (these are catalog tweaks).
7. Rebuild the package (prune folders, edit the setup config) and run NVIDIA's installer.

**Known risk, needs a spike first:** newer NVIDIA installers may check their setup configuration against a signature, so editing it could make setup refuse to run. Before building this page, the builder must prove the strip-and-install flow on a current driver. If editing the config is blocked, fall back to installing with NVIDIA's own component flags or removing components after install.

### 7.9 NVIDIA profile editor

- NvAPI DRS through P/Invoke to `nvapi64.dll`: open session, load settings, enumerate profiles and apps, get and set settings, save.
- **Curated view** (default): about 20–30 commonly tuned settings with explanations and evidence levels. Examples: Low Latency Mode, Power management mode, Shader cache size, Texture filtering quality, Threaded optimization, V-Sync, Max frame rate.
- **Raw view** (Advanced): every setting with its hex ID, using name data adapted from Profile Inspector's `CustomSettingNames` (MIT, attributed). Flags known to be dangerous, such as forcing ReBAR on unsupported titles, are `critical`.
- Global profile plus per-game profiles. Profile export and import. Changes are journaled the same way.

### 7.10 Impact page

- **Explained:** for each applied preset or batch, a summary of what was changed and what it affects.
- **Measured snapshot:** the user starts a snapshot (about 60 seconds idle), applies changes, reboots if needed, then takes a second snapshot. The app shows the differences:
  - idle committed RAM
  - process count
  - running services
  - current timer resolution
  - DPC/ISR latency, average and max, through an ETW kernel session
  - last boot duration, from the Diagnostics-Performance event log
- The page states clearly that idle measurements aren't gaming benchmarks.

### 7.11 UI

Left navigation with these pages:

- **Dashboard:** system summary, health, active preset, pending reboot
- **Tweaks:** category tree, search, filters for tier, affects, applied state and evidence level
- **Presets**
- **Power**
- **Interrupts (MSI)**
- **NVIDIA Driver**
- **NVIDIA Profiles**
- **Impact**
- **History & Restore:** journal, revert, restore points
- **Settings:** Advanced switch, theme, update check, data location

The **Advanced switch** sits in the top bar. Turning it on shows a one-time explanation.

The **tweak card** shows the title, toggle, tier badge, description, an expandable "What this affects / What it breaks" section, live warnings, reboot icon, evidence badge, and the Windows versions it applies to.

The **Critical popup** is modal and covers:
- the worst case
- recovery steps
- that a restore point will be created

Confirmation is "type the tweak name" or "hold the button for 3 seconds" (builder's call).

Styling: Fluent with Mica backdrop, dark and light themes following the system. *Builder's call:* the WPF-UI library (lepoco) versus .NET's built-in WPF Fluent theme. Prefer whichever gives a NavigationView, InfoBars and dialogs with the least custom work.

### 7.12 Distribution and updates

- **Portable:** a self-contained single-file `ApexRig-Control.exe` (x64). If an `ApexRig-Data` folder or a `portable.flag` file exists beside the exe, data is stored there.
- **Installer:** Inno Setup, per-machine install to Program Files, with a Start menu shortcut and an uninstaller. The uninstaller asks whether to keep the journal. It never reverts tweaks silently. It points users to "Revert all" in the app first.
- **Releases:** GitHub Releases with SHA-256 checksums published. Code signing is added when budget allows.
- **Update check:** off until the user opts in at first run. It only queries the GitHub Releases API for the latest version and opens the release page. There's no auto-download.

## 8. Testing

- **Catalog tests:** every entry passes the schema. Every `critical` entry has `recovery`. Every entry has non-empty `description` and `implications`. IDs are unique. Every `dependsOn` and `conflictsWith` target exists.
- **Engine unit tests** run against a fake Windows layer: journal ordering, revert correctness, dependency and conflict resolution, tier friction selection.
- **Integration round-trips** run in Windows Sandbox or a Hyper-V VM on 24H2 and 25H2 release builds. For each tweak: detect → apply → detect (expect applied) → revert → detect (expect original). They run per category and are tagged so destructive ones only run in disposable VMs.
- **Manual test checklist** for the NVIDIA builder, MSI changes and power plans on real hardware.

## 9. Suggested build order

1. Core engine, typed actions, journal, restore points, catalog schema, and the UI shell with the Tweaks page. First ~80 tweaks.
2. Presets and the Impact page (explained, then measured).
3. Power profiles and the MSI interrupt page.
4. Portable and installer packaging plus the GitHub release pipeline. Done early so test builds can be shared.
5. NVIDIA profile editor.
6. NVIDIA driver builder, starting with the signature/strip spike.
7. Catalog expansion to 250+ entries, polish, docs.

## 10. Decisions log

**Decided by the owner:**

- Free, public, open source. Risky tweaks go behind an Advanced switch. Critical tweaks get a blocking popup.
- C# / .NET 10 + WPF.
- Build our own NVIDIA driver builder and profile editor.
- Impact analysis is explained for everything, plus lightweight measured snapshots.
- App, feature and capability removal ships with a "needs internet to undo" label.
- Critical tweaks are blocked when no restore point can be made, with the enable, lift-limit and "own backup" overrides.
- Security trade-off tweaks are included as Critical. Full Defender-disable is excluded.

**Calls made by the designer (open to change):**

- The app always runs elevated.
- Per-user tweaks target the interactive user through `HKEY_USERS\<SID>`.
- Toggles stage changes into a Pending bar, and Apply commits them.
- One machine-wide journal in ProgramData.
- "Revert all" is journal-based. "Windows Defaults" is separate.
- `windowsDefault` is required on every entry.
- MIT license.
- Inno Setup, not MSIX.
- No remote catalog.
- The update check is opt-in.

## 11. Left to the builder

- Catalog file format (YAML vs JSON) and exact schema syntax.
- WPF-UI library vs the built-in Fluent theme.
- Critical-confirm interaction (type-to-confirm vs hold-to-confirm).
- Contents of the built-in presets and the initial tweak list per category, within the categories below.
- 7z extraction approach for NVIDIA packages.
- NVIDIA driver lookup endpoint details.

**Catalog categories to cover:** Privacy & Telemetry · AI features (Copilot, Recall, etc.) · Performance & Gaming · Services · Scheduled Tasks · Network · Power · Input (mouse/keyboard) · GPU & Display (HAGS, MPO, etc.) · Audio · Visual Effects & Desktop · Taskbar & Start · File Explorer · Context Menu · Notifications · Windows Update · Security & Defender (mostly advanced/critical) · Bloatware/Apps · Optional Features · Storage & Memory · Boot (BCD) · Edge.
