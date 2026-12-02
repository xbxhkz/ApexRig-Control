# Phase 4: Packaging and Releases Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A tagged commit becomes a tested portable zip + Inno Setup installer + SHA256SUMS in a draft GitHub Release on a private repo, and the app gains a version, a startup self-test and a (gated) opt-in update check.

**Architecture:** One PowerShell script (`tools/Build-Release.ps1`) does test → publish single-file → self-test in a portable staging folder → zip → installer → checksums, and is used unchanged locally and by GitHub Actions. Version parsing and the update check live in `ApexRig.Core/Updates` (pure, unit-tested); the App adds a `--selftest` path and UI for the update prompt, hidden behind a build-time flag while the repo is private.

**Tech Stack:** .NET 10 SDK 10.0.404, WPF, xunit.v3 + Shouldly, Inno Setup 6, GitHub Actions (`windows-latest`), `gh` CLI.

**Spec:** `docs/superpowers/specs/2026-12-02-phase4-packaging-releases-design.md` (builds on main spec §7.12).

## Global Constraints

- x64 only; Windows 11 24H2+ (build ≥ 26100). The app is `requireAdministrator`.
- Version for this phase: `0.4.0`. Tags: `v<major>.<minor>.<patch>` with optional `-<suffix>`; suffix tags are pre-releases.
- Artifact names: `ApexRig-Control-<ver>-portable-x64.zip`, `ApexRig-Control-<ver>-setup-x64.exe`, `SHA256SUMS.txt` (`<hex>  <filename>` lines, lowercase hex, two spaces).
- Portable zip contents: `ApexRig-Control.exe`, empty `portable.flag`, `LICENSE`, `README.md`, `THIRD-PARTY-NOTICES.txt`.
- Installed copies never get `portable.flag`; data = `%ProgramData%\ApexRig-Control`. Uninstall never reverts tweaks; asks "Keep your change history and settings?" default Yes; silent uninstall keeps data.
- Releases are created as **drafts**. CI runs Core, Catalog and App test projects only (never Integration).
- No network call unless the user turned the update check on. The update check stays hidden while `UpdateCheckEnabled` is false (it is false in this phase).
- Update check: GET `https://api.github.com/repos/xbxhkz/ApexRig-Control/releases/latest`, 10 s timeout, `User-Agent: ApexRig-Control`, body capped at 1 MB, reads only `tag_name` and `html_url`; `html_url` must start with `https://github.com/xbxhkz/ApexRig-Control/releases/`.
- The repo is **private** (`xbxhkz/ApexRig-Control`). Workflow permissions least-privilege; actions pinned to major versions.

## Review Focus

1. **`--selftest` run from a non-portable folder** (e.g. a dev running the raw publish output) would touch the real `%ProgramData%` data — it must refuse and exit non-zero instead. Pinned in Task 2 (`Selftest_refuses_without_portable_data`).
2. **Hostile or odd update responses** (wrong host in `html_url`, 2 MB body, not JSON, missing fields, timeout) must give `Failed`, never open a URL. Pinned in Task 5.
3. **Malformed or odd tags** (`v1.2`, `1.2.3`, `v1.2.3-`, `v01.2.3`, `v1.2.3-beta.1`) must be rejected or classed correctly as pre-release. Pinned in Task 1.
4. **A settings file from an older version** (no `UpdateCheck` property) must load as `Unasked`, keeping the other settings. Pinned in Task 5.
5. **Update check gated off** must make zero network calls and show no prompt or toggle, whatever the saved setting says. Pinned in Task 6 (`Gated_off_never_checks_or_prompts`).

---

### Task 0: Private repo, ignore rules, version

**Files:**
- Modify: `.gitignore` (add `.superpowers/`), `Directory.Build.props` (add `<Version>0.4.0</Version>`)

- [ ] **Step 1:** Add `.superpowers/` to `.gitignore`; `git rm -r --cached .superpowers` if anything is tracked. Add `<Version>0.4.0</Version>` to `Directory.Build.props`.
- [ ] **Step 2:** Run `dotnet build ApexRig.sln -c Release` → Expected: 0 warnings, 0 errors.
- [ ] **Step 3:** Commit `chore: version 0.4.0 and ignore plan scratch`.
- [ ] **Step 4:** `gh repo create xbxhkz/ApexRig-Control --private --source . --remote origin --push` (owner-approved in the design). Expected: `git remote -v` shows origin; `gh repo view --json visibility` → `PRIVATE`. Push no tags.

