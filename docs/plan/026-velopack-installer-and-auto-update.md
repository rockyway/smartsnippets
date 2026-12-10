# 026 — Signed Velopack installer and automatic updates (re-release of 0.1.0)

**Date:** 2026-12-10
**Status:** In progress (implementation started 2026-12-10)
**Size:** L
**Area:** `src/SmartSnippets.Uno` (Program, Services, Settings page, tray), `src/SmartSnippets.Core/Settings`, `src/SmartSnippets.Presentation` (Settings VM), `scripts/`, `.github/`, `docs/`
**Requirement brief confirmed:** 2026-12-10 (G1)

---

## 1. Goal

Users install Smart Snippets with one signed `Setup.exe` (per user, no admin prompt, Start menu entry, uninstall entry) and the installed app keeps itself current from GitHub Releases without surprising anyone. The portable signed zip stays. Everything ships as **0.1.0**, replacing the release published on 2026-12-10, because nobody has installed that build yet.

## 2. Requirement (as confirmed at G1)

- **Problem:** 0.1.0 is a zip. No Start menu entry, no uninstaller, no updater; upgrading is a manual extract into `%LOCALAPPDATA%\Programs`.
- **In scope:** signed `SmartSnippets.exe` and `Setup.exe` (PMT Labs LLC, Azure Trusted Signing); Velopack package with stable install path; `VelopackApp` startup hook; background update service (check at startup and every 6 h, silent download); apply on the user's terms (tray notice and Settings control "Update ready, restart to apply", also applied at next normal exit); Settings toggle "Check for updates automatically", default on; `scripts/release-signed.ps1`; signed zip kept; docs updated.
- **Out of scope:** MSIX/Store, WiX `.msi`; macOS/mobile; channels other than stable, prereleases, staged rollout; signing in GitHub Actions (CI keeps running tests); data folder or database changes.
- **Users and surfaces:** new users run `Setup.exe`; zip users keep working (side by side, start-at-login normalized to the installed path on first launch). Surfaces: Settings page, tray menu and notice, `Program.cs`, startup registration, release script, docs.
- **Behaviour:** install → launch → background check finds update → silent download → tray "Update ready" → user restarts (or exits normally) → new version, same data. Never restarts or applies while the popup is open, the editor is dirty, or an insertion runs. Offline, GitHub error or bad download: silent, retried later, logged without content. Zip-run copy (not installed): update UI hidden. Uninstall removes app and start-at-login entry, keeps `%LOCALAPPDATA%\SmartSnippets`.
- **Constraints and assumptions:**
  1. Native AOT risk: the Velopack .NET library may not pass the zero-warning, no-reflection gate. Task 0 is a spike. Fallback: drive Velopack's `Update.exe` from the app.
  2. Pack ID `PMTLabs.SmartSnippets`, installs to `%LOCALAPPDATA%\PMTLabs.SmartSnippets\current\`.
  3. Check at startup plus every 6 h, unauthenticated GitHub requests.
  4. First network use in a local-first app: Settings and docs must say so; request carries no snippet data or identifiers.
  5. Memory stays flat: no long-lived HTTP client or update objects between checks.
  6. Signed zip and `.sha256` stay as release assets.
  7. Sign only what nobody else signs (`SmartSnippets.exe`, `e_sqlite3.dll`, and the installer's own executables via `vpk`) to spare the Trusted Signing budget.
  8. Version comes from the tag.
- **Acceptance criteria:**
  1. AC1 — `Setup.exe` and `SmartSnippets.exe` have a valid, timestamped PMT Labs LLC signature.
  2. AC2 — Setup installs per user without an admin prompt, adds a Start menu entry and an Apps & Features entry, and launches the app.
  3. AC3 — The AOT publish gate passes with zero warnings and no suppressions with Velopack included (or the fallback in place).
  4. AC4 — Install, then a throwaway `0.1.1` package from a local folder: the app finds it, downloads it, shows "Update ready", and after restart reports 0.1.1 with data intact.
  5. AC5 — No update is applied or restarted while the popup is open, the editor is dirty or an insertion is running.
  6. AC6 — With the toggle off, or offline, the app sends no update requests or fails quietly, and keeps working.
  7. AC7 — A zip-run copy shows no update controls and behaves as 0.1.0 did.
  8. AC8 — Start at login works after install and after an update.
  9. AC9 — Uninstall removes the app and the start-at-login entry and keeps the data folder.
  10. AC10 — Resident memory 10 minutes after launch is within noise of the 0.1.0 zip build (existing measurement build).
  11. AC11 — `scripts/release-signed.ps1` produces the release from a tag in one run and works while `publish/` is locked by a running app.
  12. AC12 — Docs no longer say the executable is unsigned.
- **Decisions made:** installer plus automatic background updates; local signing and publish script; keep zip; release as 0.1.0 by replacing the existing release.

## 3. Current state (as-built)

- `src/SmartSnippets.Uno/Program.cs:27-62` — `Main` calls `InitializeComWrappers`, parses `--background`, runs `WaitForPreviousInstance` (`:35`, defined `:73`), registers the `AppInstance` key, redirects a second instance, then `Application.Start`. `VelopackApp.Run()` has to run before all of this, since Velopack's install/uninstall/update hooks launch the exe with `--veloapp-*` arguments and expect a fast exit.
- `src/SmartSnippets.Uno/SmartSnippets.Uno.csproj:25-37` — `WindowsAppSDKSelfContained`, `PublishAot`, `PublishTrimmed`, `IsAotCompatible`, trim and AOT analyzers on, `PublishSingleFile=false`. `:62-65` — the only `PackageReference`s (central versions in `Directory.Packages.props`, locked restore).
- `src/SmartSnippets.Uno/Platforms/Windows/DailyNative/StartupRegistration.cs:9-24` — per-user `Run` value `SmartSnippets`, command `"<exe>" --background`, path from `Environment.ProcessPath`. `WindowsDesktopServices.cs:28-30` runs `StartupMigrationCoordinator.Start` at launch to normalize a recognized existing value to the current path. Unknown or malformed values are not replaced (README rule). A Velopack path of `...\current\SmartSnippets.exe` is stable across updates, so this keeps working; AC8 verifies it.
- `src/SmartSnippets.Uno/UnoAppHost.cs:256` — `ExitAsync(Func<bool>? commit)` is the single exit path (tray Exit, popup, main window all post to it, `:92,100,109`); `CanPresentPopup` (`:27`) reflects exiting state. The editor guard is `IGuardedPage.CanLeaveAsync` (`SnippetsPageViewModel.GuardAsync`).
- `src/SmartSnippets.Uno/HostBoundary.cs` — `CreateIdleMemoryTrimmer(Func<bool> idle)` already receives an "app is safe/idle" predicate. The same predicate is the right admission test for applying an update (reuse, don't invent a second notion of idle).
- `ITray.Notify(title, message)` exists (`tests/.../HostFixture.cs:74` fake; real tray in `Platforms/Windows`). Notices already used at `UnoAppHost.cs:163`.
- `src/SmartSnippets.Core/Settings/` — `AppSettings.cs`, `SettingsKeys.cs`, `ISettingsStore.cs`: where a new boolean setting is added. `SettingsViewModel.cs:210-225` shows the existing toggle pattern (`StartAtLogin`) including revert-on-failure.
- `.github/workflows/release.yml` — tag `v*` runs tests, `publish-uno-aot.ps1`, packages the zip and creates the release with `--generate-notes`. It failed on 2026-12-10 on a timing-budget test; the 0.1.0 release was created by hand with a locally signed zip.
- `scripts/publish-uno-aot.ps1:90-112` — `$stage` stays `artifact_check` for everything after the gate, and the final `Copy-Item` into `publish/` fails while a copy of the app is running from that folder (observed 2026-12-10). Output of a passing build remains in `src/SmartSnippets.Uno/bin/publish-native/<token>/`.
- Signing inputs live outside the repo: `D:\sources\work\rephlo\rephlo-desktop\signing\.env` (service principal) and `metadata.json` (endpoint, account `pmtlabs`, profile `PMTLabs-PublicTrust`). Working recipe from 2026-12-10: `signtool sign /fd SHA256 /tr http://timestamp.acs.microsoft.com /td SHA256 /dlib <vpk>\vendor\signing\Azure.CodeSigning.Dlib.dll /dmdf metadata.json <exe>`. Velopack's `vpk pack --azureTrustedSignFile` uses the same service. Both `vpk` (global tool) and the signtool 10.0.26100 exist on this machine.
- Network use today: none. `grep` for `HttpClient` in `src` is part of Task 0.

