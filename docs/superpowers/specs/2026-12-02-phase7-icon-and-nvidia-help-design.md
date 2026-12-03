# ApexRig-Control — Phase 7: App Icon and NVIDIA Setting Explanations (short designs)

Both approved by the owner on 2026-12-02.

## 1. App and installer icon

- **Intent:** the app, its installer and its uninstall entry show a recognisable ApexRig icon instead of Windows'
  generic ones.
- **Design (owner's pick, option 2 of 3):** rounded-square tile in the app's navy background (`#0A0E27` → `#120F33`,
  top to bottom), a thin blue→cyan rim (`#3B82F6` → `#22D3EE`, diagonal), "ARC" in Segoe UI Black filled with the same
  gradient. At 64 px and larger, "ApexRig Control" in Segoe UI Semilight, light text (`#E6E8F5`), sits below "ARC"
  (owner's request); at 48 px and smaller only "ARC" is drawn (Claude's call: the name is unreadable there).
- **Sizes in the .ico:** 16, 20, 24, 32, 40, 48, 64, 96, 128, 256 (PNG-compressed 256).
- **Where it's used:** `ApplicationIcon` of the app exe (both publish layouts), the main window's title-bar/taskbar
  icon, Inno Setup `SetupIconFile` (setup.exe) and `UninstallDisplayIcon` (Settings → Apps; it already points at the
  installed exe, which now carries the icon).
- **Approaches:** a checked-in generator script (Python + Pillow, `tools/Make-Icon.py`) producing
  `src/ApexRig.App/Resources/ApexRig.ico` (chosen: reproducible, sizes drawn separately) vs a hand-made image file
  (rejected: can't be regenerated when the look changes). The .ico is committed; the script is only re-run when the
  design changes.
- **Non-goals:** a light-theme variant, a Store/MSIX tile set.

## 2. NVIDIA setting explanations in Explore

- **Intent:** people browsing NVIDIA page → Explore understand what each setting is.
- **Design:** a hand-written `catalog/nvidia-setting-help.yaml` (embedded like the other references), keyed by setting
  id: `id`, `summary` (one or two plain sentences: what it does, and the usual trade-off). The generated name table
  (`nvidia-setting-names.yaml`, "do not edit by hand") is not touched. The 24 curated settings use their existing
  curated description when no help entry exists. Explore shows the text under the setting name in the secondary
  text style, wrapped, at most two lines (full text in the tooltip).
- **Accuracy rule (anti-goal: a confident wrong explanation):** text only says what NVIDIA's documentation (NVAPI SDK,
  Control Panel help) or Profile Inspector's well-known notes support. Undocumented internal settings get one shared
  line: "Internal NVIDIA setting with no public description; leave it unless a guide you trust says otherwise."
  Settings with no help entry and no curated text show that same line.
- **Approaches:** separate help file (chosen) vs adding text to the generated names file (rejected: the generator
  overwrites it) vs fetching descriptions online (rejected: no network content in the catalog).
- **Validation:** unknown keys rejected with line numbers (like the other YAML references); ids must be unique; a
  catalog test checks every curated setting and every setting in the names table resolves to some text.

- **Owner addition (2026-12-02):** each summary first says what the thing *is* in plain words (e.g. what ambient
  occlusion is), then what the setting changes and the usual trade-off; up to 300 characters; Explore shows up to
  three lines (full text in the tooltip). Help entries may also cover the 24 curated settings (a help entry wins over
  the curated description). Undocumented settings keep the shared line.
