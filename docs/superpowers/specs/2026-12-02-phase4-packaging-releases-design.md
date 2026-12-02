# ApexRig-Control — Phase 4: Packaging and Releases

Builds on the main spec (`2026-12-01-apexrig-control-design.md`, §7.12 Distribution and updates, §9 build order step 4).

## 1. Intent

Make ApexRig-Control something people can download and run. A tagged commit produces a portable exe and an
installer, verified by the test suite, published as a GitHub Release with SHA-256 checksums. Done now, before the
NVIDIA phases, so test builds can be shared with testers.

## 2. Goals

- **Portable build:** one self-contained `ApexRig-Control.exe` (x64, .NET runtime included), shipped in a zip next
  to a `portable.flag` file so data stays beside the exe.
- **Installer:** Inno Setup, per-machine, to `Program Files\ApexRig-Control`, Start menu shortcut, uninstaller.
- **Release pipeline:** GitHub Actions on a **private** repo (owner decision, option B). Pushing a `v*` tag builds,
  runs the unit test suites, packages both artifacts, writes `SHA256SUMS.txt`, and creates a **draft** GitHub Release.
  Pull requests and pushes to `main` run build + tests only.
- **Versioning:** one version number shown in the app (Settings → About) and stamped on both artifacts.
- **Opt-in update check:** off by default. The user is asked once; when on, the app asks the GitHub Releases API
  for the latest release and, if newer, offers to open the release page. No downloading, no auto-install.

## 3. Non-goals

- Code signing (budget-dependent; README already explains SmartScreen).
- Auto-update or in-app download.
- MSIX, winget, Chocolatey, Scoop.
- ARM64.
- Making the repo public (a one-switch decision for later).

## 4. Anti-goals

- **The installer or uninstaller silently changes the user's tweaks.** Uninstall never reverts anything. It tells
  the user to use "Revert all" in the app first, and asks whether to keep the change journal.
- **An artifact that differs from what was tested.** Release artifacts are built from the tagged commit in CI,
  after the tests pass on that same commit.
- **Phoning home without consent.** No network call happens until the user turns the update check on.
- **The update check trusting the network.** The response is treated as untrusted: size-capped, strictly parsed,
  and the only thing ever opened is an `https://github.com/<owner>/<repo>/releases/...` URL.

## 5. Constraints

- The app always runs elevated (`requireAdministrator`); the installer is per-machine and elevated too.
- WPF can't be trimmed. Single-file publish needs native libraries bundled (`IncludeNativeLibrariesForSelfExtract`).
  **TraceEvent (Impact page ETW) is a special case:** its native DLLs (`amd64\KernelTraceControl.dll`,
  `amd64\msdia140.dll`) arrive as content items, not runtime natives, so the flag above doesn't bundle them.
  *Designer's call:* bundle them too (`IncludeAllContentForSelfExtract`) and prove the ETW path works from the
  single exe in the selftest (§7.2). If TraceEvent can't find them when bundled, fall back to shipping an `amd64\`
  folder beside the exe in both the zip and the installer, and drop the "one exe" wording.
- The private repo is on the GitHub Free plan: Actions minutes on Windows runners count double, so CI does
  only what's needed (no integration tests — they need an elevated VM).
- The repo is private, so the in-app update check can't read its releases anonymously. **The update check stays
  built but off in the UI until the repo is public** (see §7.5).