---

### Task 1: Release version parsing

**Files:**
- Create: `src/ApexRig.Core/Updates/ReleaseVersion.cs`
- Test: `tests/ApexRig.Core.Tests/Updates/ReleaseVersionTests.cs`

**Interfaces:**
- Produces: `public sealed record ReleaseVersion(int Major, int Minor, int Patch, string? Suffix) : IComparable<ReleaseVersion>` with `static bool TryParse(string? text, out ReleaseVersion? v)` (accepts an optional leading `v`), `bool IsPreRelease => Suffix is not null`, `override string ToString()` → `1.2.3` or `1.2.3-beta.1`. Ordering: numeric major/minor/patch; a pre-release sorts below the same version without suffix; suffixes compare ordinally.

- [ ] **Step 1: Failing tests**
  - `Parses_plain_and_v_prefixed`: `"v0.4.0"` and `"0.4.0"` → (0,4,0,null).
  - `Parses_suffix_as_prerelease`: `"v0.5.0-beta.1"` → Suffix `"beta.1"`, `IsPreRelease` true.
  - `Rejects_malformed`: `"v1.2"`, `"v1.2.3-"`, `"v01.2.3"`, `"v1.2.3.4"`, `"v1.-2.3"`, `""`, `null`, `" v1.2.3"` → false.
  - `Orders_numerically_and_prerelease_below_release`: `1.10.0 > 1.9.0`; `0.5.0-beta.1 < 0.5.0`; `0.4.0 == ParseOf("v0.4.0")`.
- [ ] **Step 2:** `dotnet test --project tests/ApexRig.Core.Tests --filter-class "*ReleaseVersionTests"` → FAIL (compile).
- [ ] **Step 3:** Implement with a `[GeneratedRegex(@"^v?(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)(?:-([0-9A-Za-z.-]+))?\z")]`.
- [ ] **Step 4:** Same command → PASS.
- [ ] **Step 5:** Commit `feat(core): release version parsing`.

---

### Task 2: `--selftest` and version in About

**Files:**
- Create: `src/ApexRig.App/SelfTest.cs`, `src/ApexRig.App/AppInfo.cs`
- Modify: `src/ApexRig.App/App.xaml.cs` (branch on `--selftest` before normal startup), `src/ApexRig.App/Pages/SettingsPage.xaml` (About: version line + reworded text), `src/ApexRig.App/Pages/SettingsViewModel.cs` (expose `VersionText`)
- Test: `tests/ApexRig.App.Tests/SelfTestTests.cs`, `tests/ApexRig.App.Tests/AppInfoTests.cs`

**Interfaces:**
- Produces: `public static class AppInfo { string Version { get; } /* informational version without +hash */; string? Commit { get; } /* text after '+', up to 7 chars */; string DisplayText { get; } /* "Version 0.4.0 (abc1234)" or "Version 0.4.0" */ }`.
- Produces: `public static class SelfTest { const string Switch = "--selftest"; static int Run(IServiceProvider services, DataPaths paths, IReadOnlyList<Type> uiTypes, Func<TimeSpan, string?> etwProbe, Action<string> log); }` Exit codes: 0 pass, 2 a step failed, 3 not portable. Steps in order: refuse unless `paths.IsPortable`; resolve every `uiTypes` entry plus `CatalogState`, `PowerTweakSource`, `MsiTweakSource`; load `PresetLoader.LoadEmbedded()`, `PowerSettingsReference.LoadEmbedded()`, `MsiReference.LoadEmbedded()` (each non-empty); run `etwProbe(1 s)` → null = ok, text = failure reason. Each step logs `PASS <name>` / `FAIL <name>: <message>`; stops at the first failure.
- `App.OnStartup` with `--selftest`: load+validate catalog as today, `Hosting.Build`, then `uiTypes` = `MainWindow` + every `ShellNavigation.Main`/`Footer` page type, `etwProbe` = run `IDpcIsrSampler.Run` and return `stats.UnavailableReason` when unavailable; write the log to `<DataPaths.Root>\selftest.log`; `Shutdown(exitCode)` without showing a window.

