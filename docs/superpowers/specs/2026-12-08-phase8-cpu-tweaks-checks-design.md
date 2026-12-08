# ApexRig-Control — Phase 8: Intel and AMD CPU tweaks, checks and warnings

Date: 2026-12-08. Status: draft for owner review.

## 1. Intent

ApexRig's tweaks are vendor-neutral today, and the Power page already covers the CPU power settings every CPU shares
(processor state, boost mode, core parking, energy performance preference). The owner wants separate **Intel CPU**
and **AMD CPU** categories for what is specific to each vendor, for **other people** running ApexRig on hardware the
owner may not have.

Research (2026-12-08) found only a handful of real vendor-specific *tweaks*. Most vendor-specific value is in
**knowing which CPU this is**: telling people about a problem ApexRig can't fix itself (a BIOS update), or warning
them that an existing tweak hurts their CPU. So this phase adds tweaks **plus checks and warnings** (owner's pick).

This is the first of three phases the owner asked for: CPU (this one), then AMD GPU, then Intel GPU, each on par
with the NVIDIA tab. The GPU phases get their own designs.

## 2. Goals

1. ApexRig identifies the CPU: vendor, model name, microcode revision, whether it is an Intel hybrid
   (performance + efficiency cores), and whether it is an AMD X3D chip with two CCDs.
2. Two new Tweaks categories, **Intel CPU** and **AMD CPU**. Only the category matching this PC's CPU is shown.
3. A new catalog item kind, the **check**: a card that tells you something about your PC and how to fix it, with
   no Apply button. Checks live in the CPU categories next to that vendor's tweaks.
4. A one-line **Dashboard note** whenever a check finds a problem, linking to the category, so a serious issue is
   never missed.
5. **CPU-aware warnings** on existing tweaks, through the catalog's existing `warnings: when:` mechanism.
6. The first content set (§6).

## 3. Non-goals

- GPU work for AMD or Intel (phases 9 and 10).
- BIOS settings, overclocking, undervolting, or writing microcode. ApexRig tells people what to do in the BIOS; it
  never changes firmware.
- Per-game CPU affinity or a process-pinning tool (Process Lasso territory).
- Duplicating the Power page's shared CPU settings as Intel or AMD tweaks.
- Checks outside the CPU (the mechanism allows it later; this phase ships CPU checks only).

## 4. Anti-goals (failure even if it works)

- **Snake oil.** A tweak whose effect isn't backed by a vendor, Microsoft or a measured source doesn't ship, or
  ships marked `disputed`. No "Ryzen boost" registry myths.
- **A wrong check.** Telling someone their CPU is affected when it isn't, or that it's fine when it isn't, is worse
  than no check. A check that can't tell (unknown model, unreadable microcode) says so; it never guesses.
- **Alarm without a fix.** Every check that finds a problem says exactly what to do.
- **Showing the other vendor's category** (an AMD user scrolling past Intel cards).

## 5. Approaches considered (owner picked 1)

1. **Checks as cards in the new CPU categories on the Tweaks page** (chosen), plus a one-line Dashboard note when a
   check finds a problem. Reuses the Tweaks page, search and filters; small UI work. Its weakness, that people who
   never open the category miss a check, is what the Dashboard note covers.
2. **A new CPU page** showing the detected CPU, its checks, its tweaks and links into the Power page. Clearest home,
   but a whole page for a few items, and it splits CPU tweaks off from every other tweak.
3. **A "Your PC" panel on the Dashboard** for checks, with tweaks in the catalog. The most visible, but checks and
   tweaks end up in two places.

## 6. Design

### 6.1 CPU detection (`ApexRig.Windows`, new `CpuInfo`)

- Vendor and name: `HKLM\HARDWARE\DESCRIPTION\System\CentralProcessor\0` → `VendorIdentifier`
  (`GenuineIntel` / `AuthenticAMD`) and `ProcessorNameString`; `Win32_Processor` as the fallback.
- Microcode revision: the same key's `Update Revision` (REG_BINARY). The builder confirms the byte layout on both
  vendors before any check depends on it.
- Intel hybrid: `GetLogicalProcessorInformationEx(RelationProcessorCore)` reports more than one `EfficiencyClass`.
- AMD X3D with two CCDs: the model name matched against a list in a new embedded reference,
  `catalog/cpu-reference.yaml` (7900X3D, 7950X3D, 9900X3D, 9950X3D, plus later models added there). Single-CCD X3D
  chips (7800X3D, 9800X3D) don't count: they have no cache-vs-frequency choice.
- Detection is pure parsing over values read once at startup. The parsing lives in `ApexRig.Core` and is unit
  tested from recorded strings; only the reads are in `ApexRig.Windows`.

### 6.2 Conditions (extend `KnownConditions`)

`cpu.intel`, `cpu.amd`, `cpu.intelHybrid`, `cpu.amdDualCcdX3d`, plus one condition per check (for example
`cpu.raptorLakeVminRisk`), computed by the check's logic in code. As with today's conditions, a value that can't be
read counts as false for `requires`. Checks use their own three-way result (§6.3), so "couldn't tell" never
reads as "fine".

### 6.3 Checks (new catalog item kind)

- YAML in `catalog/cpu-checks.yaml`: `id` (`check.<vendor>.<name>`), `title`, `category`, `requires` (vendor
  condition), `severity` (info / medium / high), `problem` (text shown when the check fails), `fix` (steps),
  `ok` (text shown when it passes), `sources` (links). The text lives in YAML; the logic lives in code, keyed by id.
  The validator rejects a check id that has no code behind it, and code with no YAML entry.
- Result: **Problem**, **OK** or **Unknown** (with the reason, e.g. "this model isn't in ApexRig's list"). Unknown
  is shown as Unknown, never as OK.
- Checks don't touch the engine, the journal or History: there is nothing to apply or undo.
- Cards: same look as tweak cards, a severity icon instead of the checkbox, the problem/OK text, and an expandable
  "How to fix" with the steps and sources. Sorted to the top of their category; problems first.
- Checks re-run with the catalog's existing refresh (no background polling).

### 6.4 Categories

`Intel CPU` and `AMD CPU` hold that vendor's tweaks and checks. A category whose items all `require` the other
vendor's condition is hidden, not shown disabled (anti-goal). On a PC whose vendor can't be read, both are
hidden.

### 6.5 Dashboard note

When any check returns Problem: one line in the Dashboard's status area, e.g. "⚠ Your CPU needs a BIOS update —
see Tweaks › Intel CPU", worded from the highest-severity failing check, and linking to that category. Nothing
shows when all checks are OK or Unknown.

### 6.6 First content set

The builder verifies every claim against the sources named here before writing it; anything that can't be verified
is dropped, not softened.

**Intel CPU**
- *Check, high:* **13th/14th gen desktop instability (Vmin shift).** Shown only on 13th and 14th gen Core
  *desktop* chips (`requires: cpu.raptorLakeDesktop`, recognised by model name). Every other Intel CPU (12th gen and
  older, Core Ultra, all mobile chips) doesn't see the card at all. Among the chips that do see it:
  - **On Intel's affected list:** Problem when the microcode is older than the latest fix (0x12F at the time of
    writing; 0x12B was the main fix), OK once it's at or past it.
  - **Listed by Intel as unaffected:** OK.
  - **On neither list, or microcode unreadable:** Unknown, with the reason.
  Fix: update the BIOS from the board maker and use the Intel Default Settings profile. Sources: Intel's root-cause
  posts (community.intel.com), Intel's affected-processor list. Both lists go in `cpu-reference.yaml`.
