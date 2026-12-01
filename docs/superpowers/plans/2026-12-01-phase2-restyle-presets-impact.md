# ApexRig-Control Phase 2 — Restyle, Presets & Impact Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Restyle the app into the dark glass "Apex" theme with the signature gradient toggle and motion, then add one-click Presets (including the Windows Defaults reset) and the Impact page (explained impact plus measured before/after snapshots).

**Architecture:**
- **Theme**: a single C# token source (`ThemeTokens`) feeds the XAML resource dictionaries. Global implicit styles restyle every existing WPF-UI control, including `ToggleSwitch`.
- **Motion**: all animations go through a `Motion` helper gated by a `MotionPolicy` service.
- **Presets and Impact logic** live in pure Core namespaces (`ApexRig.Core.Presets`, `ApexRig.Core.Impact`), tested with fakes. Windows metric collectors live in `ApexRig.Windows.Metrics`.
- **ApplyFlow** now takes the change set to apply, so presets, resets and History reverts run as their own batches.

**Tech Stack:** Same as Phase 1 (.NET 10, WPF, WPF-UI 4.3.0, CommunityToolkit.Mvvm 8.4.2, YamlDotNet 18.1.0, System.Management 10.0.15, xunit.v3 + Shouldly on Microsoft.Testing.Platform). New dependency: **Microsoft.Diagnostics.Tracing.TraceEvent 4.0.2** (MIT, in `ApexRig.Windows` only).

**Spec:**
- Primary: `docs/superpowers/specs/2026-12-01-phase2-restyle-presets-impact-design.md` (approved 2026-12-01)
- Extends: `docs/superpowers/specs/2026-12-01-apexrig-control-design.md`

---

## Global Constraints

- **Dark only.** No light theme and no theme picker. Force `ApplicationTheme.Dark` and `WindowBackdropType.None`, because the app draws its own background.
- **Colors** come only from `ThemeTokens` (spec §6.1). Exact values:

  | Token | Value |
  |---|---|
  | BgTop | `#0A0E27` |
  | BgBottom | `#120F33` |
  | StreakViolet | `#7C3AED` @55% |
  | StreakBlue | `#3B82F6` @50% |
  | StreakMagenta | `#C026D3` @35% |
  | GlassFill | `#1B1F3B` @62% |
  | GlassFillHover | `#232849` @70% |
  | GlassBorder | white @10% (highlight edge white @18%) |
  | AccentFrom → AccentTo | `#3B82F6` → `#22D3EE` |
  | OnFrom → OnTo | `#6366F1` → `#8B5CF6` |
  | KnobOffFrom → KnobOffTo | `#22D3EE` → `#38BDF8` |
  | TextPrimary | `#F5F7FF` |
  | TextSecondary | `#A3A9C9` |
  | TierSafe | `#64748B` |
  | TierAdvanced | `#F59E0B` |
  | TierCritical | `#F43F5E` |

- **Body text contrast ≥ 4.5:1** against `GlassFill` composited over the brightest streak color.
- **Motion values (spec §6.5):**
  - page enter: 220 ms cubic-out, opacity 0→1 and translateY 12→0
  - card stagger: 25 ms apart, at most 12 cards, 180 ms each
  - hover: 120 ms, translateY −2
  - toggle: 200 ms back-out
  - Pending bar: 200 ms
  - count-up: 600 ms cubic-out
  - Impact bars: 500 ms cubic-out with a 60 ms stagger
  - background loops: 40–60 s
- **When `MotionPolicy.Enabled` is false**, every animation sets its final state synchronously. Input is never delayed by animation.
- **Font:** Segoe UI Variable (system). No bundled fonts or images. The background is generated procedurally from a fixed seed (`StreakBackground.Seed = 2026`).
- **Presets only stage `ChangeKind.Apply`.** Presets, Windows Defaults and History reverts run as their **own** change set via `ApplyFlow.RunAsync(ChangeSet)`. The shared Pending `ChangeSet` is never read or modified by them.
- **User preset JSON** may contain only `name` (string), `description` (string) and `tweaks` (string array). Anything else makes the import fail. Saved file names come from a slug of `[a-z0-9-]` only.
- **Impact:**
  - DPC/ISR rows are labelled "execution time" (µs), never "latency".
  - Noise band: `max(2 × max(sdBefore, sdAfter), 3% of before)`.
  - Process and service counts compare exactly.
  - Boot duration uses a 10% band.
  - Timer resolution is informational only.
  - The note "Idle measurements, not gaming benchmarks." is always shown.
- **ETW kernel session failure** never fails a snapshot. The affected rows get `UnavailableReason`.
- **Versions and settings carried over from Phase 1:** nullable on, warnings-as-errors, central package versions, x64, the `requireAdministrator` manifest, MIT license, no telemetry.

## Review Focus

1. **Preset applied while Pending holds staged reverts.** The preset batch contains only the preset's tweaks, and Pending is unchanged afterwards. This holds after cancel and after failures too. Pinned in Task 9.
2. **Hostile preset import:** extra properties such as `actions` or `values`, non-string ids, a name like `..\..\evil`, a file over 1 MB. Each is rejected or contained, and the saved file always lands inside `presets\`. Pinned in Task 11.
3. **The ETW kernel logger is already in use by another tool (LatencyMon, WPR).** The snapshot still completes. The DPC/ISR rows show "unavailable" with the reason, and their comparisons are `Unavailable`, not "better". Pinned in Tasks 14 and 15.
4. **"Animation effects" off in Windows, or Animations = Off.** Count-ups show the final number immediately, the toggle knob jumps, nothing is left at opacity 0, and the background is static. Pinned in Tasks 1 and 5.
5. **Corrupt `snapshots.json` or a user preset file.** The page loads with the bad item skipped and a visible warning, and never crashes. Pinned in Tasks 11 and 15.

---

## File Structure (new or changed)

```
tools/Capture-Screens.ps1                       Dev-build screenshot tool (unelevated, portable)
catalog/presets.yaml                            Built-in presets (embedded)
src/ApexRig.Core/
  Storage/AppSettings.cs                        (changed) Theme → Animations (AnimationMode)
  Engine/ChangeSet.cs, BatchPlanner.cs, BatchExecutor.cs, ActionHandlers.cs   (changed) ResetToDefault, IsAtDefault
  Engine/WindowsDefaults.cs                     Builds the reset change set
  Presets/PresetDefinition.cs, PresetLoader.cs, PresetValidator.cs, PresetStaging.cs, UserPresetStore.cs
  Impact/Metrics.cs, Snapshot.cs, SnapshotComparer.cs, SnapshotStore.cs, ImpactSummary.cs, SnapshotEngine.cs
src/ApexRig.Windows/Metrics/
  SystemMetricCollector.cs, KernelDpcIsrSampler.cs, BootDurationReader.cs, Native/Psapi.cs, Native/Ntdll.cs
