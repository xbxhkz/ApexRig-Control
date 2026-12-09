# ApexRig-Control

A free, open-source, all-in-one Windows 11 tuning tool. Every toggle tells you
what it does, what it affects, and what it can break before you flip it, and
every change is recorded so it can be reverted. Risky tweaks live behind an
Advanced switch; tweaks that can stop Windows booting require an explicit
confirmation and a restore point.

> **SmartScreen warning:** release builds are currently unsigned, so Windows
> SmartScreen will warn on first run. Verify the SHA-256 checksum published
> with each release.

Requires Windows 11 24H2 or later (x64). Runs as administrator.

The app and installer use the ARC icon.

## What it does

- **Tweaks** — about 95 Windows settings (privacy, AI features, performance, services, Explorer, …), each with what it
  changes, what it can break, and how sure we are it helps.
- **Intel CPU / AMD CPU** — Tweaks categories for what's specific to your processor (only your vendor's shows):
  - **Checks**, cards that tell you about a problem and how to fix it, like Intel's 13th/14th Gen instability fix
    (microcode 0x12F) or a missing AMD 3D V-Cache driver. The Dashboard shows a one-line note when a check finds a
    problem.
  - **A few vendor tweaks**, like preferring performance cores on Intel hybrid CPUs.
  - **Warnings** on general tweaks that hurt your CPU, like turning off Game Mode on a dual-CCD Ryzen X3D.
- **Presets** — one click for a whole set (Privacy, Balanced Gaming, Competitive, Debloat, Laptop battery).
- **Impact** — before/after measurements: startup time, DPC/ISR latency, memory, background processes.
- **Power** — manage power plans and tune the settings that matter for responsiveness.
- **Interrupts (MSI)** — see and switch message-signaled interrupts per device.
- **NVIDIA** — explore every driver profile setting (like NVIDIA Profile Inspector), tune common ones with
  explanations, and edit game profiles. Every setting in Explore has a plain-language explanation, and ones NVIDIA
  doesn't document say so. The **Driver** tab downloads an NVIDIA-signed driver, leaves out the parts you don't want
  (NVIDIA App, telemetry, ShadowPlay…) and installs it silently, with a restore point first. It does a **Clean
  install** by default (NVIDIA's own clean-install option, which resets your driver settings); choose **Keep my
  settings** to install over the top. A deeper clean (Safe Mode, DDU-style) is built but switched off until it has
  been tested on a spare PC.
- **AMD** (Radeon; appears only when an AMD graphics card is found, next to NVIDIA on laptops with both) —
  **Curated** explains and changes AMD Software's system-wide settings (Anti-Lag, Chill, Boost, Image Sharpening,
  Enhanced Sync, anti-aliasing, anisotropic filtering, tessellation and more) and can reset the shader cache;
  **Explore** lists every raw value the driver keeps for the card, with defaults and a "Changed" marker, and edits
  number and text values (Critical, restart needed); **Games** gives a game its own ApexRig profile (anisotropic
  filtering and tessellation for now), with export and import. Profiles made in AMD Software aren't shown; if a game
  already has one, ApexRig's profile takes over that game, and after undoing you may need to re-check the game in AMD
  Software. **Driver** finds AMD's newest Adrenalin package (or uses one you downloaded), checks it's signed by AMD and
  supports your card, shows whether it's newer than yours, then opens AMD's own installer after a restore point.
  Installing the driver itself (driver only, clean install, deep clean) is built but switched off until it has been
  tested on a Radeon card.
  Built and tested against simulated AMD drivers only — please report anything that looks wrong on a real card.
- **Intel** (Intel graphics) — appears for Intel Arc cards and for PCs whose only graphics is Intel. On a laptop where
  Intel graphics sits beside an NVIDIA or AMD card it stays hidden unless you turn on **Settings → Show the Intel
  graphics page**. **Curated** explains and changes the driver's system-wide 3D settings that your GPU reports
  (frame limiter, low latency, anisotropic filtering, anti-aliasing, sharpening, tessellation and more; unsupported
  ones are hidden); **Explore** lists every raw value the driver keeps for the adapter and edits number and text values
  (Critical, restart needed); **Games** sets those values for one game by its program name, with export and import.
  Intel's library can't list or remove a game's settings, so the Games list shows the games changed in ApexRig, and
  undo puts the game's previous values back rather than removing its entry. **Driver** opens the right Intel download
  page for your graphics in your browser (Intel's site can't be checked by ApexRig), then checks the file you
  downloaded: signed by Intel, supports your graphics, newer or older than yours. It then opens Intel's own installer
  after a restore point. Installing the driver only (pnputil) is built but switched off until it has been tested.
  Tested on Intel integrated graphics only, not on an Arc card — please report anything that looks wrong.
- **History & Restore** — every change is recorded and can be undone; risky changes get a restore point first.

## Download

Get the latest version from the [Releases page](https://github.com/xbxhkz/ApexRig-Control/releases). Each release has:

| File | What it is |
|---|---|
| `ApexRig-Control-<version>-setup-x64.exe` | Installer. Installs to Program Files with a Start menu entry; your change history lives in `%ProgramData%\ApexRig-Control`. |
| `ApexRig-Control-<version>-portable-x64.zip` | Portable. Unzip anywhere and run `ApexRig-Control.exe`; everything is stored in an `ApexRig-Data` folder next to it. |
| `SHA256SUMS.txt` | Checksums for both files. |

Check a download before running it (PowerShell, in the download folder):

```powershell
(Get-FileHash .\ApexRig-Control-0.4.0-setup-x64.exe -Algorithm SHA256).Hash.ToLower()
# compare with the matching line in SHA256SUMS.txt
```

**Uninstalling doesn't undo your tweaks.** Open ApexRig-Control and use History & Restore → Revert all first.

## Building a release

Releases are built by GitHub Actions when a `vX.Y.Z` tag is pushed (`.github/workflows/release.yml`), and published
as a draft for review. The same script works locally (needs the .NET 10 SDK and Inno Setup 6):

```powershell
pwsh -NoProfile -File tools/Build-Release.ps1 -Version 0.4.0 -OutDir artifacts
```

It runs the unit tests, publishes the single-file exe, starts it with `--selftest` from a portable staging folder
(nothing outside that folder is touched), then builds the portable zip, the installer and `SHA256SUMS.txt`.