- Data folder rules are already built (`DataPaths.Resolve`): portable when `ApexRig-Data\` or `portable.flag`
  is beside the exe, otherwise `%ProgramData%\ApexRig-Control`.

## 6. Approaches considered

| | Approach | Trade-off |
|---|---|---|
| A | Public repo + Actions | Free and transparent, but publishes the code before v1. |
| **B (chosen)** | **Private repo + Actions** | Real pipeline now, nothing public; limited free minutes; anonymous update check can't work until public. |
| C | Local build script only | No repo, but manual uploads and builds nobody else can reproduce. |

Owner picked **B**.

## 7. Design

### 7.1 Versioning

- `Directory.Build.props` holds `<Version>0.4.0</Version>` (phase-aligned pre-release numbering: 0.1 = Phase 1 …).
- CI overrides it from the tag: `v0.4.0` → `-p:Version=0.4.0`. A tag that doesn't match `v<major>.<minor>.<patch>`
  (optional `-suffix`) fails the release job.
- The app reads its version from the assembly's informational version and shows it in Settings → About, with the
  short commit hash CI passes in (`SourceRevisionId`).

### 7.2 Build scripts (local and CI use the same ones)

`tools/Build-Release.ps1 -Version 0.4.0 [-OutDir artifacts]`:
1. `dotnet test` for Core, Catalog and App test projects (Release). Stops on failure.
2. `dotnet publish src/ApexRig.App -c Release -r win-x64 --self-contained -p:PublishSingleFile=true
   -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:Version=…`
3. **Portable zip** `ApexRig-Control-<ver>-portable-x64.zip`: the exe, an empty `portable.flag`, `LICENSE`,
   `README.md`, and `THIRD-PARTY-NOTICES.txt`.
4. **Installer** `ApexRig-Control-<ver>-setup-x64.exe` via `iscc installer/ApexRig-Control.iss /DAppVersion=<ver>`.
5. `SHA256SUMS.txt` covering both files, in `sha256sum` format.

A smoke check after publish: the script copies the published exe into a temporary **staging folder that contains
`portable.flag`**, so every data write lands in that temp folder and never in the real `%ProgramData%` data, then
runs it with a hidden `--selftest` switch. *Designer's call* on scope (close to a real launch, no window shown):
- build the host exactly as a normal start does, then resolve every registered service, including `MainWindow` and
  every page and view model, on an STA thread with a WPF `Application` (catches missing XAML, resources, DI wiring);
- load the catalog, presets, power and MSI references;
- start the DPC/ISR ETW sampler for about one second and stop it (catches missing TraceEvent natives);
- read-only system queries (WMI, devices, power plans) are allowed; **no tweak is applied, nothing is written
  outside the staging folder**;
- exit code 0 = pass, non-zero = fail, with the failure text written to `selftest.log` in the staging folder.
CI runners are admin, so the elevated ETW session works there.

### 7.3 Installer (Inno Setup)

- `installer/ApexRig-Control.iss`. AppId is a fixed GUID (so upgrades replace in place).
- Per-machine (`PrivilegesRequired=admin`), x64 only (`ArchitecturesAllowed=x64os`,
  `ArchitecturesInstallIn64BitMode=x64os`), Windows 11 24H2+ check (build ≥ 26100) with a clear message.
- Installs the single exe plus LICENSE/README/notices. Start menu shortcut; optional desktop shortcut (unchecked).
- Never writes `portable.flag`, so installed copies use `%ProgramData%\ApexRig-Control`.
- Upgrade: closes a running ApexRig-Control (Restart Manager) and replaces the exe; data is untouched.
- **Uninstall:**
  - First page text: "Uninstalling doesn't undo your tweaks. To put Windows back, open ApexRig-Control and use
    History & Restore → Revert all before uninstalling."
  - Asks: "Keep your change history and settings?" Default **Yes**. Yes leaves `%ProgramData%\ApexRig-Control`
    alone; No deletes it.
  - Silent uninstall (`/SILENT`, `/VERYSILENT`) always keeps the data.

### 7.4 CI (GitHub Actions)

- `.github/workflows/ci.yml`: on PR and push to `main` — `windows-latest`, setup .NET from `global.json`,
  `dotnet build -c Release` (warnings are errors already), `dotnet test` for Core, Catalog and App.
  Integration tests are not run (gated anyway).
- `.github/workflows/release.yml`: on push of tag `v*` — validate tag, install Inno Setup (Chocolatey
  `innosetup`, pinned version), run `tools/Build-Release.ps1`, then `gh release create <tag> --draft` with the
  three files and generated notes. Draft so the owner reviews before publishing. *Designer's call:* a tag with a
  suffix (`v0.5.0-beta.1`) also gets `--prerelease`, so the update check (which reads `releases/latest`) never
  offers it to users.
- Actions pinned to major versions (`actions/checkout@v4`, `actions/setup-dotnet@v4`); `permissions:` least
  privilege (`contents: read` for CI, `contents: write` only for the release job).
- NuGet package cache to save minutes.

### 7.5 Update check (opt-in)

- `AppSettings` gains `UpdateCheck` (`Unasked` / `On` / `Off`), default `Unasked`.
- `IUpdateChecker.CheckAsync()` → `Newer(version, url)` / `UpToDate` / `Failed(reason)`.
  - GET `https://api.github.com/repos/<owner>/<repo>/releases/latest`, 10 s timeout, `User-Agent: ApexRig-Control`,
    response capped at 1 MB, parse only `tag_name` and `html_url`.
  - `html_url` must start with `https://github.com/<owner>/<repo>/releases/`; otherwise Failed.
  - Version compare is semantic (ignores a leading `v`); drafts and pre-releases are excluded by the endpoint.
