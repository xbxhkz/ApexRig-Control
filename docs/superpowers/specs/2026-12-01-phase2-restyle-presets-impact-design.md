# ApexRig-Control Phase 2 — Restyle, Presets & Impact (Design Addendum)

Date: 2026-12-01
Status: Draft for approval
Extends: `2026-12-01-apexrig-control-design.md` (the main spec). Everything there still holds unless this
document says otherwise.

## 1. Intent

Phase 1 works, but it looks like a stock WPF-UI app. The owner wants ApexRig to look like a premium,
modern gaming-utility dashboard, based on two references:

1. A **glossy toggle**: a dark, recessed pill track with a round, glassy knob filled with a gradient. The
   knob is cyan when off and blue-violet when on.
2. A **dark glass dashboard**:
   - deep navy and indigo background with soft, glowing violet and blue light streaks
   - translucent "frosted" cards with rounded corners and thin light borders
   - a sidebar whose selected item is an outlined pill
   - gradient brand text
   - blue gradient icon tiles
   - thin progress segments

On top of the restyle, Phase 2 ships the spec's next features: **one-click presets** (main spec §7.5) and
the **Impact page** (main spec §7.10). Both are built directly in the new style.

## 2. Goals

1. **Dark-only "Apex" visual theme** applied app-wide: background, glass surfaces, sidebar, toggles,
   buttons, inputs, badges, dialogs, InfoBars and the Pending bar. The look comes from the references,
   but the identity is ApexRig's own (see Anti-goals).
2. **Signature toggle** used by every toggle in the app (tweak cards, the Advanced switch, Settings):
   - off: knob on the left, cyan gradient
   - on: knob on the right, blue-to-violet gradient, with a soft colored glow
   - the knob moves with a ~200 ms ease-out spring
   - disabled toggles are desaturated and dimmed
3. **Motion**:
   - page enter: fade plus 12 px upward slide
   - staggered card fade-in on first show
   - card hover lift and glowing border
   - Pending bar slides up and down
   - Dashboard numbers count up
   - Impact bars grow into place
   - the background streaks drift slowly
4. **Reduced motion is respected.** Animations follow Windows' "Animation effects" setting by default.
   Settings adds Animations: Follow Windows / On / Off. When off, every transition is instant and the
   background is static.
5. **Presets page**: built-in presets plus the user's own. Each preset shows its contents, how much of it
   is already applied, its highest tier and whether it needs a restart. One click stages it and runs the
   normal Apply flow (review → critical confirm → restore point → result).
6. **Impact page**:
   - an *explained* summary of what's applied, grouped by what it affects
   - *measured* before/after snapshots of the metrics in main spec §7.10, with honest "within normal
     variation" labelling
7. **Performance stays smooth**: scrolling the 92-card Tweaks list stays fluid (target 60 fps on a mid-range
   iGPU), and the animated background idles at ≤ 2% GPU.

## 3. Non-goals

- A light theme. The System/Dark/Light picker is removed.
- Real-time background blur behind panels, or Windows Acrylic/Mica backdrops (see §5).
- New tweak primitives (appx, powercfg, bcd …). The Debloat presets therefore only use what the catalog
  has today and grow later.
- In-game benchmarking (main spec non-goal, unchanged).
- Custom fonts. The app uses Windows 11's built-in Segoe UI Variable, with no font licensing or bundling.

## 4. Anti-goals

- **Looking like a copy of the reference concept.** No "STAX" name, no copied logo, layout or sample
  content. ApexRig keeps its own name, wordmark, pages and information.
- **Motion that hides information or slows the user.** No animation may delay input. A click on a
  toggle registers immediately, and the animation catches up.
- **Glow and transparency that hurt readability.** Body text keeps a contrast ratio of at least 4.5:1
  against the glass surfaces it sits on, everywhere.
- **Presets that silently turn things off.** A preset only ever *turns tweaks on* (stages Apply). Undoing
  is always explicit: per tweak, per batch, "Revert all", or the Windows Defaults reset.
- **Impact numbers presented as more precise than they are.** Differences inside the measured noise band
  are shown as "no meaningful change", never as a gain.

## 5. Approaches considered — glass effect (chosen: 1)

| # | Approach | Verdict |
|---|---|---|
| 1 | **App-drawn, pre-blurred animated background plus semi-transparent glass panels** | **Chosen by the owner.** It matches the reference exactly, looks the same on every PC, and is cheap to render: a few large gradient shapes, blurred once and cached, and moved with transforms only. |
| 2 | Windows Acrylic/Mica backdrop | Rejected. The user's wallpaper shows through, so the look differs per PC and isn't navy/violet. It falls back to flat gray on battery saver and some GPUs. |
| 3 | Live blur of the background behind each card | Rejected. It means per-frame RenderTargetBitmap plus BlurEffect for each of many cards: scroll stutter and high GPU use, which is self-defeating in a tuning app. |