- [ ] **Step 1: Failing tests** (`SelfTestTests`, using a `ServiceCollection` with stub services and a temp `DataPaths`):
  - `Selftest_refuses_without_portable_data`: `paths.IsPortable == false` → returns 3, log contains `FAIL portable`, nothing else resolved.
  - `Selftest_passes_when_everything_resolves`: → 0, log has a `PASS` line per step.
  - `Selftest_fails_on_unresolvable_type`: `uiTypes` contains an unregistered type → 2, `FAIL` names the type.
  - `Selftest_fails_when_etw_probe_reports_reason`: probe returns `"KernelTraceControl.dll not found"` → 2, log contains it.
  - `AppInfoTests.Display_text_has_version_and_short_commit`: `AppInfo.Format("0.4.0+abcdef1234")` → `"Version 0.4.0 (abcdef1)"`; `Format("0.4.0")` → `"Version 0.4.0"` (expose `internal static string Format(string informational)`).
- [ ] **Step 2:** `dotnet test --project tests/ApexRig.App.Tests --filter-class "*SelfTestTests"` → FAIL (compile).
- [ ] **Step 3:** Implement. About text becomes: "ApexRig-Control is free (MIT). Source on GitHub. It sends no telemetry and makes no network connections unless you turn on the update check." plus `{Binding VersionText}`.
- [ ] **Step 4:** Same command, and `--filter-class "*AppInfoTests"` → PASS. Then manual: `dotnet build src/ApexRig.App -c Release`, create `bin\x64\Release\net10.0-windows\portable.flag`, run `ApexRig-Control.exe --selftest; $LASTEXITCODE` from an elevated shell → `0`; delete the flag and rerun → `3`.
- [ ] **Step 5:** Commit `feat(app): selftest switch and version in About`.

---

### Task 3: Installer script

**Files:**
- Create: `installer/ApexRig-Control.iss`, `THIRD-PARTY-NOTICES.txt`

Values the script must contain:
- `AppId={{6F3C2A1E-8B47-4D2E-9F1A-3C5B7E9D2A41}`, `AppName=ApexRig-Control`, `AppVersion={#AppVersion}` (passed `/DAppVersion=`), `AppPublisher=ApexRig-Control contributors`, `DefaultDirName={autopf}\ApexRig-Control`, `PrivilegesRequired=admin`, `ArchitecturesAllowed=x64os`, `ArchitecturesInstallIn64BitMode=x64os`, `MinVersion=10.0.26100`, `CloseApplications=yes`, `OutputBaseFilename=ApexRig-Control-{#AppVersion}-setup-x64`, `UninstallDisplayIcon={app}\ApexRig-Control.exe`, `LicenseFile=LICENSE`.
- `[Files]` from `{#PublishDir}` (passed `/DPublishDir=`): the exe, plus `LICENSE`, `README.md`, `THIRD-PARTY-NOTICES.txt`. Never `portable.flag`.
- `[Icons]` Start menu entry; `[Tasks]` desktop icon, unchecked.
- `[Code]`:
  - `InitializeUninstall`: unless `UninstallSilent`, `MsgBox` with exactly "Uninstalling doesn't undo your tweaks. To put Windows back, open ApexRig-Control and use History & Restore → Revert all before uninstalling.\n\nContinue uninstalling?" (Yes/No; No cancels).
  - `CurUninstallStepChanged(usPostUninstall)`: unless silent, ask "Keep your change history and settings?" (default Yes). On No, `DelTree(ExpandConstant('{commonappdata}\ApexRig-Control'), True, True, True)`.
- `THIRD-PARTY-NOTICES.txt`: WPF-UI (MIT), CommunityToolkit.Mvvm (MIT), YamlDotNet (MIT), Microsoft.Diagnostics.Tracing.TraceEvent (MIT), Microsoft.Extensions.* (MIT), .NET runtime (MIT), each with the copyright line from its package license.