src/ApexRig.App/
  Theme/ThemeTokens.cs, Theme/Contrast.cs, Theme/Tokens.xaml, Theme/Glass.xaml, Theme/Toggle.xaml, Theme/Controls.xaml
  Motion/MotionPolicy.cs, Motion/Easing.cs, Motion/Motion.cs, Motion/StreakBackground.cs
  Apply/ApplyFlow.cs                            (changed) RunAsync(ChangeSet)
  Presets/PresetsViewModel.cs, PresetCardViewModel.cs, Pages/PresetsPage.xaml(.cs)
  Impact/ImpactViewModel.cs, Pages/ImpactPage.xaml(.cs)
  Shell/MainWindow.xaml(.cs), Pages/*.xaml       (changed) restyle
tests/ApexRig.Core.Tests/Presets/*, Impact/*, Engine/ResetToDefaultTests.cs
tests/ApexRig.App.Tests/Theme/*, Motion/*, Presets/*, Impact/*
tests/ApexRig.Catalog.Tests/PresetContentTests.cs
tests/ApexRig.Integration/MetricsTests.cs
```

---

### Task 0: Branch and screenshot tool

**Files:** Create `tools/Capture-Screens.ps1`, `tools/asinvoker.manifest`

- [ ] **Step 1:** `git checkout -b phase2-restyle-presets-impact` from `main`.
- [ ] **Step 2:** Write `tools/Capture-Screens.ps1 -Pages Dashboard,Tweaks,Presets,Impact,"History & Restore",Settings -OutDir <dir> [-Toggle "<switch name>"]`. It:
  1. builds `src/ApexRig.App` with `-p:ApplicationManifest=tools/asinvoker.manifest` into `<OutDir>\app`;
  2. creates `portable.flag`;
  3. launches the app;
  4. for each page, finds the nav item by UI Automation name, invokes it or clicks its bounds, waits 1.5 s, and saves `PrintWindow` to `<OutDir>\<page>.png`;
  5. optionally toggles a named `ToggleSwitch`, found by name plus `IsTogglePatternAvailable`;
  6. kills the process.

  Port this from the Phase 1 ad-hoc script. `tools/asinvoker.manifest` is `src/ApexRig.App/app.manifest` with `requireAdministrator` → `asInvoker`.
- [ ] **Step 3:** Run `pwsh tools/Capture-Screens.ps1 -Pages Dashboard,Tweaks -OutDir $env:TEMP\apexrig-shots` → expect two PNGs that show the current (Phase 1) UI.
- [ ] **Step 4:** Commit `chore(tools): screenshot capture for dev builds`.

---

### Task 1: MotionPolicy and settings change

**Files:**
- Modify: `src/ApexRig.Core/Storage/AppSettings.cs`, `src/ApexRig.App/Pages/SettingsViewModel.cs`, `src/ApexRig.App/Shell/MainWindow.xaml.cs` (remove `ApplyTheme`/`SystemThemeWatcher`)
- Create: `src/ApexRig.App/Motion/MotionPolicy.cs`
- Test: `tests/ApexRig.Core.Tests/Storage/DataPathsTests.cs` (extend), `tests/ApexRig.App.Tests/Motion/MotionPolicyTests.cs`

**Interfaces — Produces:**

```csharp
// Core.Storage
public enum AnimationMode { FollowWindows, On, Off }
public sealed record AppSettings(bool AdvancedMode, bool AdvancedIntroShown, AnimationMode Animations)   // Theme removed
{ static AppSettings Defaults => new(false, false, AnimationMode.FollowWindows); }   // enum serialized as string
// App.Motion
public sealed class MotionPolicy {
    MotionPolicy(SettingsStore settings, Func<bool> windowsAnimationsEnabled);   // prod: () => SystemParameters.ClientAreaAnimation
    bool Enabled { get; }
    event EventHandler? Changed;     // raised on settings change and on Refresh()
    void Refresh();                  // re-reads the Windows setting (called on WM_SETTINGCHANGE)
}
```

- [ ] **Step 1: Write failing tests:**
  - `Old_settings_file_with_Theme_loads_with_animations_default`: the JSON is `{"AdvancedMode":true,"AdvancedIntroShown":true,"Theme":"light"}`, and it loads as `(true, true, FollowWindows)`.
  - `Animations_roundtrip_as_string`
  - `FollowWindows_uses_windows_setting` (true and false)
  - `On_ignores_windows_off`
  - `Off_ignores_windows_on`
  - `Changed_raised_when_setting_changes`
- [ ] **Step 2:** Run `dotnet test --project tests/ApexRig.App.Tests --filter-class "*MotionPolicyTests"` and `dotnet test --project tests/ApexRig.Core.Tests --filter-class "*DataPathsTests"` → expect FAIL.
- [ ] **Step 3:** Implement:
  - `SettingsViewModel` replaces `Theme`/`Themes` with `Animations`/`AnimationModes`, showing "Follow Windows" / "On" / "Off".
  - Delete the theme logic in `MainWindow`.
  - Register `MotionPolicy` in `Hosting` and hook `SystemEvents.UserPreferenceChanged` → `Refresh()`.
- [ ] **Step 4:** Run both commands → expect PASS. Then run `dotnet test --solution ApexRig.sln` → expect 0 failed.
- [ ] **Step 5:** Commit `feat(app): animation setting and motion policy; drop theme picker`.

---

### Task 2: Theme tokens, contrast check and global glass styles

**Files:**
- Create: `src/ApexRig.App/Theme/{ThemeTokens.cs,Contrast.cs,Tokens.xaml,Glass.xaml,Controls.xaml}`
- Modify: `src/ApexRig.App/App.xaml`, `Resources/Styles.xaml`
- Test: `tests/ApexRig.App.Tests/Theme/ContrastTests.cs`

**Interfaces — Produces:**

```csharp
public static class ThemeTokens {        // System.Windows.Media.Color constants named exactly as the Global Constraints table
    public static readonly Color BgTop, BgBottom, StreakViolet, StreakBlue, StreakMagenta, GlassFill, GlassFillHover,
        GlassBorder, GlassBorderHighlight, AccentFrom, AccentTo, OnFrom, OnTo, KnobOffFrom, KnobOffTo,
        TextPrimary, TextSecondary, TierSafe, TierAdvanced, TierCritical;
}
public static class Contrast {
    static Color Composite(Color over, Color under);          // standard alpha "over" compositing, result opaque
    static double Ratio(Color a, Color b);                     // WCAG 2.x relative-luminance ratio
}
```

**XAML:**
- `Tokens.xaml` exposes each token as a `Color` and a `SolidColorBrush` via `{x:Static theme:ThemeTokens.X}`, plus `AccentGradientBrush`, `OnGradientBrush` and `KnobOffGradientBrush` (linear, 0→1 left to right).
- `Glass.xaml` defines:
  - `GlassCard` (Border style: radius 16, `GlassFill`, a 1 px border gradient from `GlassBorderHighlight` at the top-left to `GlassBorder`, and a `DropShadowEffect` with blur 24, opacity .35, depth 6)
  - `GlassPanel` (radius 20)
  - `IconTile` (40×40, radius 10, `AccentGradientBrush`)
  - `ProgressSegment`
- `Controls.xaml` sets implicit styles for `ui:Button` (Primary = `AccentGradientBrush` fill plus a glow on hover; default = glass), `ui:TextBox` (glass, radius 12, accent focus border), `ComboBox`, `CheckBox`, `ui:InfoBar` (glass plus a severity bar) and `Expander` (glass header).
- Update the tier brush keys to the new tier tokens.

- [ ] **Step 1: Write failing tests:**
  - `Primary_text_on_glass_over_brightest_streak_meets_4_5`: compute `Ratio(TextPrimary, Composite(GlassFill, Composite(StreakViolet, BgBottom)))` ≥ 4.5. Repeat for StreakBlue and StreakMagenta.
  - `Secondary_text_meets_4_5` (same three backgrounds).
  - `Composite_of_opaque_is_identity`
  - `Ratio_black_white_is_21`
- [ ] **Step 2:** Run `--filter-class "*ContrastTests"` → expect FAIL.
- [ ] **Step 3:** Implement. App.xaml merges `ThemesDictionary Theme="Dark"`, `ControlsDictionary`, then Tokens, Glass and Controls.
- [ ] **Step 4:** Run → expect PASS. Then `dotnet build ApexRig.sln` → expect 0 warnings.
- [ ] **Step 5:** Commit `feat(theme): Apex dark tokens, glass and control styles`.

---

### Task 3: Easing, Motion helpers and the animated streak background

**Files:**
- Create: `src/ApexRig.App/Motion/{Easing.cs,Motion.cs,StreakBackground.cs}`
- Test: `tests/ApexRig.App.Tests/Motion/{EasingTests.cs,StreakBackgroundTests.cs,MotionTests.cs}`

**Interfaces — Produces:**

```csharp
public static class Easing { static double CubicOut(double t); static double BackOut(double t, double overshoot = 1.2); }
public static class Motion {
    static MotionPolicy? Policy { get; set; }                                   // set once at startup
    static void FadeSlideIn(FrameworkElement e, TimeSpan delay = default);      // 220 ms; final state: Opacity 1, TranslateY 0
    static void CountUp(TextBlock t, double target, string format = "N0");      // 600 ms; final state: target text
    static void GrowWidth(FrameworkElement e, double target, TimeSpan delay = default);  // 500 ms
    static void Stagger(IEnumerable<FrameworkElement> items);                   // ≤12 staggered at 25 ms, rest instant
    // attached properties (XAML):
    static readonly DependencyProperty EnterOnLoadProperty;   // bool → FadeSlideIn on Loaded
    static readonly DependencyProperty HoverLiftProperty;     // bool → translateY −2 + border glow, 120 ms
}
public sealed class StreakBackground : FrameworkElement {
    public const int Seed = 2026;
    public sealed record Ribbon(IReadOnlyList<Point> Points, Color Color, double Thickness, double Opacity, double Layer);   // points normalized 0..1
    public static IReadOnlyList<Ribbon> Generate(int seed, int count);
    // draws BgTop→BgBottom gradient + ribbons (blurred once, BitmapCache) in two layers; drift via RenderTransform storyboards when Motion.Policy.Enabled
}
```

- [ ] **Step 1: Write failing tests** (WPF objects are created on an STA thread with a small `Sta.Run(Action)` helper in `tests/ApexRig.App.Tests/Sta.cs`):
  - `CubicOut_endpoints_and_monotonic` (0→0, 1→1, and increasing at 0.1 steps)
  - `BackOut_overshoots_then_settles_at_1`
  - `Generate_is_deterministic_for_seed`
  - `Generate_count_and_colors_come_from_streak_tokens` (count 5; each color equals one of the three streak tokens with alpha preserved)
  - `Generate_points_are_normalized`
  - `CountUp_with_motion_off_sets_final_text_immediately` **(Review Focus 4)**
  - `FadeSlideIn_with_motion_off_leaves_element_fully_visible` **(Review Focus 4)**
  - `GrowWidth_with_motion_off_sets_target_width`
  - `Stagger_with_motion_off_leaves_all_visible`
- [ ] **Step 2:** Run `dotnet test --project tests/ApexRig.App.Tests --filter-class "*Easing*"`, then the same for `"*StreakBackground*"` and `"*MotionTests"` → expect FAIL.
- [ ] **Step 3:** Implement. Policy false means assign final values with no storyboard. Background: render the ribbons into a `DrawingVisual` with `BlurEffect` radius 80, then `BitmapCache`. Animate only `TranslateTransform`/`RotateTransform` (40 s and 55 s loops, auto-reverse, sine ease). When the policy changes to off, stop the storyboards and reset the transforms.
- [ ] **Step 4:** Run the three commands → expect PASS.
- [ ] **Step 5:** Commit `feat(motion): easing, motion helpers, streak background`.

---

### Task 4: Signature toggle

**Files:** Create `src/ApexRig.App/Theme/Toggle.xaml` (merged in App.xaml). Test: `tests/ApexRig.App.Tests/Theme/ToggleStyleTests.cs`

**Spec (§6.4):**
- **Implicit style for `ui:ToggleSwitch`**, with a full `ControlTemplate`:
  - track: 64×30, radius 15, `#15182E`, a 1 px top inner highlight (white @12%), an inner-shadow border gradient, and an optional 4% diagonal texture *(builder's call)*;
  - knob: an Ellipse 26 px, 2 px margin. Its fill is a radial gradient: center (0.35, 0.3), stop 0 = `#FFFFFF` @70% blended over `KnobOffFrom` (or `OnFrom`), stop 1 = `KnobOffTo` (or `OnTo`);
  - a 3 px specular dot ellipse at the top-left;
  - a `DropShadowEffect` (colour `OnTo`, blur 14, opacity .6) that is visible only when checked.
- **Checked animation:** knob `TranslateTransform.X` 0→34 over 200 ms with `BackEase` (amplitude .3). The fill colors cross-fade with a `ColorAnimation` over 200 ms. With motion off, no animation is used (code-behind behavior checks `Motion.Policy`).
- **States:**
  - hover brightens the knob (opacity overlay white 8%);
  - pressed scales it to .92;
  - focus shows a 2 px `AccentTo` ring around the track;
  - `IsEnabled=false` sets opacity .4, removes the glow and swaps the knob fill to a gray radial.

- [ ] **Step 1: Write failing tests** (STA):
  - `ToggleSwitch_uses_apex_template`: create a `ui:ToggleSwitch` inside a window with the app resources merged, apply the template, and find the template part `PART_Knob` (an Ellipse).
  - `Checked_with_motion_off_places_knob_at_34`
  - `Disabled_toggle_has_no_glow`
- [ ] **Step 2:** Run `--filter-class "*ToggleStyleTests"` → expect FAIL.
- [ ] **Step 3:** Implement the style and a `ToggleKnobBehavior` (attached) that runs the animation through `Motion`.
- [ ] **Step 4:** Run → expect PASS. Then run `pwsh tools/Capture-Screens.ps1 -Pages Tweaks -Toggle "Turn off Click to Do" -OutDir $env:TEMP\apexrig-shots` → expect, on visual check, an off knob that is cyan on the left and an on knob that is blue-violet on the right with a glow, both on a dark recessed track.
- [ ] **Step 5:** Commit `feat(theme): signature gradient toggle`.

---

### Task 5: Shell restyle — background, sidebar, title bar, page and list motion

**Files:**
- Modify: `src/ApexRig.App/Shell/MainWindow.xaml(.cs)`, `Tweaks/PendingBarView.xaml`, `Pages/DashboardPage.xaml(.cs)`
- Test: `tests/ApexRig.App.Tests/Shell/ShellLayoutTests.cs`

**Layout:**
- `FluentWindow` with `WindowBackdropType="None"` and Background transparent. The root `Grid` has `StreakBackground` as its first child, spanning everything.
- **Left column 240 px:** a `GlassPanel` sidebar with:
  - the "ApexRig" wordmark (28 px SemiBold, `AccentGradientBrush` foreground) and "Control" underneath (TextSecondary);
  - the `NavigationView` restyled: items 44 px tall with icon and label. The selected item is a pill (radius 12) with a 1 px `OnGradientBrush` border and a fill of `OnFrom` @12%. Hover fill is white @5%;
  - menu order: Dashboard, Tweaks, **Presets** (`Sparkle24`), **Impact** (`DataTrending24`), History & Restore; Settings in the footer.
- **Title bar:** transparent. It holds the "Tweaking: <user>" text in TextSecondary and the Advanced toggle (signature).
- **Page host:** each navigation runs `Motion.FadeSlideIn` on the new page.
- **Pending bar:** a `GlassPanel` floating 16 px above the bottom with radius 16. It slides up and down (200 ms) when `IsVisible` changes. Its border is the tier color.
- **Dashboard:**
  - a greeting header: "Hello, <first part of account name>" plus TextSecondary "Here's your PC at a glance";
  - stat tiles become `GlassCard`s with `IconTile`s and `Motion.CountUp` numbers.
- **Card lists** (Tweaks, History) set `Motion.EnterOnLoad` and `Motion.HoverLift` on their card containers. Tweaks uses `Motion.Stagger` on first show only.
- Add `Presets` and `Impact` placeholder pages (title only) so navigation works. They're filled in Tasks 12 and 16.

- [ ] **Step 1: Write failing tests:**
  - `Nav_order_matches_spec`: read the `MenuItems` content strings from a constructed `MainWindow` with fakes (STA), expecting `["Dashboard","Tweaks","Presets","Impact","History & Restore"]` plus footer `["Settings"]`.
  - `Dashboard_greeting_uses_account_short_name`: `@"PC\alex"` gives "Hello, alex".
  - `Window_has_no_system_backdrop`: `WindowBackdropType.None`.
- [ ] **Step 2:** Run `--filter-class "*ShellLayoutTests"` → expect FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run → expect PASS. Then run `pwsh tools/Capture-Screens.ps1 -Pages Dashboard,Tweaks,"History & Restore",Settings -OutDir $env:TEMP\apexrig-shots` → expect, on visual check, the navy/violet streak background, glass sidebar with gradient wordmark and outlined pill, and glass cards with readable text.
- [ ] **Step 5:** Commit `feat(app): Apex shell restyle with motion`.

---

### Task 6: Restyle pages and dialogs

**Files:** Modify `Pages/{TweaksPage,HistoryPage,SettingsPage}.xaml`, `Apply/DialogService.cs`, `Controls/HoldToConfirmButton.cs`

**Changes:**
- **Tweak card:**
  - `GlassCard` with a 3 px tier-colored left accent and an outer glow of the tier color @25%;
  - the title, badges (pill, radius 10, tier color @20% fill with tier-colored text) and the signature toggle;
  - the Expander is restyled glass.
- **Filters row:** glass search box and glass ComboBoxes.
- **History rows:** glass cards. Revert buttons use the secondary glass style.
- **Settings:** an Animations selector card and data cards.
- **Dialogs:** `ContentDialog` gets glass styling (panel `GlassPanel`, scrim `#000` @45%). Built content uses `TextPrimary` and `TextSecondary` brushes from tokens instead of WPF-UI's theme keys.
- **HoldToConfirmButton:** glass track with a `TierCritical` fill progress.

- [ ] **Step 1:** This task is pure XAML/style work (no new logic). Its gate is the full existing App test suite plus a visual capture. First run `dotnet test --project tests/ApexRig.App.Tests` → expect PASS (baseline).
- [ ] **Step 2:** Implement.
- [ ] **Step 3:** Run `dotnet test --project tests/ApexRig.App.Tests` → expect PASS. Then run `pwsh tools/Capture-Screens.ps1 -Pages Tweaks,"History & Restore",Settings -Toggle "Turn off Click to Do" -OutDir $env:TEMP\apexrig-shots` → expect visual parity with the spec §6.3 component list and readable text on every card.
- [ ] **Step 4:** Commit `feat(app): glass restyle of pages and dialogs`.

---

### Task 7: Preset model, loader and validator

**Files:**
- Create: `src/ApexRig.Core/Presets/{PresetDefinition.cs,PresetLoader.cs,PresetValidator.cs}`
- Modify: `src/ApexRig.Core/ApexRig.Core.csproj` (embed `catalog/presets.yaml` as `presets/presets.yaml`, and exclude it from the `catalog/` tweak glob)
- Test: `tests/ApexRig.Core.Tests/Presets/PresetLoaderTests.cs`

**Interfaces — Produces:**

```csharp
public sealed record PresetDefinition(string Id, string Name, string Description, string Icon, IReadOnlyList<string> TweakIds, bool BuiltIn);
public static class PresetLoader {
    IReadOnlyList<PresetDefinition> LoadEmbedded();                              // empty list if resource missing
    IReadOnlyList<PresetDefinition> LoadFromYaml(string fileName, string yaml);  // CatalogLoadException with file+line on error
}
public static class PresetValidator {
    IReadOnlyList<ValidationError> Validate(IReadOnlyList<PresetDefinition> presets, TweakCatalog catalog);
    // rules: preset-id-format (^preset\.[a-z0-9-]+$ for built-in, ^user\.[a-z0-9-]+$ for user), preset-name-required,
    //        preset-min-tweaks (>= 3), preset-unknown-tweak, preset-duplicate-tweak, preset-duplicate-id
}
```

**YAML format:**

```yaml
- id: preset.privacy
  name: Privacy
  description: Cuts telemetry to the minimum your edition allows and turns off ads, suggestions and tracking.
  icon: ShieldLock24          # Fluent SymbolRegular name
  tweaks: [privacy.diagnostic-data.required-only, ...]
```

- [ ] **Step 1: Write failing tests:**
  - `Loads_preset_fields`
  - `Unknown_key_throws_with_file_and_line`
  - one test per validator rule (`Rule_<name>_rejects_...`)
  - `Valid_preset_has_no_errors`
- [ ] **Step 2:** Run `--filter-class "*PresetLoaderTests"` → expect FAIL.
- [ ] **Step 3:** Implement. Reuse the Phase 1 hand-mapped YamlDotNet approach. Reject unknown keys.
- [ ] **Step 4:** Run → expect PASS.
- [ ] **Step 5:** Commit `feat(core): preset model, loader, validator`.

---

### Task 8: Built-in presets content

**Files:** Create `catalog/presets.yaml`. Test: `tests/ApexRig.Catalog.Tests/PresetContentTests.cs`

**Contents** (ids from the current 92-entry catalog; spec §7.2 intents):

| Preset | Tweaks |
|---|---|
| **preset.privacy** (ShieldLock24) | `privacy.diagnostic-data.required-only`, `privacy.tailored-experiences.disable`, `privacy.advertising-id.disable`, `privacy.activity-history.disable`, `privacy.app-launch-tracking.disable`, `privacy.inking-typing.disable`, `privacy.feedback-prompts.disable`, `privacy.online-speech.disable`, `privacy.ceip-tasks.disable`, `privacy.settings-suggestions.disable`, `privacy.language-list.hide`, `privacy.diagtrack.disable`, `ai.recall-snapshots.disable`, `ai.click-to-do.disable`, `ai.start-web-search.disable`, `tasks.feedback-siuf.disable` |
| **preset.balanced-gaming** (Games24) | `perf.game-dvr.disable`, `perf.game-bar-controller.disable`, `input.mouse-acceleration.disable`, `input.sticky-keys-shortcut.disable`, `input.filter-keys-shortcut.disable`, `input.toggle-keys-shortcut.disable`, `perf.startup-delay.remove`, `gpu.windowed-optimizations.enable` |
| **preset.competitive** (Flash24) | all of balanced-gaming + `perf.system-responsiveness.games`, `perf.mmcss-games.high`, `perf.fullscreen-optimizations.disable`, `perf.power-throttling.disable`, `network.throttling-index.disable` |
| **preset.debloat-light** (Broom24) | `privacy.settings-suggestions.disable`, `notify.tips.disable`, `notify.welcome-experience.disable`, `notify.finish-setup.disable`, `taskbar.start-recommendations.disable`, `taskbar.account-notifications.disable`, `ai.start-web-search.disable`, `ai.search-highlights.disable`, `edge.shopping.disable`, `edge.startup-boost.disable` |
| **preset.debloat-aggressive** (Delete24) | all of debloat-light + `perf.background-apps.deny`, `services.xbox.disable`, `privacy.error-reporting.disable`, `update.store-auto-update.disable`, `edge.background-mode.disable`, `edge.sidebar.disable`, `ai.notepad-ai.disable` |
| **preset.laptop-battery** (Battery024) | `perf.background-apps.deny`, `edge.background-mode.disable`, `edge.startup-boost.disable`, `visual.transparency.disable`, `perf.game-dvr.disable` |

- [ ] **Step 1: Write failing tests:**
  - `Builtin_presets_validate_against_catalog` (errors empty)
  - `Exactly_six_builtin_presets_with_expected_ids`
  - `Laptop_battery_excludes_power_throttling_off`
  - `Balanced_gaming_and_debloat_light_are_safe_only`
  - `Competitive_contains_all_of_balanced_gaming`
  - `Debloat_aggressive_contains_all_of_debloat_light`
- [ ] **Step 2:** Run `dotnet test --project tests/ApexRig.Catalog.Tests --filter-class "*PresetContentTests"` → expect FAIL.
- [ ] **Step 3:** Write the YAML.
- [ ] **Step 4:** Run → expect PASS.
- [ ] **Step 5:** Commit `content(presets): six built-in presets`.

---

### Task 9: ApplyFlow takes its change set; preset staging

**Files:**
- Modify: `src/ApexRig.App/Apply/ApplyFlow.cs`, `Tweaks/PendingBarViewModel.cs` (registration), `Pages/HistoryViewModel.cs`, `Hosting.cs`, `Pages/PageRegistrations.cs`
- Create: `src/ApexRig.Core/Presets/PresetStaging.cs`
- Test: `tests/ApexRig.Core.Tests/Presets/PresetStagingTests.cs`, `tests/ApexRig.App.Tests/Apply/ApplyFlowTests.cs` (update), `tests/ApexRig.App.Tests/Pages/HistoryViewModelTests.cs` (update)

**Interfaces:**

```csharp
// Core
public sealed record PresetProgress(int Total, int Applied, int NotApplicable, Tier HighestTier, RestartKind Restart);
public static class PresetStaging {
    ChangeSet Stage(PresetDefinition p, TweakCatalog c, IReadOnlyDictionary<string, TweakStatus> status);  // Apply for each tweak not Applied and not NotApplicable
    PresetProgress Progress(PresetDefinition p, TweakCatalog c, IReadOnlyDictionary<string, TweakStatus> status);
}
// App (changed)
public sealed class ApplyFlow {
    ApplyFlow(CatalogState state, BatchExecutor exec, IDialogService dialogs);       // no ChangeSet in ctor
    Task<BatchResult?> RunAsync(ChangeSet set);   // after result: removes succeeded/skipped items from `set` (keeps Failed in `set`)
}
```

**Callers:**
- PendingBar passes the shared `ChangeSet`.
- Presets, Windows Defaults and History pass a **new** `ChangeSet` each time.
- `HistoryViewModel` no longer calls `ReplaceWith` on the shared set. This resolves Phase 1 deferred minor M6.

- [ ] **Step 1: Write failing tests:**
  - `Stage_includes_only_not_applied_applicable_tweaks`
  - `Stage_kinds_are_all_Apply`
  - `Progress_counts_applied_and_not_applicable`
  - `Progress_highest_tier_and_restart`
  - `Preset_run_leaves_pending_changeset_untouched` **(Review Focus 1)**: the shared set holds a Revert for `x.x`. Running ApplyFlow on a preset set for `a.a`/`b.b` means the executed plan has only `a.a`/`b.b`, and afterwards the shared set still equals `{x.x: Revert}`. Cover a cancelled review and a failed item too.
  - `History_revert_does_not_touch_pending`
- [ ] **Step 2:** Run `dotnet test --project tests/ApexRig.Core.Tests --filter-class "*PresetStagingTests"` and `dotnet test --project tests/ApexRig.App.Tests` → expect FAIL (or compile failure).
- [ ] **Step 3:** Implement and update existing callers and tests to the new signature.
- [ ] **Step 4:** Run `dotnet test --solution ApexRig.sln` → expect 0 failed.
- [ ] **Step 5:** Commit `feat: presets staging; ApplyFlow runs a given change set`.

---

### Task 10: ResetToDefault and Windows Defaults

**Files:**
- Modify: `src/ApexRig.Core/Engine/{ChangeSet.cs,ActionHandlers.cs,BatchPlanner.cs,BatchExecutor.cs}`
- Create: `src/ApexRig.Core/Engine/WindowsDefaults.cs`
- Test: `tests/ApexRig.Core.Tests/Engine/ResetToDefaultTests.cs`

**Interfaces:**

```csharp
public enum ChangeKind { Apply, Revert, ResetToDefault }
// IActionHandler gains:
bool? IsAtDefault(TweakAction a);     // null = target missing
public static class WindowsDefaults {
    ChangeSet Build(TweakCatalog c, IReadOnlyDictionary<string, TweakStatus> status, IActionHandler h);
    // every tweak not NotApplicable with >=1 action whose IsAtDefault == false
}
```

**Planner:** ResetToDefault is ordered with reverts (before applies). It isn't gated on applicability; NotApplicable resets go to `Skipped`. It contributes to HighestTier and Restart but not to Breaks.

**Executor**, for each action not TargetMissing and not at default:
1. Capture;
2. journal `Before` (Target as usual);
3. `ApplyDefault`;
4. then journal `Applied` with `Detail="reset-to-default"`.

The item outcome is `Reverted`. Because a `Before` is recorded, a later journal Revert of the tweak restores the pre-reset value.

- [ ] **Step 1: Write failing tests:**
  - `IsAtDefault_registry_absent_default` (absent → true; present → false)
  - `IsAtDefault_service_and_task`
  - `IsAtDefault_missing_target_null`
  - `Reset_writes_defaults_even_when_journal_has_other_originals`: the journal original is `String "x"` and the default is `DWord 1`, so reset gives `DWord 1`.
  - `Reset_is_itself_revertible`
  - `WindowsDefaults_includes_only_tweaks_off_default`
  - `Reset_of_not_applicable_is_skipped_not_blocking`
- [ ] **Step 2:** Run `--filter-class "*ResetToDefaultTests"` → expect FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run `dotnet test --project tests/ApexRig.Core.Tests` → expect all PASS.
- [ ] **Step 5:** Commit `feat(core): reset-to-Windows-defaults change kind`.

---

### Task 11: User preset store (save / import / export / delete)

**Files:** Create `src/ApexRig.Core/Presets/UserPresetStore.cs`. Test: `tests/ApexRig.Core.Tests/Presets/UserPresetStoreTests.cs`

**Interfaces:**

```csharp
public sealed record ImportResult(PresetDefinition? Preset, IReadOnlyList<string> UnknownIds, string? Error);
public sealed record UserPresetLoad(IReadOnlyList<PresetDefinition> Presets, IReadOnlyList<string> SkippedFiles);
public sealed class UserPresetStore(string directory) {         // <data root>\presets
    UserPresetLoad LoadAll();                                    // corrupt/invalid files skipped + reported
    PresetDefinition Save(string name, string description, IEnumerable<string> tweakIds);   // id = "user." + slug(name) + "-" + 6-hex; file = id + ".json"
    void Delete(string id);                                      // only ids starting "user."; path must stay inside directory
    string Export(PresetDefinition p);                           // {"name","description","tweaks"} indented
    ImportResult Import(string json, TweakCatalog catalog);      // validates, drops unknown ids (reported), saves
}
```

**Rules:**
- **Slug:** lowercase, anything not `[a-z0-9]` becomes `-`, runs collapse to a single `-`, trimmed, at most 40 characters, `"preset"` if empty.
- **Import rejects with `Error`:**
  - input over 1 MB
  - invalid JSON
  - any property other than name, description or tweaks
  - a non-string id
  - a missing or empty name
  - fewer than 1 known tweak after unknown ids are dropped

- [ ] **Step 1: Write failing tests:**
  - `Save_then_LoadAll_roundtrips`
  - `Export_then_Import_roundtrips`
  - `Import_rejects_extra_properties_like_actions` **(Review Focus 2)**
  - `Import_rejects_non_string_ids`
  - `Import_rejects_oversize_input`
  - `Import_reports_unknown_ids_and_keeps_known`
  - `Name_with_path_traversal_saves_inside_directory`: the name is `..\..\evil`, so the file path's directory equals the store directory and the id is `user.evil-…`. **(Review Focus 2)**
  - `Delete_refuses_non_user_ids`
  - `Corrupt_file_is_skipped_and_reported` **(Review Focus 5)**
- [ ] **Step 2:** Run `--filter-class "*UserPresetStoreTests"` → expect FAIL.
- [ ] **Step 3:** Implement with `System.Text.Json` and `JsonDocument` for strict property checking.
- [ ] **Step 4:** Run → expect PASS.
- [ ] **Step 5:** Commit `feat(core): user preset store with strict import`.

---

### Task 12: Presets page

**Files:**
- Create: `src/ApexRig.App/Presets/{PresetsViewModel.cs,PresetCardViewModel.cs}`, `Pages/PresetsPage.xaml(.cs)`
- Modify: `Hosting.cs` / `PageRegistrations.cs`
- Test: `tests/ApexRig.App.Tests/Presets/PresetsViewModelTests.cs`

**Interfaces:**

```csharp
public sealed partial class PresetCardViewModel : ObservableObject {
    PresetDefinition Preset; PresetProgress Progress; bool IsFullyApplied; string TierText; bool NeedsRestart;
    IReadOnlyList<(string Title, TweakState State)> Contents;     // for Preview
    bool IsExpanded { get; set; }
    IAsyncRelayCommand ApplyCommand;   // PresetStaging.Stage → ApplyFlow.RunAsync(new set)
    IRelayCommand ExportCommand; IRelayCommand DeleteCommand;      // user presets only
}
public sealed partial class PresetsViewModel : ObservableObject {
    PresetsViewModel(CatalogState state, ApplyFlow flow, UserPresetStore store, SettingsStore settings, IFileDialogs files, IDialogService dialogs);
    ObservableCollection<PresetCardViewModel> BuiltIn, Mine;
    IAsyncRelayCommand SaveCurrentCommand;      // prompts name via IFileDialogs.PromptText; saves all Applied tweak ids
    IAsyncRelayCommand ImportCommand;           // IFileDialogs.OpenJson → store.Import → show unknown ids warning
    IAsyncRelayCommand ResetToDefaultsCommand;  // visible only when AdvancedMode; WindowsDefaults.Build → ApplyFlow.RunAsync(new set)
    bool ShowResetToDefaults; string? Warning;  // skipped files / unknown ids / errors
}
public interface IFileDialogs { Task<string?> OpenJson(); Task<bool> SaveJson(string suggestedName, string content); Task<string?> PromptText(string title, string label); }
```

**XAML:**
- A header with a page title and a "Save current setup as preset" primary button.
- "Built-in" is a `WrapPanel` of glass preset cards (width 340), each with:
  - an `IconTile` (using `Preset.Icon`), name, description and tier pill;
  - a `ProgressSegment` bar of Applied/Total plus the text "4 of 10 applied" or "Fully applied ✓";
  - Preview (expands the content list with state dots) and Apply (primary; disabled when fully applied).
- A "My presets" section with Import, and Export/Delete on each card.
- At the bottom, an Advanced-only danger card: "Reset every ApexRig tweak to the Windows default".
- Cards use `Motion.EnterOnLoad`, `Motion.HoverLift` and `Stagger`.

- [ ] **Step 1: Write failing tests** (fake `IFileDialogs`, `IDialogService` from Phase 1 tests, `TestWorld`):
  - `Builtin_cards_show_progress`
  - `Apply_runs_flow_with_only_preset_tweaks_and_leaves_pending` **(Review Focus 1)**
  - `Fully_applied_preset_disables_apply`
  - `SaveCurrent_saves_applied_ids_under_prompted_name`
  - `Import_with_unknown_ids_sets_warning`
  - `Reset_hidden_unless_advanced`
  - `Reset_runs_flow_with_ResetToDefault_kinds`
  - `Delete_removes_user_card`
  - `Refresh_updates_progress_after_apply`
- [ ] **Step 2:** Run `--filter-class "*PresetsViewModelTests"` → expect FAIL.
- [ ] **Step 3:** Implement. `IFileDialogs` in production is backed by `Microsoft.Win32.OpenFileDialog`/`SaveFileDialog` and a glass `ContentDialog` text prompt.
- [ ] **Step 4:** Run → expect PASS. Then run `pwsh tools/Capture-Screens.ps1 -Pages Presets -OutDir $env:TEMP\apexrig-shots` → expect six glass preset cards with icon tiles and progress segments on visual check.
- [ ] **Step 5:** Commit `feat(app): presets page`.

---

### Task 13: Explained impact summary

**Files:** Create `src/ApexRig.Core/Impact/ImpactSummary.cs`. Test: `tests/ApexRig.Core.Tests/Impact/ImpactSummaryTests.cs`

**Interfaces:**

```csharp
public sealed record ImpactGroup(string Affects, IReadOnlyList<string> TweakTitles, IReadOnlyList<BreakItem> Breaks);
public sealed record ImpactSummary(IReadOnlyList<ImpactGroup> Groups, int Safe, int Advanced, int Critical, bool RestartPending)
{
    static ImpactSummary Build(TweakCatalog c, IReadOnlyDictionary<string, TweakStatus> status,
                               IReadOnlyList<JournalEntry> journal, DateTimeOffset lastBoot);
}
```

- **Groups:** one per `affects` tag over the Applied tweaks, ordered by count (descending) then name. `Breaks` are distinct by Feature.
- **RestartPending:** true if any journal `Applied` or `Reverted` entry after `lastBoot` belongs to a tweak whose `Restart` is `Reboot` or `SignOut`. `lastBoot` in production is `DateTimeOffset.Now - TimeSpan.FromMilliseconds(Environment.TickCount64)`.

- [ ] **Step 1: Write failing tests:**
  - `Groups_by_affects_with_distinct_breaks`
  - `Counts_by_tier_of_applied_only`
  - `RestartPending_true_only_for_reboot_tweaks_changed_after_boot`
  - `Empty_when_nothing_applied`
- [ ] **Step 2:** Run `--filter-class "*ImpactSummaryTests"` → expect FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run → expect PASS.
- [ ] **Step 5:** Commit `feat(core): explained impact summary`.

---

### Task 14: Windows metric collectors (including ETW DPC/ISR)

**Files:**
- Create: `src/ApexRig.Core/Impact/Metrics.cs` (interfaces/records), `src/ApexRig.Windows/Metrics/{SystemMetricCollector.cs,KernelDpcIsrSampler.cs,BootDurationReader.cs}`, `src/ApexRig.Windows/Native/{Psapi.cs,Ntdll.cs}`
- Modify: `Directory.Packages.props` + `src/ApexRig.Windows/ApexRig.Windows.csproj` (TraceEvent 4.0.2)
- Test: `tests/ApexRig.Integration/MetricsTests.cs`

**Interfaces:**

```csharp
// Core.Impact
public enum MetricId { CommittedMemoryMb, ProcessCount, RunningServices, TimerResolutionMs, DpcAvgUs, DpcMaxUs, IsrAvgUs, IsrMaxUs, BootDurationSec }
public sealed record MetricValue(MetricId Id, double? Value, double StdDev, string? UnavailableReason);
public interface IMetricCollector
{
    /// Samples once per second for `duration`; reports progress 0..1; never throws for an unavailable metric.
    Task<IReadOnlyList<MetricValue>> CollectAsync(TimeSpan duration, IProgress<double>? progress, CancellationToken ct);
}
// Windows.Metrics
public sealed class SystemMetricCollector(KernelDpcIsrSampler dpcIsr, BootDurationReader boot, TimeProvider time) : IMetricCollector;
public sealed class KernelDpcIsrSampler { DpcIsrStats Run(TimeSpan duration, CancellationToken ct); }   // returns per-second avg/max lists or UnavailableReason
public sealed record DpcIsrStats(IReadOnlyList<double> DpcAvgPerSecUs, IReadOnlyList<double> DpcMaxPerSecUs,
                                 IReadOnlyList<double> IsrAvgPerSecUs, IReadOnlyList<double> IsrMaxPerSecUs, string? UnavailableReason);
public sealed class BootDurationReader { double? LastBootSeconds(out string? reason); }
```

**Sources:**
- **CommittedMemoryMb:** `GetPerformanceInfo` (`CommitTotal × PageSize` / 2^20), sampled each second. Value = mean, StdDev = per-second SD.
- **ProcessCount:** `Process.GetProcesses().Length` at the end.
- **RunningServices:** WMI `SELECT Name FROM Win32_Service WHERE State='Running'` count at the end.
- **TimerResolutionMs:** `NtQueryTimerResolution(out max, out min, out current)` with current ×100 ns → ms.
- **Boot duration:** the newest event 100 in `Microsoft-Windows-Diagnostics-Performance/Operational`, read via `EventLogReader`. `EventData` `BootTime` is in ms, converted to s. If the log is empty, `UnavailableReason = "Windows hasn't recorded a boot time yet"`.
- **DPC/ISR:**
  - A `TraceEventSession(KernelTraceEventParser.KernelSessionName)` with `EnableKernelProvider(Keywords.DeferedProcedureCalls | Keywords.Interrupt)`.
  - Each event's duration is the event timestamp minus its `InitialTime`, in µs. The builder verifies the exact property names against TraceEvent 4.0.2.
  - Results are aggregated per second.
  - If the session can't be created (`UnauthorizedAccessException`, `COMException`, or the kernel logger already in use), return `UnavailableReason = "Kernel event tracing is in use by another tool (<message>)"` **(Review Focus 3)**.
  - Always dispose the session in `finally`.

- [ ] **Step 1: Write integration tests** (`Gate.VmAdmin()` unless noted):
  - `Committed_memory_is_positive` (`Gate.Vm`)
  - `Timer_resolution_between_0_5_and_15_6_ms` (`Gate.Vm`)
  - `Process_and_service_counts_positive` (`Gate.Vm`)
  - `Boot_duration_positive_or_reason` (`Gate.Vm`)
  - `Dpc_isr_sampler_returns_samples_for_5s`
  - `Dpc_isr_sampler_reports_unavailable_when_kernel_logger_busy`: start a second kernel session first, then expect `UnavailableReason` and no exception **(Review Focus 3)**
  - `Collector_never_throws_and_returns_all_metric_ids` (`Gate.Vm`, 3 s duration)
- [ ] **Step 2:** Run `$env:APEXRIG_VM=1; dotnet test --project tests/ApexRig.Integration --filter-class "*MetricsTests"` (unelevated) → expect FAIL (compile).
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run the same command unelevated → expect the non-admin tests to PASS and the admin tests to be skipped. Record the admin run in the ledger as deferred to the user's VM.
- [ ] **Step 5:** Commit `feat(windows): metric collectors incl. ETW DPC/ISR execution time`.

---

### Task 15: Snapshot engine, store and comparison

**Files:** Create `src/ApexRig.Core/Impact/{Snapshot.cs,SnapshotEngine.cs,SnapshotStore.cs,SnapshotComparer.cs}`. Test: `tests/ApexRig.Core.Tests/Impact/{SnapshotComparerTests.cs,SnapshotStoreTests.cs,SnapshotEngineTests.cs}`

**Interfaces:**

```csharp
public sealed record Snapshot(Guid Id, string Label, DateTimeOffset At, IReadOnlyList<string> AppliedTweakIds, IReadOnlyList<MetricValue> Metrics);
public sealed class SnapshotEngine(IMetricCollector collector, TimeProvider time) {
    static readonly TimeSpan SampleDuration = TimeSpan.FromSeconds(60);
    Task<Snapshot> TakeAsync(string label, IReadOnlyList<string> appliedTweakIds, IProgress<double>? p, CancellationToken ct);
}
public sealed record SnapshotLoad(IReadOnlyList<Snapshot> Snapshots, bool WasCorrupt);
public sealed class SnapshotStore(string filePath) { SnapshotLoad Load(); void Add(Snapshot s); void Delete(Guid id); }  // atomic write via .tmp + move
public enum MetricKind { LowerIsBetter, Informational, Count }
public enum DeltaVerdict { Better, Worse, NoMeaningfulChange, Unavailable, Informational }
public sealed record MetricComparison(MetricId Id, double? Before, double? After, double? DeltaPercent, DeltaVerdict Verdict);
public static class SnapshotComparer {
    static MetricKind KindOf(MetricId id);    // ProcessCount, RunningServices → Count; TimerResolutionMs → Informational; others LowerIsBetter
    static IReadOnlyList<MetricComparison> Compare(Snapshot before, Snapshot after);
}
```

**Noise rule** (decides the verdict):
1. If either value is null → `Unavailable`.
2. `Informational` → `Informational`.
3. `Count` → equal gives `NoMeaningfulChange`; otherwise lower is `Better` and higher is `Worse`.
4. `BootDurationSec` → band = 10% of before.
5. Everything else → band = `max(2 × max(sdBefore, sdAfter), 0.03 × |before|)`.
6. If `|after − before| ≤ band` → `NoMeaningfulChange`; otherwise lower is `Better` and higher is `Worse`.

`DeltaPercent = (after − before) / before × 100`, or null when `before` is 0.

- [ ] **Step 1: Write failing tests:**
  - `Within_band_is_no_meaningful_change`
  - `Outside_band_lower_is_better`
  - `Outside_band_higher_is_worse`
  - `Band_uses_3_percent_floor_when_sd_tiny`
  - `Counts_compare_exactly`
  - `Boot_uses_10_percent_band`
  - `Timer_is_informational`
  - `Unavailable_on_either_side_is_unavailable_not_better` **(Review Focus 3)**
  - `Store_roundtrip_and_delete`
  - `Corrupt_store_loads_empty_with_flag_and_next_add_rewrites` **(Review Focus 5)**
  - `Engine_passes_duration_and_labels_snapshot_with_applied_ids` (fake collector)
  - `Engine_completes_when_collector_reports_unavailable_rows`
- [ ] **Step 2:** Run `--filter-class "*Snapshot*"` → expect FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run → expect PASS.
- [ ] **Step 5:** Commit `feat(core): impact snapshots, store and noise-aware comparison`.

---

### Task 16: Impact page

**Files:**
- Create: `src/ApexRig.App/Impact/ImpactViewModel.cs`, `Pages/ImpactPage.xaml(.cs)`
- Modify: `Hosting.cs` (register `SystemMetricCollector`, `SnapshotEngine`, `SnapshotStore(<data root>\snapshots.json)`)
- Test: `tests/ApexRig.App.Tests/Impact/ImpactViewModelTests.cs`

**Interfaces:**

```csharp
public sealed partial class ImpactViewModel : ObservableObject {
    ImpactViewModel(CatalogState state, SnapshotEngine engine, SnapshotStore store, Func<DateTimeOffset> lastBoot);
    ImpactSummary Summary;                                   // rebuilt on CatalogState.Refreshed
    ObservableCollection<Snapshot> Snapshots;
    Snapshot? Before { get; set; } Snapshot? After { get; set; }   // defaults: newest two (older = Before)
    IReadOnlyList<MetricRow> Rows;                           // from SnapshotComparer when both chosen
    bool IsSampling; double Progress; string NewLabel;       // NewLabel default "Before" if no snapshots else "After"
    IAsyncRelayCommand TakeSnapshotCommand; IRelayCommand CancelCommand; IRelayCommand<Snapshot> DeleteCommand;
    string? Warning;                                          // corrupt store
    const string Disclaimer = "Idle measurements, not gaming benchmarks.";
}
public sealed record MetricRow(string Label, string Unit, double? Before, double? After, string DeltaText, DeltaVerdict Verdict, string? Tooltip);
```

**Labels:**

| Metric | Label |
|---|---|
| CommittedMemoryMb | "Idle memory in use" (MB) |
| ProcessCount | "Running processes" |
| RunningServices | "Running services" |
| TimerResolutionMs | "Timer resolution" (ms) |
| DpcAvgUs | "DPC execution time (avg)" (µs) |
| DpcMaxUs | "DPC execution time (max)" (µs) |
| IsrAvgUs | "ISR execution time (avg)" (µs) |
| IsrMaxUs | "ISR execution time (max)" (µs) |
| BootDurationSec | "Last boot duration" (s) |

- **DeltaText:** "No meaningful change" or "−12.4%" / "+8%" / "Unavailable: <reason>".
- **Tooltip** for the DPC/ISR rows: "How long driver routines ran. Long-running routines are what usually cause audio crackle and input lag."

**XAML** (glass):
1. "What's changed" section: a summary banner (tier counts plus a restart-pending pill), then group cards with an `IconTile` per affects tag, tweak titles and a breaks list.
2. "Measure" section: the label TextBox, a "Take 60-second snapshot" primary button, and a progress ring with Cancel while sampling, plus the advice text "Close apps and leave the PC idle while it measures."
3. "Compare" section: Before/After ComboBoxes and rows. Each row has paired bars (`Motion.GrowWidth`, 60 ms stagger), values with `Motion.CountUp`, and a delta pill colored by verdict (Better green `#22C55E`, Worse `TierCritical`, others `TextSecondary`).
4. The disclaimer is always visible.

- [ ] **Step 1: Write failing tests** (fake collector, temp store):
  - `Summary_rebuilds_on_refresh`
  - `Take_snapshot_adds_and_selects_newest_as_after`
  - `NewLabel_defaults_Before_then_After`
  - `Rows_use_execution_time_labels_not_latency`
  - `Unavailable_metric_row_shows_reason` **(Review Focus 3)**
  - `Corrupt_store_sets_warning` **(Review Focus 5)**
  - `Cancel_stops_sampling_without_adding`
  - `Disclaimer_text_exact`
- [ ] **Step 2:** Run `--filter-class "*ImpactViewModelTests"` → expect FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run → expect PASS. Then run `pwsh tools/Capture-Screens.ps1 -Pages Impact -OutDir $env:TEMP\apexrig-shots` → expect glass sections and the disclaimer on visual check.
- [ ] **Step 5:** Commit `feat(app): impact page`.

---

### Task 17: Final verification

- [ ] **Step 1:** Run `dotnet build ApexRig.sln -c Release` → expect 0 warnings and 0 errors.
- [ ] **Step 2:** Run `dotnet test --solution ApexRig.sln` → expect 0 failed (integration tests gated/skipped).
- [ ] **Step 3:** Run `$env:APEXRIG_VM=1; dotnet test --project tests/ApexRig.Integration` unelevated → expect the non-admin tests to pass.
- [ ] **Step 4:** Run `pwsh tools/Capture-Screens.ps1 -Pages Dashboard,Tweaks,Presets,Impact,"History & Restore",Settings -Toggle "Turn off Click to Do" -OutDir $env:TEMP\apexrig-final` → review all six pages against the spec's §6 component list, and attach the images to the hand-off message.
- [ ] **Step 5:** Manual checks (user, elevated VM):
  1. Turn Windows "Animation effects" off: everything is instant and the background is static.
  2. Tweaks scroll stays smooth.
  3. With the app idle on Dashboard, Task Manager shows ApexRig-Control at ≤ 2% GPU (spec §2.7).
  4. Apply Privacy, then Laptop Battery.
  5. Take a "Before" snapshot, apply Competitive, reboot, take "After", compare.
  6. Run LatencyMon during a snapshot: DPC/ISR shows "unavailable" with the reason.
  7. Windows Defaults reset, then Revert all.
- [ ] **Step 6:** Commit any fixes.