## 6. Visual design

### 6.1 Color tokens (dark only)

| Token | Value | Use |
|---|---|---|
| `Bg.Base` | `#0A0E27` → `#120F33` (vertical gradient) | Window background under the streaks |
| `Streak.Violet` | `#7C3AED` at 55% | Light streaks |
| `Streak.Blue` | `#3B82F6` at 50% | Light streaks |
| `Streak.Magenta` | `#C026D3` at 35% | Light streaks (sparingly) |
| `Glass.Fill` | `#1B1F3B` at 62% | Cards, sidebar, dialogs |
| `Glass.FillHover` | `#232849` at 70% | Card hover |
| `Glass.Border` | `#FFFFFF` at 10% (top-left lighter, 18%) | 1 px card edge |
| `Accent.Gradient` | `#3B82F6` → `#22D3EE` | Primary buttons, icon tiles, progress, brand text |
| `Accent.On` | `#6366F1` → `#8B5CF6` | Toggle knob when on, selected nav pill border |
| `Knob.Off` | `#22D3EE` → `#38BDF8` | Toggle knob when off |
| `Text.Primary` | `#F5F7FF` | Titles and body |
| `Text.Secondary` | `#A3A9C9` | Labels and captions |
| `Tier.Safe` / `Tier.Advanced` / `Tier.Critical` | `#64748B` / `#F59E0B` / `#F43F5E` | Tier badges and left accent glow |

Text-contrast rule (§4) is checked against `Glass.Fill` composited over the brightest point of the
streak layer.

### 6.2 Background