- [ ] **Step 1:** Write both files.
- [ ] **Step 2:** Compile against a throwaway publish dir: `& "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe" /DAppVersion=0.4.0 /DPublishDir=<dir with exe+files> /O$env:TEMP\iss-test installer\ApexRig-Control.iss` → Expected: `Successful compile`, file `ApexRig-Control-0.4.0-setup-x64.exe` exists. (Installing is a manual VM step in Task 7.)
- [ ] **Step 3:** Commit `build: inno setup installer`.

---

### Task 4: Release build script

**Files:**
- Create: `tools/Build-Release.ps1`
- Create: `src/ApexRig.App/Properties/PublishProfiles/Release-x64.pubxml`

**Interfaces:**
- Consumes: Task 1 tag rules (re-implemented in PowerShell with the same regex), Task 2 `--selftest` exit codes, Task 3 `.iss` defines.
- Produces: `tools/Build-Release.ps1 -Version <x.y.z[-s]> [-OutDir artifacts] [-SkipTests]`; writes the three artifacts to `OutDir`; exits non-zero on any failure. CI calls exactly this.

Publish profile `Release-x64.pubxml` (kept out of the csproj so normal builds and the test projects that reference the app are unaffected): `Configuration=Release`, `RuntimeIdentifier=win-x64`, `SelfContained=true`, `PublishSingleFile=true`, `IncludeNativeLibrariesForSelfExtract=true`, `IncludeAllContentForSelfExtract=true`, `EnableCompressionInSingleFile=true`, `DebugType=embedded`.

Script steps: validate `-Version` against the Task 1 regex (without `v`) → unless `-SkipTests`, `dotnet test` the three unit projects in Release → `dotnet publish src/ApexRig.App -p:PublishProfile=Release-x64 -p:Version=$Version -o <tmp>\publish` → assert the publish dir contains only `ApexRig-Control.exe` (debug info is embedded, so no `.pdb`); if an `amd64\` folder or any other file appears, fail with a message pointing at the fallback in spec §5 → copy exe to `<tmp>\staging` with an empty `portable.flag`, run `--selftest` (wait for exit), require exit 0, print `selftest.log` either way → build the zip → run ISCC with `/DAppVersion` and `/DPublishDir` → write `SHA256SUMS.txt` → print the three paths.

- [ ] **Step 1:** Write the publish profile and the script.
- [ ] **Step 2:** From an elevated shell: `pwsh -NoProfile -File tools/Build-Release.ps1 -Version 0.4.0 -OutDir artifacts` → Expected: selftest log all `PASS` (including `PASS etw`), three files in `artifacts\`, and `Get-FileHash` of each matches its line in `SHA256SUMS.txt`.
  - If `PASS etw` fails because TraceEvent can't find its natives inside the bundle: apply the spec §5 fallback (exclude the two DLLs from the bundle, ship `amd64\` beside the exe in zip and installer), ledger it as a Ruling, and rerun.
- [ ] **Step 3:** Unzip the portable zip into a temp folder, list it → exactly the five Global Constraints files.
- [ ] **Step 4:** Commit `build: release script with selftest, zip, installer and checksums`.

---

### Task 5: Update check (core) and setting

**Files:**
- Create: `src/ApexRig.Core/Updates/UpdateChecker.cs`, `src/ApexRig.Core/Updates/ReleaseInfo.cs`
- Modify: `src/ApexRig.Core/Storage/AppSettings.cs` (new last positional parameter)
- Test: `tests/ApexRig.Core.Tests/Updates/UpdateCheckerTests.cs`, add to `tests/ApexRig.Core.Tests/Storage/DataPathsTests.cs`

**Interfaces:**
- Produces: `public enum UpdateCheckChoice { Unasked, On, Off }`; `AppSettings(..., AnimationMode Animations, UpdateCheckChoice UpdateCheck = UpdateCheckChoice.Unasked)`.
- Produces: `public static class ReleaseInfo { const string Owner = "xbxhkz"; const string Repo = "ApexRig-Control"; static string LatestApi; static string ReleasesPrefix; }` and `public static bool UpdateCheckEnabled` read from assembly metadata `ApexRig.UpdateCheckEnabled` (MSBuild property `UpdateCheckEnabled`, default `false`, emitted via `<AssemblyMetadata Include="ApexRig.UpdateCheckEnabled" Value="$(UpdateCheckEnabled)" />` in `Directory.Build.props`).
- Produces: `public abstract record UpdateResult { sealed record Newer(ReleaseVersion Version, Uri Page); sealed record UpToDate; sealed record Failed(string Reason); }`; `public interface IUpdateChecker { Task<UpdateResult> CheckAsync(ReleaseVersion current, CancellationToken ct); }`; `public sealed class GitHubUpdateChecker(HttpMessageHandler handler, TimeSpan? timeout = null) : IUpdateChecker`.

- [ ] **Step 1: Failing tests** (fake `HttpMessageHandler` returning canned responses):
  - `Newer_release_returns_page`: `{"tag_name":"v0.5.0","html_url":"https://github.com/xbxhkz/ApexRig-Control/releases/tag/v0.5.0"}`, current 0.4.0 → `Newer(0.5.0, url)`; request had `User-Agent: ApexRig-Control` and GET to `ReleaseInfo.LatestApi`.
  - `Same_or_older_is_up_to_date`: tag `v0.4.0` and `v0.3.9` → `UpToDate`.
  - `Foreign_url_fails`: `html_url` `https://evil.example/releases/...` and `https://github.com/someoneelse/x/releases/...` → `Failed`.
  - `Oversized_body_fails`: 2 MB body → `Failed` (read stops at 1 MB).
  - `Malformed_or_missing_fields_fail`: not JSON; missing `tag_name`; `tag_name` `"latest"` → `Failed`.
  - `Http_error_and_timeout_fail`: 404 → `Failed`; handler that delays past a 50 ms timeout → `Failed`, no exception escapes.
  - `DataPathsTests.Settings_without_update_check_load_as_unasked`: file `{"AdvancedMode":true,"AdvancedIntroShown":true,"Animations":"On"}` → `UpdateCheck == Unasked`, `AdvancedMode == true`.
  - `Update_check_choice_roundtrips`: save `On`, load → `On`.