- *Tweaks (hybrid only, advanced, evidence disputed):* Windows' hidden **heterogeneous thread scheduling policy**
  and **short-running thread scheduling policy** power settings, as a "prefer performance cores" tweak using the
  catalog's existing `powercfg.setting` action. The same two settings also go into the Power page's
  `power-settings.yaml` reference, shown only on hybrid CPUs. Description is plain that Windows' default usually does
  well and that results vary by game.

**AMD CPU**
- *Check, medium (dual-CCD X3D):* **AMD's V-Cache driver is missing.** Problem when the `amd3dvcache` service isn't
  installed: games may run on the wrong CCD. Fix: install AMD's chipset driver.
- *Warnings (dual-CCD X3D)* on the existing tweaks that stop Windows recognising games
  (`perf.game-mode.disable`, `perf.game-bar-controller.disable`, `perf.game-dvr.disable`, whichever the builder
  confirms AMD's driver relies on): "On your <model>, AMD's driver uses Windows' game detection to move games onto the
  cache cores." Severity medium.
- *Tweak (dual-CCD X3D, advanced, evidence reported), owner-gated:* **Prefer the cache cores** through
  `HKLM\SYSTEM\CurrentControlSet\Services\amd3dvcache\Preferences\DefaultType`. Nobody on the project has an X3D
  chip, so a wrong value would ship backwards and push games onto the wrong cores. The builder gathers the evidence
  for which value means cache and which means frequency (community tools' source code, published measurements) and
  puts it in the PR. **The owner decides** whether it's enough. Approved: the tweak ships, and the X3D check's fix
  text mentions it. Not approved: the tweak is removed before merge, and the fix text points to the BIOS option
  ("CPPC Dynamic Preferred Cores") instead. The task is planned last, so dropping it touches nothing else.

### 6.7 Testing

- Unit: CPU name/microcode parsing from recorded strings: Intel 14th gen desktop affected (old and fixed
  microcode), Intel 13th gen desktop listed unaffected, Intel Raptor Lake desktop on neither list (Unknown), Intel
  mobile and 12th gen and Core Ultra (e.g. the owner's "Intel(R) Core(TM) Ultra 9 275HX": card hidden), Ryzen
  dual-CCD and single-CCD X3D, unknown vendor; each check's Problem/OK/Unknown; validator rules for checks;
  category hiding; Dashboard note wording and absence.
- App: view-model tests for check cards and the Dashboard note with fake CPU info.
- Screenshots of both categories and the Dashboard note with faked Intel and AMD CPUs.
- Real hardware: the owner's PC covers one vendor; the other is tested with faked detection only, and the PR says
  so.

## 7. Constraints

- Same rules as every catalog tweak: evidence tier, plain implications, exact undo.
- No new dependencies; detection uses the registry, WMI and kernel32, as the app already does.
- Windows 11 24H2+, x64 (unchanged).

## 8. Decisions log

- Checks + warnings, not tweaks only (owner, 2026-12-08).
- Approach 1 + Dashboard note (owner, 2026-12-08).
- CPU first, then AMD GPU, then Intel GPU as separate phases, all for other people's hardware (owner, 2026-12-08).
- The other vendor's category is hidden, not disabled (builder's call, recorded here).
- The X3D preference tweak ships only if the owner approves the evidence in the PR (owner, 2026-12-08).
- The Intel instability check appears only on 13th/14th gen desktop chips; Unknown only for those on neither of
  Intel's lists (builder's call after review, recorded here).
- The owner's PC (Core Ultra 9 275HX, Intel) is the only real hardware; AMD is tested with faked detection.

## 9. Left to the builder

- Exact card layout for checks within the existing card style.
- The CPU reference YAML schema details, and file names beyond those given here.
- Which existing game-detection tweaks get the X3D warning (§6.6), after checking.
- The exact affected Intel model list and microcode thresholds, from Intel's sources at build time.