- A full-window layer behind everything: 4–6 wide bezier "ribbons" filled with streak gradients.
- They are rendered once with a large-radius blur into a cached bitmap. `RenderOptions.CachingHint` /
  `BitmapCache` is acceptable; *(builder's call)*.
- Two layers drift slowly in opposite directions (translate and rotate over 40–60 s loops, ease in/out).
  Only transforms animate, never the blur.
- The layout is generated from a fixed seed, so it's identical on every launch.

### 6.3 Surfaces and components

- **Glass card**: corner radius 16, `Glass.Fill`, `Glass.Border`, and a soft 24 px drop shadow at 35%
  black. Tweak cards keep a 3 px tier-colored left accent with a faint matching outer glow.
- **Sidebar**: glass panel. The ApexRig wordmark uses `Accent.Gradient` text. Nav items are icon plus
  label. The selected item is an outlined pill: a 1 px border in `Accent.On` plus a faint inner fill. Hover
  shows a faint fill. Order: Dashboard, Tweaks, **Presets**, **Impact**, History & Restore, with Settings at
  the bottom.
- **Title bar**: transparent over the background. It shows the "Tweaking: <user>" text and the Advanced
  toggle (signature style).
- **Icon tiles**: 40 px rounded squares filled with `Accent.Gradient`, holding a white Fluent icon. Used for
  category headers, presets and Dashboard stats.
- **Buttons**:
  - Primary: `Accent.Gradient` fill, white text, glow on hover.
  - Secondary: glass with border.
  - Danger: rose.
- **Inputs**: glass search box with an icon, rounded 12, and an accent focus ring.
- **Progress segments**: thin rounded bars like the reference. Used for preset "applied X/N" and Impact bars.
- **Dialogs**: glass panel over a 45% dark scrim. The hold-to-confirm control is restyled to match, with a
  rose fill.
- **InfoBars**: glass with a severity-colored left bar and icon.

### 6.4 Signature toggle

- **Track**: 64×30, fully rounded.
  - Fill: dark `#15182E` with a 1 px inner highlight at the top edge and an inner shadow, so it reads as
    recessed.
  - A subtle diagonal micro-texture at 4% opacity *(builder's call to keep or drop)*.
- **Knob**: 26 px circle with a radial gradient: lighter highlight at the top-left, darker rim, and a
  specular dot. Fill is `Knob.Off` when off and `Accent.On` when on. When on it gets a colored outer glow
  (blur 14, 60%).
- **Motion**: the knob slides over 200 ms with a back-ease (slight overshoot), and the color cross-fades.
  With reduced motion it is instant.
- **States**: hover brightens the knob 8%. Pressed squashes it to 92%. Keyboard focus shows an accent
  ring. Disabled is 40% opacity, desaturated, with no glow.
- **Scope**: implemented as the default style for WPF-UI `ToggleSwitch`, so every existing toggle picks it up.

### 6.5 Motion rules

| Element | Animation | Duration / easing |
|---|---|---|
| Page enter | opacity 0→1 and translateY 12→0 | 220 ms, cubic out |
| Card list first show | per-card fade-up, 25 ms stagger, max 12 cards staggered (rest instant) | 180 ms |
| Card hover | translateY 0→−2, border brightens, glow | 120 ms |
| Toggle | knob slide plus color cross-fade | 200 ms, back-out |
| Pending bar | slide up/down plus fade | 200 ms |
| Dashboard numbers | count up from 0 | 600 ms, cubic out |
| Impact bars | width 0→value | 500 ms, cubic out, 60 ms stagger |
| Background | ribbon drift | 40–60 s loops |

- A single `MotionPolicy` service decides whether animations run:
  - setting = On → animate;
  - setting = Off → don't;
  - setting = Follow Windows → `SystemParameters.ClientAreaAnimation`, re-checked on settings change.
- Every animation helper asks it first. When off, the final state is applied instantly.

## 7. Presets

### 7.1 Model

- A preset is an id, name, short description, icon, and a list of tweak ids to turn **on**. Presets only
  stage `Apply` (§4).
- **Built-in presets** live in `catalog/presets.yaml`. They are embedded and validated at build/test time:
  - every id exists
  - no duplicates
  - each preset has at least 3 tweaks
- **User presets** are JSON files in `<data root>\presets\`, written by the elevated app (admin-only folder
  in installed mode). Import/export uses the same JSON: `{ "name", "description", "tweaks": [ids] }`.
  - Import ignores unknown ids, with a visible warning listing them.
  - Import never accepts anything other than ids. There are no actions and no values.

### 7.2 Built-in presets (intent; exact ids are decided in the plan from the current catalog)

| Preset | Intent | Max tier |
|---|---|---|
| **Privacy** | Telemetry to the minimum the edition allows, no ads/suggestions/tracking, AI data features off | Advanced |
| **Balanced Gaming** | Gaming-friendly settings with no trade-offs most people would notice: Game DVR off, Game Bar controller shortcut off, mouse acceleration off, Sticky/Filter/Toggle key prompts off, startup delay removed | Safe |
| **Competitive / Low Latency** | Balanced Gaming plus the disputed latency tweaks (MMCSS, SystemResponsiveness, fullscreen optimizations off, power throttling off), each still clearly labelled | Advanced |
| **Debloat (Light)** | Remove promotions, tips, suggestions, Bing/web search, Widgets-style clutter, Edge nags | Safe |
| **Debloat (Aggressive)** | Debloat Light plus background apps denied, Xbox services off, Error Reporting off, Store auto-update off | Advanced |
| **Laptop Battery** | Background apps denied, Edge background/startup boost off, transparency off, Game DVR off. Must **not** include power-throttling-off | Advanced |

Presets that contain Advanced/Critical tweaks still show in normal mode. They are labelled with their
highest tier, and staging them shows the existing "+N hidden advanced changes" note.

### 7.3 Windows Defaults

- An Advanced-only action on the Presets page (main spec §7.5): "Reset every ApexRig tweak to the Windows
  default".
- It needs a new `ChangeKind.ResetToDefault` that always writes each action's `windowsDefault` (including
  for values changed by other tools) and journals a `Before` as usual. A journal-based Revert can't do this,
  because it restores whatever was there before ApexRig, which may not be the default.
- It goes through the normal Review/confirm/restore-point flow. The Review lists everything it will change.

### 7.4 Presets page UI

- **Grid of glass preset cards**: icon tile, name, description, "N tweaks", tier badge, restart icon, and
  a segmented progress bar showing how many are already applied. Buttons: **Preview** (expands the list of
  tweaks with their state) and **Apply** (runs the preset as its own batch, see below).
  - Applied presets show "Fully applied ✓".
- **A preset runs as its own batch** *(designer's call)*:
  - Clicking Apply builds a separate, temporary change set containing only the preset's not-yet-applied
    tweaks and runs ApplyFlow on it.
  - The Pending bar's changes are untouched and never ride along, so a preset can't carry the user's staged
    reverts (§4) and gets its own review, confirmation and restore point.
  - Cancelling at Review leaves nothing staged. Failed items are *not* moved into Pending; they're listed in
    the result dialog.
  - The Windows Defaults reset (§7.3) works the same way.
  - Implementation: `ApplyFlow.RunAsync(ChangeSet set)` takes the set to apply; the Pending bar passes the
    shared set, and presets pass a temporary one.
- **"My presets" section**:
  - **Save current setup as preset**: all currently Applied tweaks, then a name prompt.
  - **Import…** and **Export…** (file pickers).
  - **Delete**, with a confirmation.

## 8. Impact page

### 8.1 Explained impact

- A summary of every currently applied tweak, grouped by `affects` tag (Privacy, Gaming, Networking …),
  using icon tiles.
- Each group lists the tweaks and the union of what they break.
- A top banner shows how many Safe, Advanced and Critical tweaks are applied, and whether a restart is
  pending.

### 8.2 Measured snapshots

**Flow**

1. Snapshot setup: a label (default "Before"), plus advice to close apps and leave the PC idle.
2. A 60-second sample, with a progress ring.
3. The snapshot is saved with its time and the set of tweaks that were applied when it was taken.
4. The user picks any two snapshots to compare.

**Metrics** (main spec §7.10)

| Metric | Source | Better |
|---|---|---|
| Idle committed memory | `Memory\Committed Bytes` average over the sample | lower |
| Running processes | process count at the end of the sample | lower |
| Running services | SCM query | lower |
| Timer resolution | `NtQueryTimerResolution` current value | informational |
| DPC execution time avg / max | ETW kernel DPC events (routine run time), µs | lower |
| ISR execution time avg / max | ETW kernel ISR events (routine run time), µs | lower |

*(Designer's call.)* ETW gives how long each DPC/ISR routine **ran**, not the interrupt-to-execution delay
that tools like LatencyMon call "latency". So the UI labels these "DPC/ISR execution time". A tooltip
explains that long-running driver routines are what usually cause audio crackle and input lag.
| Last boot duration | Diagnostics-Performance log, event 100 `BootTime` | lower |

- **Noise band**: each metric sampled over time records its per-second spread. A difference smaller than
  max(2 × the larger standard deviation, 3%) is shown as "no meaningful change", in neutral color.
  Process/service counts use an exact comparison. Boot duration uses a 10% band.
- **Display**: stat tiles that count up, paired before/after bars that grow into place, a delta with
  green/rose coloring only when outside the noise band, and a permanent note: "Idle measurements, not
  gaming benchmarks."
- **Storage**: snapshots are kept in `<data root>\snapshots.json`.
- **ETW**: needs admin (which the app always has) and the `Microsoft.Diagnostics.Tracing.TraceEvent`
  package (MIT). If the kernel session can't start (for example, another tool holds the kernel logger),
  the DPC/ISR rows show "unavailable", with the reason.

## 9. Settings changes

- Remove the Theme picker. `AppSettings.Theme` is ignored and dropped on next save.
- Add **Animations: Follow Windows / On / Off**.

## 10. Testing

- **Unit tests**:
  - preset loader/validator (built-in YAML and import JSON, including rejection of non-id content)
  - preset staging (only Apply, skips already-applied, respects NotApplicable)
  - `ResetToDefault` execution and journaling
  - MotionPolicy decisions
  - snapshot comparison and noise-band classification
  - the snapshot store
- **Catalog test**: every built-in preset validates against the catalog; Laptop Battery doesn't contain
  `perf.power-throttling.disable`.
- **Integration (VM, admin)**: each metric collector returns a plausible value; the ETW session starts and
  stops cleanly.
- **Visual smoke**: screenshots of every page in the dev build, checked against the references for palette,
  glass, toggles and sidebar. *(Designer's call.)* The UI-automation screenshot script used ad hoc in Phase 1
  is added to the repo as `tools/Capture-Screens.ps1`:
  - it builds an `asInvoker`, portable-mode dev copy, so there is no UAC prompt and no system changes;
  - it navigates each page through UI Automation (falling back to clicking bounds);
  - it saves window captures to an output folder.

  It does not drive the real elevated app. That stays a manual check.
- **Manual**: scroll smoothness on the Tweaks page; animations off when Windows "Animation effects" is
  off; contrast spot-check with a color picker.

## 11. Decisions log

**Decided by the owner**
- Restyle to match the references.
- Dark-only.
- Glass approach 1 (app-drawn background plus translucent panels).

**Designer's calls (open to change)**
- Restyle first, then Presets, then Impact.
- Exact color tokens.
- Segoe UI Variable; no bundled font.
- MotionPolicy with a Follow-Windows default.
- Presets only turn tweaks on.
- `ResetToDefault` as a new change kind.
- Built-in preset intents.
- User presets as JSON with ids only.
- Noise-band rule.
- TraceEvent for DPC/ISR, labelled "execution time".
- Presets (and the Windows Defaults reset) run as their own batch and never include Pending changes.
- A screenshot tool checked into `tools/`, running against an unelevated dev copy.

## 12. Left to the builder

- Exact ribbon shapes and the caching technique.
- Whether to keep the toggle micro-texture.
- Fluent icon choices.
- The exact tweak ids per built-in preset, within §7.2 intents.
- Snapshot comparison picker UI details.