- [ ] **Step 2:** `dotnet test --project tests/ApexRig.Core.Tests --filter-class "*UpdateCheckerTests"` → FAIL (compile).
- [ ] **Step 3:** Implement. Read the body via a stream with a 1 MB limit; parse with `JsonDocument`; compare with `ReleaseVersion`.
- [ ] **Step 4:** Same command plus `--filter-class "*DataPathsTests"` → PASS.
- [ ] **Step 5:** Commit `feat(core): opt-in GitHub update check`.

---

### Task 6: Update prompt UI (gated)

**Files:**
- Create: `src/ApexRig.App/Services/UpdateService.cs`
- Modify: `DashboardViewModel.cs` + `DashboardPage.xaml` (prompt + "new version" InfoBars), `SettingsViewModel.cs` + `SettingsPage.xaml` (toggle), `Hosting.cs` (register), `App.xaml.cs` (start the check after the first refresh)
- Test: `tests/ApexRig.App.Tests/Services/UpdateServiceTests.cs`

**Interfaces:**
- Consumes: Task 5 `IUpdateChecker`, `UpdateCheckChoice`, `ReleaseInfo.UpdateCheckEnabled`; Task 2 `AppInfo.Version`.
- Produces: `public sealed partial class UpdateService(SettingsStore settings, IUpdateChecker checker, bool enabled, ReleaseVersion current, Action<Uri> openBrowser) : ObservableObject` with `bool ShowPrompt` (enabled && Unasked), `bool ShowSettingsToggle` (= enabled), `string? NewVersionText`, commands `TurnOnCommand`, `DeclineCommand`, `ViewReleaseCommand`, `DismissCommand`, and `Task CheckOnStartupAsync(CancellationToken)` (only when enabled && On; `Failed` is silent). Dashboard and Settings bind to the same singleton. `openBrowser` only ever receives a `Newer.Page` (already host-checked).