## 4. Design

### 4.1 Approach

Add the Velopack package to the Uno head and call `VelopackApp.Build().Run()` as the first statement of `Main`. A new `Services/UpdateService` (Uno head, Windows only) owns checking, downloading and the apply step. It sits behind an `IUpdateService` interface in Presentation so the Settings VM and tests never touch the library. Its state (`Unsupported` for non-installed copies, `Idle`, `Checking`, `Downloaded(version)`, `Failed`) feeds a Settings section and a tray notice.

Apply rule: an update is applied only when the idle predicate that already gates memory trimming says safe, and the user has chosen "Restart to update" or the app is exiting normally (`ExitAsync` path calls `ApplyUpdatesAndExit` instead of plain exit when a download is pending). The 6-hour timer and the startup check are skipped while the setting is off. Each check creates the manager, asks the GitHub source, downloads if newer, and drops every object, keeping memory flat (AC10).

`scripts/release-signed.ps1` replaces the by-hand sequence used on 2026-12-10: gate build, copy output from the build folder (not `publish/`), sign the exe, `vpk pack` with the Trusted Signing flag, build the zip and hash, and upload with `gh release create`.

### 4.2 Alternatives considered

| Option | Pros | Cons | Verdict |
|---|---|---|---|
| A — Velopack library in-app plus `vpk pack` | One tool for installer, updates, uninstall, delta; already used in rephlo-desktop with the same signing | Library may not be AOT-clean (spike); new network code | **Chosen**, gated by Task 0 |
| B — Velopack installer, updates via `Update.exe` CLI from the app | Keeps third-party code out of the AOT binary | Process spawn and output parsing; weaker state feedback | **Fallback** if Task 0 fails |
| C — Installer only, no updater | Least risk | User chose automatic updates | Rejected |
| D — MSIX | Store route, clean uninstall | Packaging changes, certificate route, full-trust and tray behaviour to re-verify | Rejected (out of scope) |
| E — WiX `.msi` | Familiar | Most work; no updater | Rejected |

