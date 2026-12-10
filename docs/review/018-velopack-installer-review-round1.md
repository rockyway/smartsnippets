# 026 Velopack installer and auto-update: code review round 1

Reviewer: agy (Neon, Google AI Ultra), 2026-12-10, `git diff develop...HEAD` at `8451991`. Verdict: **not ready to merge** (10 blockers). Every blocker was checked against the code and fixed in place; one finding was changed rather than taken literally (see Blocker 8).

## Resolution

| # | Class | Finding | Resolution |
|---|---|---|---|
| 1 | D | `VelopackApp.Run()` auto-applies a downloaded update at startup, before the single-instance and `--after-pid` checks | `SetAutoApplyOnStartup(false)`; updates are applied only from `UnoAppHost.ExitAsync`. Docs now say an unapplied update is re-found on the next start and applied at the next exit |
| 2 | D | An exception from `ScheduleApplyOnExit` aborts shutdown after `CloseAdmission()` | Own try/catch with `AppLog.Error("update_apply_failed")`; `CancelExit` also resets `_restartForUpdate`. Test: installer that cannot be launched still exits |
| 3 | D | Uninstall leaves the Start at login Run value | `OnBeforeUninstallFastCallback` calls `InstallerHooks.RemoveStartupEntry`, which removes the value only when it points at the running exe. Test with another copy's and this copy's path |
| 4 | D | `HttpClient` timeout (`TaskCanceledException`, token not cancelled) ended the loop and left "Checking" | `catch ... when (token.IsCancellationRequested)` in both places; test with a `TaskCanceledException` from the engine |
| 5 | D | Toggle or Dispose during an in-flight check: late `Failed`, overlapping loops, late `_pending` write | Loops chain on the previous loop task (one check at a time); failures after cancel or dispose are dropped; engine checks the token after the feed call and the download and clears `_pending` when nothing is newer. Two tests |
| 6 | A | Dispatcher marshalling applied to other host callbacks but not to update state | `UpdateCoordinator` takes a `post` callback; the host passes its dispatcher guarded by `!_disposed`. Flow tests drain the dispatcher |
| 7 | D | `release-signed.ps1`: unchecked git/gh results, gh outside the repo, no origin/main ancestry check, restore after dlib check | Exit codes checked; checks that can fail run before any signing; `merge-base --is-ancestor origin/main`; remote tag check; `gh` under `Push-Location`; `dotnet tool restore` first |
| 8 | D | Update toggle has no visible label | The section heading now reads "Check for updates automatically", the same pattern as "Start at login". A `Header` on the switch was tried first and rejected by the action inventory test |
| 9 | B | `VelopackEngine_ReportsNotInstalled...` passed only because the manager threw | Replaced: explicit `TestVelopackLocator`, an installed manager reports true, a derived manager reports false, a throwing factory reports false |
| 10 | B | Tray notice never asserted | `TestTray` records notices; the test requires exactly one "Update ready" containing the version, also after further ticks |
| 11 | A | Measurement build still ran the Velopack hook | `#if !SMARTSNIPPETS_MEASURE` around the hook; the package stays linked, so the plan wording was corrected from "link" to "run" |
| 12 | D | Script: credentials left in the environment, ambient `AZURE_*` masking, relative `-OutputDirectory`, `-Path`, late notes check | Variables cleared first and after signing; `GetUnresolvedProviderPathFromPSPath`; `-LiteralPath`; notes validated up front. `assets.win.json` is still uploaded (Velopack's build manifest; harmless, and `releases.win.json` is the feed) |
| 13 | A | Negative zip checks lost when packaging moved out of the workflow; dead `prerelease` output | Negative checks (App.exe/App.dll/SmartSnippets.dll, pdb, build-checks.json) restored in the script; dead output removed |
| 14 | D | Engine: stale `_pending`, visibility, restart arguments | `_pending` volatile and cleared; `--background` is not forwarded on purpose (a restart the user asked for should open the window) and the plan text now says so |
| 15 | D | Update controls flash on a zip copy; loop never ends after a download | State is decided in the constructor; the loop returns once an update is downloaded |
| B list | B | Weaker oracles in the new tests | Added: delay spans, state sequence, loop ends, timeout, overlap, dispose, toggle back on, UpdatesSupported flips, StatusText change, cancelled admin restart then normal exit, `"true"` value persisted. Others judged adequate |
| C 1-10 | C | Claims the code did not support | Signing wording and count (app + SQLite signed by us, `vpk` signs the rest), second-launch behaviour, uninstall, Velopack log location, measurement wording, restart arguments, script guards (now true), toggle label, prerelease versions accepted by the script, comments in the engine and coordinator |

Verification after the fixes: Core 473, Presentation 669, Uno 190 tests pass; scripts unit tests pass; release dry run (`-NoSign`) builds the AOT gate, zip and installer; silent install, `Update.exe apply` to 0.1.1 and uninstall repeat cleanly without launching the app.

## Reviewer report (verbatim)

# Code Review — Branch `feature/026-velopack` (`develop...HEAD`, 34 files)

**Target:** `D:\sources\demo\smartsnippets`, branch `feature/026-velopack`, commits `cbcf82c` and `8451991` (`git diff develop...HEAD`).
**Plan:** `docs/plan/026-velopack-installer-and-auto-update.md` (sections 2, 4, 6, 10).
**Verification method:** Read-only code inspection, `git diff`, Authenticode inspection of `publish/`, and decompilation of the exact pinned `Velopack` 1.2.161 and `vpk` 1.2.161 assemblies in the local NuGet cache. No tests were run and no repo files were modified.

**Finding Classification Legend** (exactly one letter per finding):
- **A** = A class of fix was applied at some sites but missed others (named).
- **B** = A test oracle identifies its subject by too few fields (cheapest passing wrong implementation shown).
- **C** = A comment, document, or commit claim is unsupported by the code (quoted).
- **D** = A genuine new code defect.

---

## Summary of Required Review Areas (1–7)

1. **Exit routes, `UnoAppHost.ExitAsync`, admin relaunch, cancelled exit, dirty editor:**
   - All normal UI exit routes (tray Exit `UnoAppHost.cs:128`, Settings `RestartToUpdate` `UnoAppHost.cs:63`, Settings/Popup/Tray `RestartAsAdministrator` `UnoAppHost.cs:48-60` & `WindowsHostBoundary.cs:133`, measurement `"exit"` `MeasurementHost.cs:49`) reach `UnoAppHost.ExitAsync`. Startup failure (`UnoAppHost.cs:146-148`) exits via `Dispose(); boundary.Exit()` before updates start. `MainWindow.OnClosing` (`MainWindow.xaml.cs:258-268`) hides to tray; `App` uses `DispatcherShutdownMode.OnExplicitShutdown` (`App.xaml.cs:10`).
   - **Critical gaps found:**
     - `VelopackApp.Build().Run()` (`Program.cs:29`) leaves `_autoApply = true` and runs **before** `WaitForPreviousInstance()` (`Program.cs:36`) and `AppInstance.FindOrRegisterForKey` (`Program.cs:37`). Consequently, both an **administrator relaunch child** (`--after-pid`) and a **second-instance launch** immediately invoke `Update.exe apply` against `current\` while the original instance is still running (even with a dirty editor, open popup, or active insertion), bypassing every guard in `UnoAppHost.ExitAsync` and `_adminRestart` (**Blocker 1**).
     - An exception thrown by `_updates.ScheduleApplyOnExit` (`UnoAppHost.cs:310`) occurs **after** irreversible `Gate.CloseAdmission()` (`UnoAppHost.cs:308`) and `_popupHost?.Commit()` (`UnoAppHost.cs:309`), jumping to `CancelExit()` — aborting shutdown and stranding the app in a permanently broken closed-admission state (**Blocker 2**).
     - Uninstall never removes the custom HKCU `Run\SmartSnippets` startup registration because `Program.cs:29` registers no `OnBeforeUninstallFastCallback` (**Blocker 3**).
2. **`UpdateCoordinator` races & threading:**
   - Non-loop `OperationCanceledException` (specifically `HttpClient` timeouts raising `TaskCanceledException` with `token.IsCancellationRequested == false`) silently exits `RunAsync` forever and strands `State` at `UpdateState.Checking` (**Blocker 4**).
   - Toggling `Enabled` or calling `Dispose()` while `CheckForUpdatesAsync()` (which takes no `CancellationToken`) is in-flight can: (a) log failure and raise `StateChanged(Failed)` after disable or after `Dispose()`; (b) launch two overlapping check loops on `StopLoop()` → `BeginLoop()` that race on `State`, `PendingVersion`, `VelopackUpdateEngine._pending`, and `.velopack_lock` (**Blocker 5**).
   - `UpdateCoordinator`, `UnoAppHost.OnUpdateStateChanged`, and `SettingsViewModel.OnUpdateStateChanged` perform no UI-thread dispatcher marshaling, unlike other host event handlers and `PopupViewModel` (**Blocker 6**).
3. **`VelopackUpdateEngine`:**
   - `_pending` is never cleared on subsequent checks or cancellation and lacks synchronization (**Blocker 5**, **Improvement 14**).
   - `WaitExitThenApplyUpdates` spawns `Update.exe` with `silent: true`, 60-second exit wait, no `restartArgs` (drops `--background`), and uncaught exceptions (`FileNotFoundException` / `Win32Exception`) that break `ExitAsync` (**Blocker 2**, **Improvement 14**).
   - `HttpClientFileDownloader` disposes each `HttpClient` per request, so `VelopackUpdateEngine` holds only `_pending` between checks, **but** `VelopackApp.Build().Run()` statically caches `WindowsVelopackLocator` + `FileVelopackLogger` (writing `%LOCALAPPDATA%\velopack\*.log`), and `UpdateCoordinator.RunAsync` keeps its 6-hour timer loop running forever after `Downloaded` (**Improvement 15**, **C-4**, **C-10**).
   - `IsInstalled` (`VelopackUpdateEngine.cs:22-29`) allocates a fresh `GithubSource` + `UpdateManager` just to read `VelopackLocator.Current.CurrentlyInstalledVersion != null`, and silently catches `InvalidOperationException` when `VelopackLocator.Current` is unset — which is the sole reason `VelopackEngine_ReportsNotInstalledForANonInstalledCopy` passes (**Blocker 9**, **Improvement 14**).
4. **`scripts/release-signed.ps1`:**
   - Credentials are passed to `signtool`/`vpk` via `AZURE_*` env vars (not command-line args, so they do not appear in process command lines), **but** they are never cleared in a `finally` block (leaking into `dotnet tool restore`, `gh release create`, and the caller's shell), and ambient `AZURE_*` vars mask missing `.env` entries (**Improvement 12**).
   - Multiple unchecked native failures under `$PSNativeCommandUseErrorActionPreference = $false`, missing `Push-Location $repository` on `gh` calls, missing `origin/main` ancestry check, and `dotnet tool restore` ordered after the `$dlib` check (**Blocker 7**).
   - Relative `-OutputDirectory` uses `[IO.Path]::GetFullPath` (resolves against OS CWD instead of PowerShell `$PWD`), and several cmdlets use positional `-Path` instead of `-LiteralPath` (**Improvement 12**). Zip/sha256 filename and layout are otherwise next to the zip with UTF-8 no-BOM LF, except dropped negative zip checks (**Improvement 13**).
   - **Does `vpk` really sign only unsigned files?** Yes: decompiled `Velopack.Packaging.Windows.CodeSign.ShouldSign` skips files where `FileSignatureInfo.GetFromFileStream(fs).State == 1` (already trusted), so pre-signed `SmartSnippets.exe` and Microsoft-signed WinAppSDK DLLs are skipped. **However**, `publish/e_sqlite3.dll` is **`NotSigned`**, and `WindowsPackCommandRunner.PreprocessPackDir` adds two unsigned executables (`Squirrel.exe` and `Smart Snippets_ExecutionStub.exe`). Therefore `vpk pack --azureTrustedSignFile` signs **4 files** (`e_sqlite3.dll`, `Squirrel.exe`, `Smart Snippets_ExecutionStub.exe`, `Setup.exe`) in addition to the direct `signtool` call on `SmartSnippets.exe` — **5 signing calls total, not 2**, and `e_sqlite3.dll` remains unsigned in the portable zip (**C-1**).
5. **`.github/workflows/release.yml` gate change:**
   - Still enforces tag format, `origin/main` ancestry, Core tests, Uno tests, AOT validator negative tests, strict AOT publish, and version stamping, with narrowed `contents: read` permissions.
   - **Weakened / dropped:** `Category!=Budget` drops `SnippetPortingBudgetTests` from the tag gate without a separate step (relying on `ci.yml` on `main`); zip packaging validation (including the negative checks forbidding `SmartSnippets.App.exe`, `SmartSnippets.App.dll`, `SmartSnippets.dll`) was removed from CI and the negative checks were dropped when re-implemented in `scripts/release-signed.ps1:99`; the `release not found` check moved to `release-signed.ps1:47-48` dropped error verification; `prerelease` output at `release.yml:31,36` is now dead (**Blocker 7**, **Improvement 13**).
6. **Test oracles:** Every new test in all 5 modified/added test files is audited below; two are blockers (**Blocker 9**, **Blocker 10**) and several more have weak oracles (**Improvements B-1 through B-14**).
7. **Unsupported docs/comments/commit claims:** 10 concrete claims quoted verbatim and disproved from the code (**C-1 through C-10**).

**Project invariants check (`AGENTS.md`):**
- Layering (`Uno → Presentation → Core`): upheld.
- No reflection / compiled `x:Bind`: upheld in `SettingsPage.xaml` (function binding `ShownIf` returns `Visibility`).
- App logging (`AppLog.Error`/`AppLog.Info`): new calls log only exception type + HResult or boolean flags, never snippet content/paths/raw exceptions. Note that Velopack's built-in `FileVelopackLogger` writes its own log to `%LOCALAPPDATA%\velopack\` outside `%LOCALAPPDATA%\SmartSnippets` (**C-4**).

---

## Blockers (Must Fix Before Merge)

### Blocker 1 — `[D]` `src/SmartSnippets.Uno/Program.cs:29`
**Default `VelopackApp` auto-apply on startup runs before `--after-pid` and single-instance checks, breaking admin relaunch and AC5 guards.**

`Program.cs:29` calls `Velopack.VelopackApp.Build().Run();` with default `_autoApply = true` before `WaitForPreviousInstance()` (`Program.cs:36`) and `AppInstance.FindOrRegisterForKey(InstanceKey)` (`Program.cs:37`). In Velopack 1.2.161 (`VelopackApp.Run`), whenever `packages\` contains a downloaded `.nupkg` newer than `CurrentlyInstalledVersion` and `VELOPACK_RESTART` is unset, `Run()` immediately invokes `UpdateExe.Apply(..., silent: false, currentPid, restart: true, array)` and calls `Environment.Exit(0)`.

This breaks two core invariants whenever an update is waiting in `packages\`:
1. **Administrator relaunch:** `UnoAppHost.RestartAsAdministratorAsync` (`UnoAppHost.cs:48-60`) sets `_adminRestart = true` so the exiting parent skips `ScheduleApplyOnExit`, but the elevated child (`--after-pid <parentPid>`) immediately hits `VelopackApp.Run()` before `WaitForPreviousInstance()`. It spawns `Update.exe apply` **elevated** waiting only on the child's PID (not the exiting parent's PID), racing the parent's shutdown and file locks.
2. **Second-instance launch while running (AC5):** Clicking the Start menu shortcut or running `SmartSnippets.exe` (or `--page` / `--preview-popup`) while Instance 1 is running with a dirty editor, open popup, or active insertion hits `VelopackApp.Run()` before `FindOrRegisterForKey`. Instance 2 immediately spawns `Update.exe apply` against `current\` without waiting for Instance 1 or running any guard in `UnoAppHost.ExitAsync`.

**Fix:** Call `Velopack.VelopackApp.Build().SetAutoApplyOnStartup(false).Run();` in `Program.cs:29` (and if startup apply is still desired for crash/logoff recovery, run it only after claiming the single-instance key and only when neither `--after-pid` nor diagnostic `InitialOptions.HasRequest` is set).

### Blocker 2 — `[D]` `src/SmartSnippets.Uno/UnoAppHost.cs:308-318`
**An exception in `_updates.ScheduleApplyOnExit` aborts shutdown after irreversible `Gate.CloseAdmission()` and leaves the app in a broken zombie state.**

At `UnoAppHost.cs:308-312`:
```csharp
Gate.CloseAdmission();
_popupHost?.Commit();
if (!_adminRestart) _updates.ScheduleApplyOnExit(_restartForUpdate);
ReleaseResources();
boundary.Exit();
```
`VelopackUpdateEngine.ScheduleApplyOnExit` (`src/SmartSnippets.Uno/Services/VelopackUpdateEngine.cs:44`) calls `UpdateManager.WaitExitThenApplyUpdates` → `UpdateExe.Apply`, which throws `FileNotFoundException` if `Update.exe` is missing/quarantined or `Win32Exception` if `Process.Start` fails. That exception jumps to `catch (Exception ex)` (`UnoAppHost.cs:314-318`), which skips `ReleaseResources()` and `boundary.Exit()` and calls `CancelExit()`:
- The app **refuses to exit**.
- `DesktopInsertionCoordinator.CloseAdmission()` (`src/SmartSnippets.Uno/Platforms/Windows/DesktopInsertionCoordinator.cs:124-131`) is irreversible (`ResumeAdmission` checks `if (!_closed)`), so every subsequent insertion and Copy permanently fails with `"Smart Snippets is shutting down."`.
- `_popupHost?.Commit()` (`UnoAppHost.cs:309`) is already committed.
- `CancelExit()` (`UnoAppHost.cs:320-331`) never resets `_restartForUpdate` (`UnoAppHost.cs:46,63`).
- `UpdateCoordinator.ScheduleApplyOnExit` (`src/SmartSnippets.Presentation/Services/UpdateCoordinator.cs:53`) already set `_applyScheduled = true` before calling `engine.ScheduleApplyOnExit(restart)`.

**Fix:** Isolate `ScheduleApplyOnExit` in its own `try/catch` (logging `AppLog.Error("update_apply_failed", ex)`) so an updater launch failure never blocks normal shutdown, and reset `_restartForUpdate = false` in `CancelExit()`.

### Blocker 3 — `[D]` `src/SmartSnippets.Uno/Program.cs:29`
**Uninstall leaves the Start-at-login HKCU `Run` registry value orphaned (violates AC9).**

`StartupRegistration.cs:12-13` stores Start at login under `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\SmartSnippets`. `Program.cs:29` calls `Velopack.VelopackApp.Build().Run()` with no `.OnBeforeUninstallFastCallback(...)`. Velopack's `Update.exe uninstall` only removes shortcuts and its own `Uninstall` key; it does not remove custom `Run` values. Uninstalling an installed copy with Start at login enabled therefore leaves a dangling Run entry pointing to the deleted executable, violating plan 026 AC9.

**Fix:** Register `.OnBeforeUninstallFastCallback(_ => ...)` in `Program.cs:29` to remove the `SmartSnippets` Run entry when it points to the current installed executable (respecting the existing rule not to delete foreign/unrecognized values).

### Blocker 4 — `[D]` `src/SmartSnippets.Presentation/Services/UpdateCoordinator.cs:89-91, 105-108`
**Non-loop `OperationCanceledException` (including `HttpClient` timeouts) permanently kills the update loop and leaves the UI stuck on `"Checking for updates..."`.**

In `UpdateCoordinator.cs:105-108`:
```csharp
catch (OperationCanceledException)
{
    throw;
}
```
and `UpdateCoordinator.cs:89-91`:
```csharp
catch (OperationCanceledException)
{
}
```
Neither catch checks `when (token.IsCancellationRequested)`. In .NET, `HttpClient` throws `TaskCanceledException` (an `OperationCanceledException`) when a request times out (`HttpClientFileDownloader` sets `HttpClient.Timeout`), while `token.IsCancellationRequested` is still `false`. That exception escapes `CheckOnceAsync`, is swallowed by `RunAsync`, and terminates the background loop permanently:
- `State` stays stuck at `UpdateState.Checking` (`"Checking for updates..."`) indefinitely.
- `logFailure` is never called.
- `_loop` remains non-null, so no 6-hour retry ever occurs unless the user manually toggles `Enabled` off and back on.

**Fix:** Guard both catches with `when (token.IsCancellationRequested)` so external timeouts fall into `catch (Exception ex)` (logging, setting `UpdateState.Failed`, and retrying after `interval`).

### Blocker 5 — `[D]` `src/SmartSnippets.Presentation/Services/UpdateCoordinator.cs:63-114`
**Races when `Enabled` is toggled or `Dispose()` is called during an in-flight check cause post-dispose/post-disable `Failed` transitions, overlapping check loops, and uncanceled `_pending` writes.**

Because `VelopackUpdateEngine.CheckAndDownloadAsync` (`src/SmartSnippets.Uno/Services/VelopackUpdateEngine.cs:34`) calls `manager.CheckForUpdatesAsync()` (which accepts no `CancellationToken`), cancelling `_loop` does not abort an in-flight metadata fetch:
1. **Post-cancel / post-dispose `Failed` state:** If `Enabled = false` or `Dispose()` runs during `CheckOnceAsync` and `engine.CheckAndDownloadAsync` subsequently throws any non-OCE exception (e.g., `HttpRequestException`, `ObjectDisposedException`), `UpdateCoordinator.cs:109-113` does not check `token.IsCancellationRequested || _disposed`. It calls `logFailure(ex)` and transitions `State` to `UpdateState.Failed` (raising `StateChanged` even when disabled or **after `Dispose()`**).
2. **`StopLoop()` then `BeginLoop()` overlap:** Toggling `Enabled` off then on while check #1 is still in `CheckForUpdatesAsync()` resets `_loop = null` in `StopLoop()` (`UpdateCoordinator.cs:74`), allowing `BeginLoop()` (`UpdateCoordinator.cs:65`) to start a second concurrent loop. Both loops then run `CheckOnceAsync` concurrently, racing on `State`, `PendingVersion`, `VelopackUpdateEngine._pending`, and Velopack's `.velopack_lock` (`AcquireLockFailedException`).
3. **Late cancellation ignored in engine:** `VelopackUpdateEngine.cs:34-38` does not check `cancellationToken.ThrowIfCancellationRequested()` after `CheckForUpdatesAsync()` or before setting `_pending = info.TargetFullRelease`. If the `.nupkg` already exists on disk, `UpdateManager.DownloadUpdatesAsync` returns early without checking `cancelToken`, mutating `_pending` despite cancellation.

**Fix:** Track the active loop/generation (or serialize checks with a single-flight gate/task) so a new loop awaits or ignores superseded generations; check `token.IsCancellationRequested || _disposed` in `catch (Exception ex)` and before every state mutation; call `cancellationToken.ThrowIfCancellationRequested()` after `CheckForUpdatesAsync()` and before writing `_pending` in `VelopackUpdateEngine.cs`.

### Blocker 6 — `[A]` `src/SmartSnippets.Uno/UnoAppHost.cs:65-70` and `src/SmartSnippets.Presentation/ViewModels/SettingsViewModel.cs:272-277`
**UI-thread dispatcher marshaling was applied at other host callbacks/VMs but missed for update state notifications.**

- **Applied at:** `UnoAppHost.cs:152` (`OnHotkeyStatusChanged` posts via `boundary.Dispatcher.Post(RefreshHotkeyUi)`), `UnoAppHost.cs:112` (`PopupViewModel` receives `action => boundary.Dispatcher.Post(() => { if (!_disposed) action(); })`), and `UnoAppHost.cs:111,119,128` (exit callbacks post via `boundary.Dispatcher.Post`).
- **Missed at:** `UnoAppHost.cs:65-70` (`OnUpdateStateChanged` calls `_tray?.Notify(...)` directly) and `SettingsViewModel.cs:272-277` (`OnUpdateStateChanged` calls `OnPropertyChanged(...)` directly). Meanwhile `UpdateCoordinator` (`src/SmartSnippets.Presentation/Services/UpdateCoordinator.cs:7-13, 116-121`) takes no dispatcher and relies implicitly on `SynchronizationContext.Current` surviving `delay` and `engine.CheckAndDownloadAsync`. If `Start()` or `Enabled = true` is invoked without a UI `SynchronizationContext`, or if an engine/delay continuation resumes on the thread pool, `StateChanged` fires off the UI thread — causing WinUI `x:Bind` to throw `RPC_E_WRONG_THREAD` and `TrayIcon.ShowBalloon` to touch UI-thread state off-thread.

**Fix:** Marshal `UpdateCoordinator` state transitions (or both `UnoAppHost.OnUpdateStateChanged` and `SettingsViewModel.OnUpdateStateChanged` via an injected dispatcher/scheduler) onto the UI thread, guarded by `!_disposed`.

### Blocker 7 — `[D]` `scripts/release-signed.ps1:46-48, 81-83, 108, 128`
**Unchecked native command failures, wrong-repo `gh` invocations, missing `main` ancestry check, and `dotnet tool restore` ordered after the `$dlib` check.**

With `$PSNativeCommandUseErrorActionPreference = $false` (`scripts/release-signed.ps1:23`), native commands do not stop on failure unless `$LASTEXITCODE` is checked:
1. **Line 46:** `if ((git -C $repository status --porcelain).Count)` ignores `$LASTEXITCODE`. If `git` fails, stdout is empty (`.Count == 0`) and the script treats the tree as clean.
2. **Lines 47-48:** `gh release view $tag 2>&1 | Out-Null; if ($LASTEXITCODE -eq 0) ...` neither runs inside `$repository` (`Push-Location $repository` / `--repo` missing) nor verifies that stderr says `release not found` (unlike deleted `.github/workflows/release.yml:36-39`). Any auth, network, or wrong-cwd error silently passes and spends paid Azure Trusted Signing quota before failing at line 128.
3. **Line 128:** `gh release create` also runs outside `Push-Location $repository`; invoking the script from another directory targets the wrong GitHub repository or fails after signing.
4. **Lines 40-49:** Missing `git -C $repository merge-base --is-ancestor $tagged origin/main` (enforced by `.github/workflows/release.yml:32`), allowing `-Publish` on a tag from a feature/develop branch; also does not verify the remote tag exists before spending signing quota (`--verify-tag` only fails at line 128).
5. **Lines 81-83 vs 108:** Line 82 checks for `$env:USERPROFILE/.nuget/packages/vpk/$vpkVersion/vendor/signing/Azure.CodeSigning.Dlib.dll` and aborts **before** line 108 runs `dotnet tool restore`. Line 108 (`dotnet tool restore | Out-Null`) also fails to check `$LASTEXITCODE`.

### Blocker 8 — `[D]` `src/SmartSnippets.Uno/Pages/SettingsPage.xaml:166-170`
**`UpdateCheckToggle` has no visible `Header` label, leaving sighted users with an unlabeled `On`/`Off` switch.**

At `SettingsPage.xaml:165-170`, the section heading is `"Updates"` and the `ToggleSwitch` sets only `automation:AutomationProperties.Name="{x:Bind ViewModel.UpdateCheckToggleName}"` (screen-reader only), omitting `Header="{x:Bind ViewModel.UpdateCheckToggleName}"`. Unlike `StartupToggle` (`SettingsPage.xaml:152-157`), whose section heading itself is `"Start at login"`, sighted users never see `"Check for updates automatically"` anywhere on the Settings page.

### Blocker 9 — `[B]` `tests/SmartSnippets.Uno.Tests/Flows/UpdateFlowTests.cs:112-117`
**`VelopackEngine_ReportsNotInstalledForANonInstalledCopy` only passes because `new UpdateManager(...)` throws `InvalidOperationException` and `IsInstalled` swallows it.**

In `UpdateFlowTests.cs:114`:
```csharp
var engine = new VelopackUpdateEngine(() => new Velopack.UpdateManager(Path.GetTempPath()));
Assert.False(engine.IsInstalled);
engine.ScheduleApplyOnExit(false);
```
Because `VelopackApp.Build().Run()` was never called in the test host, `new Velopack.UpdateManager(Path.GetTempPath())` accesses `VelopackLocator.Current`, which **throws `InvalidOperationException("No VelopackLocator has been set...")`**. `VelopackUpdateEngine.IsInstalled` (`src/SmartSnippets.Uno/Services/VelopackUpdateEngine.cs:26-27`) catches `Exception` and returns `false` — never evaluating `UpdateManager.IsInstalled` on a real locator.
- **Cheapest wrong implementation that passes:** `IsInstalled` always returns `true` when `_create()` succeeds (`try { _ = _create(); return true; } catch { return false; }`), and `ScheduleApplyOnExit(bool restart) { }` is a no-op.
- **Fix:** Pass an explicit non-installed `IVelopackLocator` (or `WindowsVelopackLocator` / `TestVelopackLocator`) into `UpdateManager` so `IsInstalled` succeeds without throwing, and assert `AppLog` / error count is zero.

### Blocker 10 — `[B]` `tests/SmartSnippets.Uno.Tests/Flows/UpdateFlowTests.cs:33-45`
**`DownloadedUpdate_NotifiesTrayOnce_AndNormalExitHandsItOverWithoutRestart` never checks tray notifications at all.**

`TestTray.Notify` (`tests/SmartSnippets.Uno.Tests/Composition/HostFixture.cs:84`) is an empty no-op (`public void Notify(string title, string message) { }`), and `UpdateFlowTests.cs:33-45` contains zero assertions on tray notifications.
- **Cheapest wrong implementation that passes:** Delete `_tray?.Notify("Update ready", ...)` from `UnoAppHost.OnUpdateStateChanged` (`src/SmartSnippets.Uno/UnoAppHost.cs:69`) entirely (or invoke it on every tick with wrong text).
- **Fix:** Record `(title, message)` calls in `TestTray` (exposed on `TestBoundary`) and assert exactly one `"Update ready"` notification containing `"0.1.1"`, including after a second tick / state notification.

---

## Improvements (Non-Blocking or Cleanup / Hardening)

### Improvement 11 — `[A]` `src/SmartSnippets.Uno/Program.cs:29` and `src/SmartSnippets.Uno/SmartSnippets.Uno.csproj:65`
**`SMARTSNIPPETS_MEASURE` exclusion was applied in `WindowsHostBoundary.cs` but missed in `Program.cs` and `SmartSnippets.Uno.csproj`.**

- **Applied at:** `src/SmartSnippets.Uno/WindowsHostBoundary.cs:28-30` (`#if SMARTSNIPPETS_MEASURE return null;`).
- **Missed at:** `src/SmartSnippets.Uno/Program.cs:29` (unconditionally calls `Velopack.VelopackApp.Build().Run();`) and `src/SmartSnippets.Uno/SmartSnippets.Uno.csproj:65` (unconditionally references `<PackageReference Include="Velopack" />`). Measurement builds still link Velopack (+4.5 MB), execute `WindowsVelopackLocator`, write `%LOCALAPPDATA%\velopack\velopack.log`, and keep the static locator in memory.

### Improvement 12 — `[D]` `scripts/release-signed.ps1:26, 67, 74-78, 83, 101, 105, 113, 122, 124`
**Secret env-var lifetime, relative path resolution bug, `-Path` vs `-LiteralPath`, late `-NotesFile` check, and unintended upload of `assets.win.json`.**

- **Lines 75-78 & 105:** `AZURE_CLIENT_ID`, `AZURE_CLIENT_SECRET`, `AZURE_TENANT_ID` (and `DOTNET_ROLL_FORWARD`) are set in process `env:` and never cleared in a `try/finally` block, exposing Azure credentials to subsequent unrelated subprocesses (`dotnet tool restore`, `gh release create`) and leaving them set in the caller's PowerShell session. Also, pre-existing ambient `env:AZURE_*` values are not cleared before reading `.env`, so a stale ambient secret masks a missing `.env` entry. (And line 76 `.Trim('"')` does not handle single-quoted values.)
- **Line 26:** `[IO.Path]::GetFullPath($OutputDirectory)` resolves relative paths against `[Environment]::CurrentDirectory` instead of PowerShell `$PWD` (use `$ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)`).
- **Line 113:** When `-Publish` is not set and `-NotesFile` points to a missing file, `(Resolve-Path $NotesFile).Path` throws only **after** signing `SmartSnippets.exe`. Validate `-NotesFile` upfront whenever provided.
- **Lines 67, 74, 75, 83, 101, 113, 124:** Positional `-Path` breaks on paths containing `[` or `]`; use `-LiteralPath` consistently (as lines 32, 41, 50, 59, 66 already do).
- **Line 122:** Uploads every file in `$velopack` except `*Portable.zip`, which includes Velopack's internal build manifest `assets.win.json` (which still lists the excluded `PMTLabs.SmartSnippets-win-Portable.zip` because `--noPortable` is not passed to `vpk pack`). Pass `--noPortable` and exclude `assets.*.json` from release upload assets.

### Improvement 13 — `[A]` `scripts/release-signed.ps1:99` and `.github/workflows/release.yml:31, 36, 41-42`
**Negative zip layout assertions were dropped when packaging moved out of `release.yml`, and `release.yml` leaves a dead `prerelease` output and omits budget tests on tag pushes.**

- **Applied previously at:** deleted `.github/workflows/release.yml:77` (checked `'SmartSnippets/SmartSnippets.App.exe' -in $entries`, `'SmartSnippets/SmartSnippets.App.dll' -in $entries`, `'SmartSnippets/SmartSnippets.dll' -in $entries`).
- **Missed at:** `scripts/release-signed.ps1:99` (only checks positive entries; also does not assert absence of `*.pdb` and `build-checks.json`).
- **Dead output:** `.github/workflows/release.yml:31, 36` still computes and exports `prerelease` with no consumer.
- **Budget tests:** `.github/workflows/release.yml:41-42` skips `Category=Budget` (`SnippetPortingBudgetTests`) entirely on tag push (relying on `ci.yml:62` having run on `main`), whereas `SmartSnippets.Core.Tests/Query/SearchBenchmarkTests.cs:34` has no `Budget` trait and still runs in `release.yml:40`.

### Improvement 14 — `[D]` `src/SmartSnippets.Uno/Services/VelopackUpdateEngine.cs:17, 22-46`
**Stale `_pending` across checks, unguarded thread visibility on `_pending`, redundant `GithubSource` allocations, and missing `--background` restart argument.**

- `_pending` (`VelopackUpdateEngine.cs:17`) is never cleared at the start of `CheckAndDownloadAsync` or when `info is null` (`:35`), so a subsequent check returning `null` or throwing leaves an older `_pending` asset intact; `_pending` is also not `volatile`.
- `IsInstalled` (`:26`) and `ScheduleApplyOnExit` (`:44`) both invoke `_create()`, allocating a `GithubSource` + `HttpClientFileDownloader` + `UpdateManager` solely to read `VelopackLocator.Current.CurrentlyInstalledVersion != null` or invoke `UpdateExe.Apply` (neither uses `Source`).
- `WaitExitThenApplyUpdates(_pending, silent: true, restart: restart)` (`:44`) passes no `restartArgs`, so `--background` is never preserved on restart.

### Improvement 15 — `[D]` `src/SmartSnippets.Uno/UnoAppHost.cs:87-90, 117-119, 136-139` and `src/SmartSnippets.Presentation/Services/UpdateCoordinator.cs:19, 83-87`
**Non-installed copies briefly expose `UpdatesSupported == true` before `_updates.Start()`, and `UpdateCoordinator.RunAsync` keeps its 6-hour timer alive indefinitely after `Downloaded`.**

- `UpdateCoordinator.State` initializes to `UpdateState.Idle` (`UpdateCoordinator.cs:19`). In `UnoAppHost.StartAsync`, `SettingsPage` is constructed (`:117`) and shown (`ApplyLaunchOptionsAsync`, `:136`) **before** `_updates.Start()` (`:139`) checks `engine.IsInstalled` and flips `State` to `Unsupported`. Launching a portable zip copy with `--page settings` briefly renders the Updates section visible. Initialize `State` from `engine.IsInstalled` (or default to `Unsupported` until `Start()` confirms installation).
- In `UpdateCoordinator.RunAsync` (`UpdateCoordinator.cs:83-87`), once `State == UpdateState.Downloaded`, the `while` loop never breaks and keeps scheduling 6-hour `delay(interval, token)` timers forever (holding the `CancellationTokenSource` and timer until process exit). Exit the loop when `State == UpdateState.Downloaded`.

---

## Complete Test Oracle Audit (Every New Test in the Diff)

*(Items **Blocker 9** and **Blocker 10** above are the two highest-severity `[B]` findings; the remaining per-test `[B]` findings are listed below so every new test is covered.)*

### `tests/SmartSnippets.Uno.Tests/Flows/UpdateFlowTests.cs`

| Test (`file:line`) | Classification | Cheapest Wrong Implementation That Still Passes |
|---|---|---|
| `DownloadedUpdate_NotifiesTrayOnce_AndNormalExitHandsItOverWithoutRestart` (`UpdateFlowTests.cs:33-45`) | `[B]` (**Blocker 10**) | Delete `_tray?.Notify(...)` in `UnoAppHost.OnUpdateStateChanged` (`UnoAppHost.cs:69`) completely (because `TestTray.Notify` at `HostFixture.cs:84` is `{ }`); return `"X 0.1.1"` from `UpdateStatusText` (line 38 only checks `.Split(' ')[1]`). |
| `RestartToUpdate_ExitsThroughTheGuardedPathAndAsksForARestart` (`UpdateFlowTests.cs:48-54`) | `[B]` | `RestartToUpdateAsync()` bypasses `ExitAsync` entirely and directly runs `_updates.ScheduleApplyOnExit(true); boundary.Exit();` (no guard, drain, or resource disposal is asserted in this test). |
| `RestartToUpdate_DirtyEditorCancelKeepsTheAppRunningAndTheUpdatePending` (`UpdateFlowTests.cs:57-69`) | `[B]` | Guard only checks `Snippets.Editor?.IsDirty` and ignores dirty `Popup.Editor`, active insertions, open popup, and pending clipboard recovery (none are tested anywhere in `UpdateFlowTests.cs`, leaving AC5 gaps); on the second `ExitAsync()` (line 68), failing to call `boundary.Exit()` still passes because `f.Boundary.Exits` is not asserted. |
| `AdministratorRestart_NeverHandsTheUpdateToTheInstaller` (`UpdateFlowTests.cs:72-80`) | `[B]` | Set `_adminRestart = true` unconditionally in `RestartAsAdministratorAsync` (even when UAC is cancelled/failed — no test verifies a subsequent normal exit after a cancelled admin restart still applies the update); also completely blind to `Program.cs:29` auto-applying in the elevated child. |
| `TurningTheToggleOffStopsChecks_AndPersists` (`UpdateFlowTests.cs:83-91`) | `[B]` | `UpdateCoordinator.Start()` never starts the loop at all (a no-op), while `SettingsViewModel` only persists `UpdateCheckEnabled = false`; the test never verifies that checks occur when enabled or resume when toggled back on. |
| `CopyThatIsNotInstalled_HasNoUpdateControlsAndNeverChecks` (`UpdateFlowTests.cs:94-101`) | `[B]` | `UpdateCoordinator` ignores `engine.IsInstalled` and hardcodes `State = UpdateState.Unsupported`. |
| `WithoutAnEngine_UpdatesAreUnsupported` (`UpdateFlowTests.cs:104-109`) | `[B]` | `SettingsViewModel.UpdatesSupported => false;` hardcoded. |
| `VelopackEngine_ReportsNotInstalledForANonInstalledCopy` (`UpdateFlowTests.cs:112-117`) | `[B]` (**Blocker 9**) | `IsInstalled` returns `true` whenever `_create()` succeeds (test only passes because `new UpdateManager(...)` throws `InvalidOperationException` due to unset `VelopackLocator.Current`), and `ScheduleApplyOnExit` is an empty `{ }`. |

### `tests/SmartSnippets.Presentation.Tests/UpdateCoordinatorTests.cs`

| Test (`file:line`) | Classification | Cheapest Wrong Implementation That Still Passes |
|---|---|---|
| `NotInstalled_IsUnsupportedAndNeverChecks` (`UpdateCoordinatorTests.cs:54-63`) | `[B]` | `Start()` unconditionally sets `State = UpdateState.Unsupported` without inspecting `engine.IsInstalled` (and never verifies `Enabled = true` afterwards stays `Unsupported`). |
| `Disabled_MakesNoRequests` (`UpdateCoordinatorTests.cs:66-74`) | `[B]` | `Start()` is an empty no-op `{}` (`State` already defaults to `Idle`, never checks `engine.IsInstalled` when `enabled: false`). |
| `FirstCheckWaitsForTheStartupDelay_ThenRepeats` (`UpdateCoordinatorTests.cs:77-87`) | `[B]` | `ManualClock.Delay` (`UpdateCoordinatorTests.cs:31-37`) completely ignores `TimeSpan span`, so passing `TimeSpan.Zero` or swapping `firstDelay` and `interval` (6 hours first, then 1 minute) still passes. |
| `NewerVersion_BecomesDownloadedAndStopsFurtherChecks` (`UpdateCoordinatorTests.cs:90-103`) | `[B]` | Set `State = UpdateState.Failed` then `UpdateState.Downloaded` (never transitioning through `Checking`, since `changes >= 2` still passes), and keep looping `delay(interval)` forever (`_clock.Waits` is not checked after download). |
| `FailedCheck_IsRecordedWithoutThrowing_AndRetriesNextInterval` (`UpdateCoordinatorTests.cs:106-118`) | `[B]` | Call `logFailure(new Exception())` instead of passing the real exception, retry after `TimeSpan.Zero` instead of `interval`, and permanently die on `TaskCanceledException` timeouts (untested). |
| `TurningItOffStopsTheLoop_AndOnStartsItAgain` (`UpdateCoordinatorTests.cs:121-131`) | `[B]` | Because `FakeEngine.CheckAndDownloadAsync` returns synchronously (`Task.FromResult`), `StopLoop()` can omit resetting `Checking`/`Failed` to `Idle` and omit cancelling in-flight checks and still pass; toggling during an async in-flight check is never tested. |
| `ApplyOnExit_OnlyWhenDownloaded_AndOnlyOnce` (`UpdateCoordinatorTests.cs:134-146`) | `[B]` | `ScheduleApplyOnExit` ignores `restart` and hardcodes `engine.ScheduleApplyOnExit(true)` (only tests `[true]`; `Checking`/`Failed`/`Unsupported` states are untested). |
| `ApplyOnExit_StillWorksAfterAutomaticChecksAreTurnedOff` (`UpdateCoordinatorTests.cs:149-158`) | `[B]` | `Enabled` setter is a no-op when `State == UpdateState.Downloaded` (never calls `StopLoop()`, leaving the background loop running; neither `Tick()` nor `State` is checked after `Enabled = false`). |
| `SettingsUpdateTests.Toggle_PersistsAndReachesTheService` (`UpdateCoordinatorTests.cs:182-189`) | `[B]` | `OnUpdateCheckEnabledChanged` omits `OnPropertyChanged(nameof(UpdateStatusText))` and fails to persist `true` when toggled back on (neither is asserted). |
| `SettingsUpdateTests.ControlsAreHiddenWhenNotInstalled` (`UpdateCoordinatorTests.cs:192-198`) | `[B]` | `SettingsViewModel` caches `_updates.State` once in the constructor and never updates `UpdatesSupported` on `StateChanged` (which misses the real `UnoAppHost.StartAsync` sequence where `Start()` runs after VM creation). |
| `SettingsUpdateTests.DownloadedUpdate_EnablesRestartAndShowsTheVersion` (`UpdateCoordinatorTests.cs:201-217`) | `[B]` | `OnUpdateStateChanged` raises `PropertyChanged` only for `CanRestartToUpdate` and omits `UpdateStatusText` and `UpdatesSupported` (because `changed` only asserts `CanRestartToUpdate`, while `UpdateStatusText` is read directly via getter). |
| `SettingsUpdateTests.DisposedViewModelStopsListening` (`UpdateCoordinatorTests.cs:220-228`) | `[B]` | Never subscribe to `_updates.StateChanged` at all (caught only in combination with `DownloadedUpdate_EnablesRestartAndShowsTheVersion`). |

### Other Modified Test Files

| Test (`file:line`) | Classification | Cheapest Wrong Implementation That Still Passes |
|---|---|---|
| `AppSettingsTests.UpdateCheck_DefaultsOnAndRoundTripsOff` (`tests/SmartSnippets.Core.Tests/Settings/AppSettingsTests.cs:192-203`) | `[B]` | When `UpdateCheckEnabled == true`, `SaveShell` writes `"garbage"` (or removes the key) instead of `"true"`: line 202 only asserts `Load(store).UpdateCheckEnabled == true`, which passes via invalid-value fallback because `store.Values[SettingsKeys.UpdateCheckEnabled]` is not checked for `"true"`. |
| `AppSettingsTests.UpdateCheck_InvalidValueFallsBackToOn` (`tests/SmartSnippets.Core.Tests/Settings/AppSettingsTests.cs:206-211`) | `[B]` | `ReadBool` always returns `true` (caught only by `UpdateCheck_DefaultsOnAndRoundTripsOff`). |
| `StartupMigrationTests.ZipStartupEntryMovesToTheInstalledCurrentFolderAndStaysStableAcrossUpdates` (`tests/SmartSnippets.Presentation.Tests/StartupMigrationTests.cs:98-108`) | `[B]` | `StartupMigration.Run` overwrites any string value unconditionally (caught by `LeavesForeignAndNoncanonicalValuesUntouched`); does not test AC9 uninstall cleanup at all. |
| `PageActionConsumers.OnUpdateCheckToggled` (`tests/SmartSnippets.Uno.Tests/Wiring/PageActionConsumers.cs:80-83`) | `[B]` | `OnUpdateCheckToggled` ignores `_rebinding` and hardcodes `_viewModel.UpdateCheckEnabled = false`. |
| `PageActionConsumers.ViewModel.RestartToUpdateCommand` (`tests/SmartSnippets.Uno.Tests/Wiring/PageActionConsumers.cs:84-87`) | `[B]` | `RestartToUpdateCommand` is a complete no-op `{}` that never invokes `_restartToUpdate` (the positive path is never tested through the `SettingsPage` wiring consumer). |

---

## Unsupported Documentation, Comment, and Commit Claims (`[C]`)

1. **`[C]` `docs/guides/001-install-and-release.md:45` and `docs/plan/026-velopack-installer-and-auto-update.md:29, 131`**
   - Quoted (`docs/guides/001-install-and-release.md:45`): *"The script signs `SmartSnippets.exe` and `Setup.exe` (the runtime DLLs come signed by their vendors)"*
   - Quoted (`docs/plan/026-velopack-installer-and-auto-update.md:131`): *"only two files per release are signed"*
   - Reality: `publish/e_sqlite3.dll` is `NotSigned`. `vpk pack --azureTrustedSignFile` (`WindowsPackCommandRunner`) also injects unsigned `Squirrel.exe` and `Smart Snippets_ExecutionStub.exe` and signs every unsigned PE in `packDir` plus `Setup.exe` — **5 signing calls total**, and `e_sqlite3.dll` stays unsigned in the portable zip.

2. **`[C]` `docs/guides/001-install-and-release.md:13` and commit `8451991`**
   - Quoted (`docs/guides/001-install-and-release.md:13`): *"It never restarts a running app on its own; a downloaded update that was not applied at exit is applied the next time the app starts."*
   - Reality: Because `Program.cs:29` leaves Velopack's `_autoApply = true` before single-instance and `--after-pid` checks, any second launch or admin relaunch immediately triggers `Update.exe apply` against `current\` while the first instance is still running (**Blocker 1**).

3. **`[C]` `docs/guides/001-install-and-release.md:19` and `docs/plan/026-velopack-installer-and-auto-update.md:40`**
   - Quoted (`docs/plan/026-velopack-installer-and-auto-update.md:40`): *"AC9 — Uninstall removes the app and the start-at-login entry and keeps the data folder."*
   - Quoted (`docs/guides/001-install-and-release.md:19`): *"Installed copy: use Apps & Features, or run `%LOCALAPPDATA%\PMTLabs.SmartSnippets\Update.exe uninstall`. Zip copy: turn off Start at login in Settings, Exit from the tray, and delete the folder."*
   - Reality: `Program.cs:29` registers no `OnBeforeUninstallFastCallback`, so uninstalling an installed copy never removes `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\SmartSnippets` (**Blocker 3**).

4. **`[C]` `docs/guides/001-install-and-release.md:9, 19`**
   - Quoted (`docs/guides/001-install-and-release.md:9`): *"Data, settings and logs stay in `%LOCALAPPDATA%\SmartSnippets`, outside either install, and are shared by both."*
   - Quoted (`docs/guides/001-install-and-release.md:19`): *"Neither removes `%LOCALAPPDATA%\SmartSnippets`; delete that folder too if you want your data and logs gone."*
   - Reality: `VelopackApp.Build().Run()` (`Program.cs:29`) creates `%LOCALAPPDATA%\velopack\velopack_PMTLabs.SmartSnippets.log` (or `velopack.log` for zip copies) via `WindowsVelopackLocator`'s `FileVelopackLogger` on every launch, outside `%LOCALAPPDATA%\SmartSnippets`.

5. **`[C]` `docs/plan/026-velopack-installer-and-auto-update.md:105` and `src/SmartSnippets.Uno/WindowsHostBoundary.cs:29`**
   - Quoted (`docs/plan/026-velopack-installer-and-auto-update.md:105`): *"the measurement build must not link the updater."*
   - Quoted (`src/SmartSnippets.Uno/WindowsHostBoundary.cs:29`): *"// Measurement builds must not touch the network or the installer."*
   - Reality: `SmartSnippets.Uno.csproj:65` unconditionally references `Velopack` and `Program.cs:29` unconditionally executes `VelopackApp.Build().Run()` in `SMARTSNIPPETS_MEASURE` builds (**Improvement 11**).

6. **`[C]` `docs/plan/026-velopack-installer-and-auto-update.md:103`**
   - Quoted (`docs/plan/026-velopack-installer-and-auto-update.md:103`): *"ApplyUpdatesAndRestart / ApplyUpdatesAndExit → Update.exe swaps current\ → new exe (--background if it was)"*
   - Reality: `VelopackUpdateEngine.cs:44` calls `WaitExitThenApplyUpdates(_pending, silent: true, restart: restart)` with no `restartArgs`, never forwarding `--background` (**Improvement 14**).

7. **`[C]` `docs/guides/001-install-and-release.md:43`**
   - Quoted (`docs/guides/001-install-and-release.md:43`): *"The script refuses to publish unless HEAD is the tagged commit, the tree is clean and the release does not exist yet."*
   - Reality: `scripts/release-signed.ps1:46-48` ignores `git status` exit code, runs `gh release view` outside `$repository`, and does not verify `'release not found'` on non-zero exit (**Blocker 7**).

8. **`[C]` `docs/guides/001-install-and-release.md:15`**
   - Quoted (`docs/guides/001-install-and-release.md:15`): *"Turn **Check for updates automatically** off in Settings to stop it."*
   - Reality: `SettingsPage.xaml:166-170` only puts `"Check for updates automatically"` in `AutomationProperties.Name`, not `Header`, so that label is never visibly shown in Settings (**Blocker 8**).

9. **`[C]` `docs/guides/001-install-and-release.md:47` and `docs/plan/026-velopack-installer-and-auto-update.md:145`**
   - Quoted (`docs/guides/001-install-and-release.md:47`): *"Keep prereleases for history unless the user decides otherwise. See the [upgrade runbook](003-release-upgrade-runbook.md) for the version-aware upgrade test."*
   - Quoted (`docs/plan/026-velopack-installer-and-auto-update.md:145`): *"Install guide, README, release runbook (drop the 'unsigned' and SmartScreen text, add installer and update behaviour and the network disclosure)"*
   - Reality: `scripts/release-signed.ps1:14` rejects prerelease version strings (`^\d+\.\d+\.\d+$`) and never passes `--prerelease` to `gh`, and `docs/guides/003-release-upgrade-runbook.md` was not updated (still zip-only).

10. **`[C]` `src/SmartSnippets.Uno/Services/VelopackUpdateEngine.cs:9-10` and `src/SmartSnippets.Presentation/Services/UpdateCoordinator.cs:4`**
    - Quoted (`VelopackUpdateEngine.cs:9-10`): *"Every call builds a fresh manager and keeps only the pending release, so nothing (HTTP clients, feed data) stays resident between checks."*
    - Quoted (`UpdateCoordinator.cs:4`): *"It never holds the engine's objects between checks"*
    - Reality: `VelopackApp.Build().Run()` (`Program.cs:29`) permanently caches `WindowsVelopackLocator` + `FileVelopackLogger` in static `VelopackLocator._current`, `VelopackUpdateEngine._pending` is never cleared across checks, and `UpdateCoordinator.RunAsync` (`UpdateCoordinator.cs:83-87`) keeps its 6-hour timer loop alive even after `Downloaded` (**Improvement 14**, **Improvement 15**).

---

## IS THIS BRANCH READY TO MERGE?

**No — Request Changes.**

- **Blockers (10):**
  1. `[D]` `src/SmartSnippets.Uno/Program.cs:29` — Default `VelopackApp` `_autoApply = true` before `--after-pid` / single-instance checks breaks admin restart and AC5 guards.
  2. `[D]` `src/SmartSnippets.Uno/UnoAppHost.cs:308-318` — Uncaught `ScheduleApplyOnExit` exception aborts shutdown after irreversible `Gate.CloseAdmission()`.
  3. `[D]` `src/SmartSnippets.Uno/Program.cs:29` — Missing `OnBeforeUninstallFastCallback` leaves Start-at-login orphaned on uninstall (AC9).
  4. `[D]` `src/SmartSnippets.Presentation/Services/UpdateCoordinator.cs:89-91, 105-108` — Unfiltered `OperationCanceledException` lets `HttpClient` timeouts permanently kill the update loop and freeze UI at `"Checking for updates..."`.
  5. `[D]` `src/SmartSnippets.Presentation/Services/UpdateCoordinator.cs:63-114` — Races on `Enabled` toggle / `Dispose()` during an in-flight check (post-dispose/post-disable `Failed` state, overlapping loops, late `_pending` mutation).
  6. `[A]` `src/SmartSnippets.Uno/UnoAppHost.cs:65-70` & `src/SmartSnippets.Presentation/ViewModels/SettingsViewModel.cs:272-277` — Missing UI-thread dispatcher marshaling on update state notifications.
  7. `[D]` `scripts/release-signed.ps1:46-48, 81-83, 108, 128` — Unchecked native command exit codes, missing `Push-Location $repository` on `gh` calls, missing `main` ancestry check, and `dotnet tool restore` after `$dlib` check.
  8. `[D]` `src/SmartSnippets.Uno/Pages/SettingsPage.xaml:166-170` — Missing visible `Header` on `UpdateCheckToggle`.
  9. `[B]` `tests/SmartSnippets.Uno.Tests/Flows/UpdateFlowTests.cs:112-117` — `VelopackEngine_ReportsNotInstalledForANonInstalledCopy` only passes because `UpdateManager` throws `InvalidOperationException`.
  10. `[B]` `tests/SmartSnippets.Uno.Tests/Flows/UpdateFlowTests.cs:33-45` — `DownloadedUpdate_NotifiesTrayOnce_AndNormalExitHandsItOverWithoutRestart` never checks tray notifications (`TestTray.Notify` is a no-op).
- **Improvements (5 + oracle hardening + 10 unsupported claims):**
  - `[A]` Measurement build Velopack exclusion (`Program.cs:29`, `SmartSnippets.Uno.csproj:65`).
  - `[D]` `scripts/release-signed.ps1` secret cleanup in `finally`, `$PWD` path resolution, `-LiteralPath`, upfront `-NotesFile` check, `--noPortable` / excluding `assets.win.json`.
  - `[A]` Restore negative zip layout checks in `scripts/release-signed.ps1:99`, clean up dead `prerelease` output in `release.yml:31,36`.
  - `[D]` `VelopackUpdateEngine` stale `_pending`, thread visibility, redundant `GithubSource` allocations, `--background` restart arg.
  - `[D]` Eliminate pre-`Start()` `UpdatesSupported == true` flash and exit `UpdateCoordinator.RunAsync` loop once `Downloaded`.
  - `[B]` Strengthen weak test oracles across `UpdateFlowTests.cs`, `UpdateCoordinatorTests.cs`, `AppSettingsTests.cs`, and `PageActionConsumers.cs`.
  - `[C]` Align docs, plan notes, and code comments (C-1 through C-10) with actual code behavior (especially signing count / `e_sqlite3.dll`, Velopack log location, and uninstall/restart behavior).

REVIEW-COMPLETE 026-r1