- Owner/repo come from one constant in the app (`ReleaseInfo`).
- **Gated off while the repo is private:** a build property `UpdateCheckEnabled` (default false) hides the first-run
  question and the Settings toggle. Flip it to true in the release that makes the repo public. The code, tests
  and UI exist now.
- When enabled: the first time the Dashboard is shown while the setting is `Unasked`, a one-time InfoBar asks
  "Check GitHub for new versions when ApexRig starts?" with Turn on / No thanks. Settings has the same toggle.
  When on, the check runs once per start in the background; a newer version shows a non-blocking InfoBar with
  "View release" (opens the browser) and "Dismiss".

### 7.6 Repo setup

- Create **private** repo `ApexRig-Control` under the owner's GitHub account with `gh repo create`, push `main`,
  and push no tags until the first release is cut.
- `.gitignore`: `artifacts/` and `TestResults/` are already ignored; add `.superpowers/` (plan scratch).
- Settings → About currently says the app "makes no network connections" and is "open source". Reword: no
  network connections unless the update check is turned on, and "source available on GitHub" until the repo is
  public.
- `THIRD-PARTY-NOTICES.txt` lists NuGet dependencies and their licenses (WPF-UI MIT, CommunityToolkit MIT,
  YamlDotNet MIT, TraceEvent MIT, Microsoft.Extensions MIT).

### 7.7 Testing

- Unit: version/tag parsing, semantic compare, update-check parsing (valid, oversized, bad URL host, malformed JSON,
  timeout → Failed), settings migration (`UpdateCheck` missing → Unasked).
- App: Dashboard first-run prompt appears only when enabled and Unasked; choices persist; Settings toggle.
- Script: `Build-Release.ps1` run locally produces three files whose hashes match `SHA256SUMS.txt`; the published exe
  passes `--selftest`.
- Manual (owner, VM): install → run → upgrade over itself → uninstall keep/delete; portable zip on a clean folder
  writes data beside the exe.

## 8. Decided by the owner

- Option B: private GitHub repo now, GitHub Actions builds, public later.
- (From the main spec) Inno Setup per-machine installer, portable single-file exe, GitHub Releases with SHA-256,
  opt-in update check that only opens the release page, uninstaller never reverts tweaks.

## 9. Calls made by the designer (open to change)

- Version `0.4.0` for this phase; tags `vX.Y.Z`; suffix tags become pre-releases.
- `--selftest` runs from a temp staging folder with `portable.flag`, resolves the whole UI, briefly runs ETW.
- TraceEvent natives bundled into the exe, with an `amd64\` folder beside it as the fallback.
- First-run update prompt = first Dashboard visit while `Unasked`.
- Releases are created as **drafts**.
- CI runs unit suites only.
- Portable zip ships `portable.flag`.
- Uninstall keeps data by default.
- Update check built now but hidden until the repo goes public.
- `--selftest` smoke switch.
- Inno Setup installed in CI via Chocolatey (pinned).

## 10. Left to the builder

- Exact Inno Setup wizard pages/wording beyond §7.3.
- Whether `--selftest` writes to stdout (WinExe has no console; exit code is the contract).
- Chocolatey Inno Setup version pin.