### 4.3 Data / config model

- New setting `UpdateCheckEnabled` (bool, default `true`) in `SettingsKeys`/`AppSettings`, stored with the other settings. Absent value reads as `true`, so existing profiles need no migration.
- No database change. Data folder unchanged.
- Update source: the public `https://github.com/rockyway/smartsnippets` releases, stable only.

### 4.4 Sequence diagram of the new hot path

```
Process start (installed copy)
  → Program.Main
    → VelopackApp.Build().Run()        # first line; handles --veloapp-install/-updated/-uninstall, then exits fast
    → existing: COM wrappers, args, WaitForPreviousInstance, AppInstance, Application.Start
  → UnoAppHost.StartAsync
    → UpdateService.Start(settings)
      ├─ not installed (zip/dev) → state Unsupported → Settings section hidden
      └─ installed
         ├─ UpdateCheckEnabled=false → state Idle, no timer, no request
         └─ true → check now, then every 6 h
              → source.GetUpdates → (none) → drop objects
              → newer → silent download → state Downloaded(v) → ITray.Notify("Update ready") + Settings button
User "Restart to update"  OR  ExitAsync with Downloaded pending
  → idle predicate (popup closed, editor clean, no insertion)?
      ├─ yes → ApplyUpdatesAndRestart / ApplyUpdatesAndExit → Update.exe swaps current\ → new exe (restarted only after "Restart to update")
      └─ no  → keep Downloaded, retry on next safe moment, user can still pick later
Parallel paths checked: other exit routes (tray Exit, popup, main window) all reach UnoAppHost.ExitAsync (:92,:100,:109); admin restart (AdministratorRestart.cs) is a separate relaunch and must not apply updates; the measurement build must not run the updater or its startup hook (the package is still linked).
```

### 4.5 Surface list

| Surface | Change |
|---|---|
| `Program.cs` | `VelopackApp.Build().Run()` first |
| `Services/UpdateService.cs` (new), `IUpdateService` (Presentation) | check, download, state, apply |
| `UnoAppHost.cs` | start service; exit path applies pending update |
| `SettingsPage` + `SettingsViewModel` | toggle, status line, "Restart to update", network disclosure text |
| Tray | "Update ready" notice |
| Core settings | `UpdateCheckEnabled` key |
| `scripts/release-signed.ps1` (new), `release.yml` | local publish; CI release job no longer the publisher (see Task 9) |
| Docs | install guide, README, release runbook, Settings hint text |