- [ ] **Step 1: Failing tests** (counting fake checker):
  - `Gated_off_never_checks_or_prompts`: enabled=false, setting `On` → `ShowPrompt` false, `ShowSettingsToggle` false, `CheckOnStartupAsync` makes 0 calls.
  - `Prompt_shows_once_when_unasked`: enabled, Unasked → `ShowPrompt`; `DeclineCommand` → setting `Off`, prompt hidden; `TurnOnCommand` (fresh) → `On`.
  - `Startup_check_runs_only_when_on`: Off → 0 calls; On → 1 call.
  - `Newer_version_offers_release_page`: checker returns `Newer(0.5.0, url)` → `NewVersionText == "ApexRig-Control 0.5.0 is available."`; `ViewReleaseCommand` calls `openBrowser(url)`; `DismissCommand` clears the text.
  - `Failed_check_is_silent`: `Failed` → `NewVersionText` null, no exception.
- [ ] **Step 2:** `dotnet test --project tests/ApexRig.App.Tests --filter-class "*UpdateServiceTests"` → FAIL (compile).
- [ ] **Step 3:** Implement; Hosting registers `GitHubUpdateChecker(new HttpClientHandler())` and `UpdateService(…, ReleaseInfo.UpdateCheckEnabled, ReleaseVersion of AppInfo.Version, uri => Process.Start(new ProcessStartInfo(uri.ToString()) { UseShellExecute = true }))`. Prompt text: "Check GitHub for new versions when ApexRig starts?" with buttons "Turn on" / "No thanks".
- [ ] **Step 4:** Same command → PASS; full `dotnet test --project tests/ApexRig.App.Tests` → 0 failed.
- [ ] **Step 5:** Commit `feat(app): opt-in update prompt (hidden while repo is private)`.

---

### Task 7: GitHub Actions and end-to-end release

**Files:**
- Create: `.github/workflows/ci.yml`, `.github/workflows/release.yml`

- `ci.yml`: `on: pull_request, push: branches [main]`; `permissions: contents: read`; job on `windows-latest`: `actions/checkout@v4`, `actions/setup-dotnet@v4` with `global-json-file: global.json`, `actions/cache@v4` on `~/.nuget/packages` keyed by `Directory.Packages.props` hash, `dotnet build ApexRig.sln -c Release`, `dotnet test` the three unit projects `-c Release --no-build`.
- `release.yml`: `on: push: tags ['v*']`; `permissions: contents: write`; same setup; `choco install innosetup --version 6.4.3 -y`; step computes `$ver = $env:GITHUB_REF_NAME.TrimStart('v')` and validates with the Task 1 regex (fails otherwise); `pwsh tools/Build-Release.ps1 -Version $ver -OutDir artifacts`; `gh release create $env:GITHUB_REF_NAME artifacts/* --draft --generate-notes --title "ApexRig-Control $ver"` plus `--prerelease` when `$ver` contains `-`; `GH_TOKEN: ${{ github.token }}`.

- [ ] **Step 1:** Write both workflows; commit `ci: build/test on push, draft release on tag`; `git push origin main`.
- [ ] **Step 2:** `gh run watch` on the CI run → Expected: success.
- [ ] **Step 3:** `git tag v0.4.0 && git push origin v0.4.0`; `gh run watch` on the release run → success; `gh release view v0.4.0 --json isDraft,assets` → `isDraft: true`, three assets. Download `SHA256SUMS.txt` and the zip and verify the hash.
- [ ] **Step 4: Manual (owner, VM):** install the setup exe → app starts, data in `%ProgramData%\ApexRig-Control`; run setup again (upgrade) with the app open → it closes and upgrades, data kept; uninstall → the "doesn't undo your tweaks" warning appears; answer **Yes** (default) to "Keep your change history and settings?" → `%ProgramData%\ApexRig-Control` remains; reinstall and uninstall answering **No** → that folder is deleted; portable zip in a fresh folder → `ApexRig-Data\` appears beside the exe.

---

### Task 8: Final verification

- [ ] **Step 1:** `dotnet build ApexRig.sln -c Release` → 0 warnings.
- [ ] **Step 2:** `dotnet test --solution ApexRig.sln` → 0 failed.
- [ ] **Step 3:** Latest CI run on `main` green (`gh run list --limit 3`).
- [ ] **Step 4:** README: add "Download" (Releases page, portable vs installer, checksum verification command `Get-FileHash`) and "Building a release" (`tools/Build-Release.ps1`). Commit `docs: download and release instructions`; push; CI green.