## 5. Impact and risk

1. **AOT/trim gate** — the library may add IL warnings. Task 0 decides before any other work; warnings are never suppressed.
2. **Hooks timing** — Velopack hooks must run and exit before the single-instance logic, or install/update will hang or misdirect to a running instance.
3. **Surprise restarts** — apply only through the idle predicate or an explicit user action; covered by unit tests with fakes (AC5).
4. **Privacy** — new outbound request to GitHub; disclosed in Settings text and docs; no content or identifiers in the request or logs.
5. **Zip + installed side by side** — two copies can both register start-at-login. Normalization keeps one entry; docs tell zip users to delete the old folder. Both copies share the data folder and one instance key, as today.
6. **Memory** — periodic checks must not hold objects between runs (AC10 measures it).
7. **Rollback** — the old signed zip asset remains; uninstalling removes only the installed app and its Run value.
8. **Re-release hazard** — deleting and re-creating the `v0.1.0` tag invalidates any copy of the earlier zip (hash and commit change). Accepted by the user because nobody has installed it. The destructive steps are Task 11 and need a fresh go-ahead.
9. **Signing budget** — signing is metered; about five files per release are signed (the app, `e_sqlite3.dll`, `Setup.exe` and the installer's helper executables), and test builds use `-NoSign`.

## 6. Tasks

0. **AOT spike** (branch `feature/026-velopack`). Add Velopack to `Directory.Packages.props` and the Uno head; call `VelopackApp.Build().Run()` in `Main`; run `scripts/publish-uno-aot.ps1`. Verify: zero warnings, gate `BUILD_CHECKS_ONLY`, no suppressions. If it fails: switch to fallback B and record the finding here. Also grep `src` for `HttpClient` to confirm no existing network code. *Dies if:* the gate rejects, or a new warning appears.
1. **Setting.** Add `UpdateCheckEnabled` (default true) in `SettingsKeys`, `AppSettings` and the store round trip. Verify: Core test for default and persistence.
2. **`IUpdateService` + state machine** in Presentation: `Unsupported/Idle/Checking/Downloaded/Failed`, pure logic, injected timer and source. Verify: Presentation tests for transitions, toggle off, offline, repeated checks, "apply refused while busy".
3. **`UpdateService` (Uno head).** Wraps Velopack (or `Update.exe` per Task 0), creates and drops the manager per check, 6-hour timer, GitHub source. Verify: Uno test with a fake source; AOT gate still clean.
4. **Apply rules.** Wire the idle predicate and `ExitAsync` so a pending update is applied on exit or on "Restart to update", and never while the popup is open, the editor is dirty or an insertion runs. Verify: Uno tests for each blocker (AC5); admin restart path does not apply updates.
5. **UI.** Settings section (toggle, status, button, network disclosure, hidden when `Unsupported`); tray notice. Verify: source-guard tests plus the `Wiring/Actions.txt` inventory update for new handlers; headless fakes updated (AC7 hidden state).
6. **Start-at-login.** Verify the existing migration accepts the installed path and keeps working after an update. Verify: Uno test on the migration with a `current\` path; manual AC8.
7. **`scripts/release-signed.ps1`.** Build and gate; take output from the build folder; sign `SmartSnippets.exe` with the rephlo-desktop signing inputs (read from the signing folder, values never printed); `vpk pack` with Trusted Signing for `Setup.exe`; build the zip and `.sha256` (written next to the zip, not the working directory); `-NoSign` for test builds; `-Local <folder>` to produce a package for the update test without publishing. Verify: dry run with `-NoSign -Local`, then a signed run; `Get-AuthenticodeSignature` is `Valid` for both files (AC1, AC11, also with `publish/` locked).
8. **End-to-end update test (local).** Build `0.1.0` and a throwaway `0.1.1` into local folders, install 0.1.0, point the updater at the folder, and watch it download and apply (AC4, AC5, AC9). Run in a screen slot from pc-manager on the bottom-left monitor, in an isolated profile, leaving no processes behind. The user's real `%LOCALAPPDATA%\SmartSnippets` is not touched.
9. **CI.** `release.yml` stays as the green-main test gate but no longer creates the release (the signed release is published by the local script); fix or isolate the timing-budget step that failed on 2026-12-10. Verify: a CI run on the PR branch's merge to develop.
10. **Docs.** Install guide, README (drop the "unsigned" and SmartScreen text, add installer and update behaviour and the network disclosure), release notes rewritten for 0.1.0 (written with the natural-writing skill). Verify: AC12 grep for "unsigned".
11. **Re-release 0.1.0** (needs a fresh go-ahead before the destructive steps). PR to develop, develop to main with green CI; delete the GitHub release and the `v0.1.0` tag locally and on the remote; re-tag `v0.1.0` on the new main commit; run `scripts/release-signed.ps1` to publish installer, zip, hash and notes. Verify: downloaded `Setup.exe` and zip hashes match, signatures valid, a clean-profile install works.
12. **Wiring audit.** Grep every route that reaches exit (`ExitAsync` callers), startup registration reads and `HttpClient` use; confirm each is covered by a test or the manual run in Task 8; confirm the measurement build does not run the updater.

## 7. Test strategy

- **Unit:** Core setting default/round trip; Presentation state machine (transitions, toggle, offline, busy refusal); startup migration with a `current\` path.
- **Uno headless:** update service with a fake source; exit path applies only when safe; Settings wiring; admin restart never applies; `Actions.txt` inventory.
- **Gates:** strict AOT publish, zero warnings; the existing full suites once before merging.
- **Manual runbook** (Task 8): install 0.1.0 → update to 0.1.1 from a local folder → restart → data intact → uninstall keeps the data folder → start at login after update.
- **Memory:** existing measurement build, 10 minutes idle, compared with the 0.1.0 zip build (AC10).

## 8. Open questions

None. Task 0 resolves whether the library or the `Update.exe` fallback is used.

## 9. Approval log

| Date | Event |
|---|---|
| 2026-12-10 | Draft written after G1 |
| 2026-12-10 | Approved by the user |

## 10. Implementation notes (2026-12-10)

- **Task 0 result:** Velopack 1.2.161 passes the strict AOT gate with the library included (`BUILD_CHECKS_ONLY`, 0 warnings, no suppressions) and `VelopackApp.Build().Run()` works in the AOT binary (the `--veloapp-install` and `--veloapp-updated` hooks ran and exited in about 100 ms). Cost: `SmartSnippets.exe` grew from 11.5 MB to 16.0 MB. The fallback (driving `Update.exe`) was not needed.
- **`vpk` version:** the globally installed `vpk` was 0.0.1053, far behind the library. A repo-local tool manifest (`dotnet-tools.json`) now pins `vpk` 1.2.161; `vpk` signs only unsigned binaries, so the exe signed beforehand is not signed twice.
- **Apply rule as built:** an update is handed to the installer only inside `UnoAppHost.ExitAsync`, after every guard (clipboard recovery, dirty main editor, dirty popup editor) has passed. "Restart to update" is an ordinary guarded exit with a restart flag, so no separate "is it safe" predicate was needed. Administrator restart sets a flag that skips the hand-over.
- **Publish script:** `publish-uno-aot.ps1` gained `-NoDestination` (keeps the validated output in `bin/publish-native/<token>`) and a truthful `publish_copy` stage; before that, a lock on `publish/` was reported as `artifact_check`.
- **Task 8 deviation:** the installed app uses the real `%LOCALAPPDATA%\SmartSnippets` profile and only the measurement build can be isolated, so no live run of the installed app was done (no screen grant, only the primary monitor attached). Instead the package mechanics were verified without launching the app: `Setup.exe --silent --installto <temp>` installed 0.1.0 (hook ran, Start menu entry and uninstall key written, no app process started), `Update.exe apply --norestart` moved `current\` to 0.1.1 and ran the updated hook, and `Update.exe uninstall` removed everything. The in-app check and download against GitHub, the tray notice and Restart to update in a running installed copy remain unverified live (AC4 partly, AC8 manual).
- **Not built, by decision:** no `--msi` (vpk 1.2.161 can build a machine-wide MSI bootstrap; left for a later release).
