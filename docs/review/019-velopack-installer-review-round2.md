# 026 Velopack installer and auto-update: code review round 2

Reviewer: agy (Neon), 2026-12-10, fix delta `8451991..fb4de6a`. Verdict: not ready (5 blockers), all addressed below. Round 1 rows 1-5, 8-11, 13-15 and the oracle list were confirmed fixed; rows 6, 7, 12 and C were reopened for the points listed here.

| # | Class | Finding | Resolution |
|---|---|---|---|
| 1 | D | A vertical-tab character replaced `` in `%LOCALAPPDATA%elopack` in the install guide | Fixed; no control characters remain in the changed docs or script |
| 2 | D | `State` and `PendingVersion` written before `post` runs | Not changed to write-inside-post: the loop starts on the UI thread and every await resumes there, so these fields are only touched on it (comment added). Added a `_disposed` check before the write, and tests that prove delivery goes through `post` and is dropped after Dispose |
| 3 | D | Remote tag check compared only the name | Resolves the peeled commit on origin and fails unless it equals the tagged commit |
| 4 | D | Credentials cleared only on the happy path; restore ran with secrets loaded | Signing and packing sit in try/finally that clears every `AZURE_*` name read from `.env`; tool restore, signtool and dlib checks now run before the `.env` is loaded |
| 5 | B | Nothing proved `post` is used | Two coordinator tests with a queued `post`; flow test asserts no tray notice before the dispatcher drains |
| 6 | D | Token source leak, `BeginLoop` after download, no cancel check after waiting on the previous loop | Source disposed when the loop ends; `BeginLoop` refuses after a download; cancel checked after the wait |
| 7 | D | Redundant narrow catch in the uninstall hook | Catches `Exception`; a hook must never fail the uninstall |
| 8 | A | `-LiteralPath` missed at four sites | Fixed |
| 9 | D | Stage checked only after signing; `.Trim()` before the exit code; duplicate restore; stale step title | Stage checked before signing, exit codes first, restore once, title fixed |
| 10 | C | "found again on the next start" overstated | Now says the next automatic check picks it up, with its conditions |
| 11 | C | `assets.win.json` called feed metadata; plan said "excludes the updater" | Reworded in both places |

Left as is: the weaker oracles in the B table for `CheckAndDownloadAsync` and the apply path with a real `_pending`, because both need a live GitHub feed and Velopack's `UpdateManager` has no seam that avoids it; they are covered by the offline apply check in the release dry run.

Verification: Presentation 671 and Uno 190 tests pass, Core unchanged at 473; the release dry run (`-NoSign`) passes the AOT gate and produces the installer and zip; `-Publish` on an untagged HEAD refuses before building.

## Reviewer report (verbatim)

# Code Review Round 2 — Fix Delta `8451991..HEAD` on `feature/026-velopack`

**Target:** `D:\sources\demo\smartsnippets`, branch `feature/026-velopack`, commit `fb4de6a` (`git diff 8451991..HEAD`, 17 files).
**Reference:** `docs/review/018-velopack-installer-review-round1.md`.
**Verification method:** Read-only code inspection, `git diff 8451991..HEAD`, and read-only PowerShell semantic checks. No tests were run and no repository files were modified.

**Finding Classification Legend** (exactly one letter per finding):
- **A** = A class of fix was applied at some sites but missed others (named).
- **B** = A test oracle identifies its subject by too few fields (cheapest passing wrong implementation shown).
- **C** = A comment, document, or commit claim is unsupported by the code (quoted).
- **D** = A genuine new code defect.

---

## Round 1 Resolution Table Verification (`docs/review/018-velopack-installer-review-round1.md:7-25`)

| Row | R1 Class | Status | Verification (`file:line`) |
|---|---|---|---|
| **1** | D | **VERIFIED FIXED** | `src/SmartSnippets.Uno/Program.cs:33-36` adds `.SetAutoApplyOnStartup(false)`. Second launches and elevated `--after-pid` children no longer trigger startup apply. *(Consequence for offline/disabled re-discovery tracked as new `[C]` Improvement 10.)* |
| **2** | D | **VERIFIED FIXED** | `src/SmartSnippets.Uno/UnoAppHost.cs:312-316` isolates `_updates.ScheduleApplyOnExit(_restartForUpdate)` in its own `try/catch` (`AppLog.Error("update_apply_failed", ex)`); `UnoAppHost.cs:330` resets `_restartForUpdate = false` in `CancelExit()`; `src/SmartSnippets.Presentation/Services/UpdateCoordinator.cs:69-70` sets `_applyScheduled = true` only after `_engine.ScheduleApplyOnExit(restart)` succeeds. |
| **3** | D | **VERIFIED FIXED** | `src/SmartSnippets.Uno/Program.cs:35` wires `.OnBeforeUninstallFastCallback(_ => Services.InstallerHooks.RemoveStartupEntry())`, and `src/SmartSnippets.Uno/Services/InstallerHooks.cs:14-23` deletes the Run value only when `registration.IsEnabled()` matches the running executable. *(Exception-filter hardening tracked as Improvement 7.)* |
| **4** | D | **VERIFIED FIXED** | `src/SmartSnippets.Presentation/Services/UpdateCoordinator.cs:108, 124` both guard `catch (OperationCanceledException) when (token.IsCancellationRequested)`. Covered by `tests/SmartSnippets.Presentation.Tests/UpdateCoordinatorTests.cs:148-160`. |
| **5** | D | **VERIFIED FIXED** | `src/SmartSnippets.Presentation/Services/UpdateCoordinator.cs:83, 98-99` chains each loop on `previous` (`try { await previous; } catch (Exception) { }`); `:120, 131` drop cancelled/disposed completions and failures; `src/SmartSnippets.Uno/Services/VelopackUpdateEngine.cs:35, 38, 43` checks `cancellationToken.ThrowIfCancellationRequested()` after `CheckForUpdatesAsync()` and `DownloadUpdatesAsync()` and clears `_pending` when `info is null`. *(Introduced `CancellationTokenSource` leak tracked as Improvement 6; cross-thread state mutation tracked as Blocker 2.)* |
| **6** | A | **NOT FIXED** | `src/SmartSnippets.Presentation/Services/UpdateCoordinator.cs:14, 28, 36, 141-144` and `src/SmartSnippets.Uno/UnoAppHost.cs:70` now post `StateChanged` through the dispatcher, **but** `UpdateCoordinator.cs:121, 139-140` still mutate non-volatile `PendingVersion` and `State` on the background/calling thread *before* `_post` executes on the UI thread (see **Blocker 2**), and no test verifies that `post` is actually used (see **Blocker 5**). |
| **7** | D | **NOT FIXED** | `scripts/release-signed.ps1:44-61, 97-98, 127-139, 154-156` fixed `git status` `$LASTEXITCODE`, `origin/main` ancestry, `gh` under `Push-Location $repository`, `release not found` check, and `dotnet tool restore` before `$dlib` with `$LASTEXITCODE` checks. **Still broken:** `scripts/release-signed.ps1:54-55` checks only that `refs/tags/$tag` exists on `origin`, not that it points to `$tagged` (**Blocker 3**), and the zip layout check (`:118-120`) still runs after signing (`:104`) (**Improvement 9**). |
| **8** | D | **VERIFIED FIXED** | `src/SmartSnippets.Uno/Pages/SettingsPage.xaml:165` updates the visible section heading to `"Check for updates automatically"`, matching `"Start at login"` (`SettingsPage.xaml:152-157`). |
| **9** | B | **VERIFIED FIXED** | `tests/SmartSnippets.Uno.Tests/Flows/UpdateFlowTests.cs:142-166` replaces the broken test with `VelopackEngine_ReadsInstalledStateFromTheManager` (explicit `TestVelopackLocator`, `NotInstalledManager`, and throwing factory) and `VelopackEngine_ApplyWithNothingDownloadedDoesNothing`. |
| **10** | B | **VERIFIED FIXED** | `tests/SmartSnippets.Uno.Tests/Composition/HostFixture.cs:43, 74, 82-86` records `(Title, Message)` in `Boundary.Notices`, and `UpdateFlowTests.cs:41-42, 47` asserts a single `"Update ready"` notice containing `"0.1.1"`, including after a second tick. |
| **11** | A | **VERIFIED FIXED** | `src/SmartSnippets.Uno/Program.cs:29-37` wraps `VelopackApp.Build()...Run()` in `#if !SMARTSNIPPETS_MEASURE`, and `docs/plan/026-velopack-installer-and-auto-update.md:105` updates the wording from "link" to "run". *(Minor stale sentence at `docs/plan/026:147` noted in Improvement 11.)* |
| **12** | D | **NOT FIXED** | `scripts/release-signed.ps1:26, 40, 89` fixed relative `-OutputDirectory`, upfront `-NotesFile` validation, and pre-clearing ambient `AZURE_*` vars. **Still broken:** (1) `scripts/release-signed.ps1:144` clears credentials only on the happy path — not in a `try/finally` — and `dotnet tool restore` (`:98, 129`) runs while credentials are in `env:` (**Blocker 4**); (2) `-LiteralPath` was missed at 4 sites (`:78, 80, 122, 148`, **Improvement 8**). |
| **13** | A | **VERIFIED FIXED** | `scripts/release-signed.ps1:118-120` restores negative zip checks (`SmartSnippets.App.exe`, `SmartSnippets.App.dll`, `SmartSnippets.dll`, `*.pdb`, `SmartSnippets/build-checks.json`), and `.github/workflows/release.yml:28-35` removes the dead `prerelease` output. |
| **14** | D | **VERIFIED FIXED** | `src/SmartSnippets.Uno/Services/VelopackUpdateEngine.cs:17, 38` makes `_pending` `volatile` and clears it when `info is null`; `docs/plan/026-velopack-installer-and-auto-update.md:103` removes the `--background` claim. |
| **15** | D | **VERIFIED FIXED** | `src/SmartSnippets.Presentation/Services/UpdateCoordinator.cs:38` computes `State` from `engine.IsInstalled` in the constructor; `:104` exits `RunAsync` once `State == UpdateState.Downloaded`. Covered by `UpdateCoordinatorTests.cs:68, 113-116`. *(Minor: `BeginLoop()` still starts a timer if toggled off/on after `Downloaded`, tracked in Improvement 6.)* |
| **B list** | B | **VERIFIED FIXED** | Added delay spans (`UpdateCoordinatorTests.cs:98`), state sequence (`:112`), loop termination (`:113-116`), timeout (`:148-160`), overlap/dispose (`:163-198`), toggle back on (`:256-258`, `UpdateFlowTests.cs:119-121`), `UpdatesSupported` & `UpdateStatusText` notifications (`UpdateCoordinatorTests.cs:268-272, 290`), cancelled admin restart (`UpdateFlowTests.cs:89-98`), and `"true"` persistence (`AppSettingsTests.cs:202`). *(New oracle gaps audited below.)* |
| **C 1–10** | C | **NOT FIXED** | Most claims were corrected, **but** `docs/guides/001-install-and-release.md:9` introduced a corrupted path (`%LOCALAPPDATA%<0x0B>elopack`, **Blocker 1**), `docs/guides/001-install-and-release.md:13` introduced an unsupported offline/disabled re-discovery claim (**Improvement 10**), and `docs/review/018-velopack-installer-review-round1.md:20` mischaracterizes `assets.win.json` as feed metadata (**Improvement 11**). |

---

## Analysis of Special Attention Areas

1. **`UpdateCoordinator` single-flight chaining (`src/SmartSnippets.Presentation/Services/UpdateCoordinator.cs:79-111`):**
   - **Deadlock / forever-blocked / faulted previous loop:** Acyclic (`_lastLoop` always points to the strictly older loop task), so no self-await deadlock. If `previous` faults (e.g., `_delay` or `_logFailure` threw), `try { await previous; } catch (Exception) { }` (`:98-99`) absorbs it so the new loop is not blocked. A hanging `CheckForUpdatesAsync()` in Loop 1 delays Loop 2 until Loop 1 finishes or times out, which is the intended single-flight trade-off.
   - **First check lost?** No — after `await previous` completes, the new loop runs `await _delay(_firstDelay, token)` (`:100`) and enters the `while` loop (`:101-106`). However, if `token` was already cancelled while waiting on `previous`, `RunAsync` still invokes `_delay(_firstDelay, token)` before observing cancellation (fixed by checking `token.ThrowIfCancellationRequested()` between `:99` and `:100`).
   - **Leak introduced:** Round 2 removed `_loop?.Dispose()` from `StopLoop()` (`:86-91`) without disposing `source` in `RunAsync`'s `finally` block. Every `BeginLoop()` leaks an undisposed `CancellationTokenSource` (**Improvement 6**).
2. **`post` marshalling (`UpdateCoordinator.cs:14, 120-122, 137-145`):**
   - `Set(state)` mutates `State = state;` (and `CheckOnceAsync` mutates `PendingVersion = version;`) **before** calling `_post(...)` (**Blocker 2**).
   - **Stale `StateChanged` after `Dispose()`:** If `Dispose()` runs on the UI thread, the `if (!_disposed)` check inside `_post` (`UpdateCoordinator.cs:143` and `UnoAppHost.cs:70`) suppresses `StateChanged` on the UI thread. **However**, if `CheckOnceAsync` resumes on a background thread and `Dispose()` runs between line 120 (`if (token.IsCancellationRequested) return;`) and line 122 (`Set(Downloaded)`), the background thread still writes `PendingVersion` and `State = UpdateState.Downloaded` after `Dispose()`, racing with non-volatile `_disposed` and `State`.
   - **Reordering / collapsed states:** Two fast transitions (`Set(Checking)` then `Set(Downloaded)`) mutate `State` to `Downloaded` before the first `_post` callback runs, so subscribers receive two `StateChanged` events both observing `State == Downloaded` and never observing `Checking`.
3. **`InstallerHooks.RemoveStartupEntry` inside Velopack fast callback (`InstallerHooks.cs:1-24`, `Program.cs:35`):**
   - **Time limit:** Single HKCU registry read + delete takes < 1 ms (well inside Velopack's 30 s `OnBeforeUninstallFastCallback` timeout).
   - **`AppLog` before initialization:** Safe. `StartupRegistration` calls `AppLog.Info`/`AppLog.Error`, and `AppLog.Write` (`AppLog.cs:104`) is a silent no-op when `_filePath is null`.
   - **Exceptions:** `StartupRegistration.IsEnabled()` and `Disable()` (`StartupRegistration.cs:36, 62`) already catch `UnauthorizedAccessException | SecurityException | IOException` internally, so `InstallerHooks.cs:20`'s narrow `when` filter is redundant and leaves any other unexpected exception uncaught (causing `VelopackApp.Run()` to exit `-1`, **Improvement 7**).
4. **`SetAutoApplyOnStartup(false)` consequences (`Program.cs:34`, `VelopackUpdateEngine.cs`, `docs/guides/001-install-and-release.md:13`):**
   - An update downloaded in session 1 but not applied at exit (logoff/shutdown, crash, or admin restart) remains in `packages\`.
   - Online + enabled + running > 1 minute: `CheckForUpdatesAsync()` hits GitHub after 1 minute, `DownloadUpdatesAsync()` sees `File.Exists(completeFile)` and returns immediately without re-downloading, and the update is applied on next exit.
   - **Offline, disabled (`UpdateCheckEnabled = false`), or exiting within 60 s:** Because `VelopackUpdateEngine` never checks `UpdateManager.UpdatePendingRestart`, the already-downloaded `.nupkg` in `packages\` is **never discovered, never shown in Settings, and never applied on exit** until the user is online with automatic checks enabled for > 1 minute (**Improvement 10**).
5. **`scripts/release-signed.ps1` guard order, `Fail` inside `try/finally`, `$LASTEXITCODE` after `Push-Location`:**
   - Verified in PowerShell 7: `exit 1` inside `try { ... } finally { Pop-Location }` **does** run `finally { Pop-Location }`, and `$LASTEXITCODE` **is** preserved across `Pop-Location` (so `:155-156` works as intended).
   - **Remaining gaps:** Remote tag guard (`:54-55`) does not compare the remote tag's commit SHA against `$tagged` (**Blocker 3**); credentials are not cleared in a `try/finally` block (**Blocker 4**); `dotnet tool restore` runs while credentials are in `env:` (**Blocker 4**); zip layout check (`:118-120`) still runs after signing (`:104`, **Improvement 9**); 4 `-LiteralPath` sites were missed (**Improvement 8**).
6. **Can `signtool` signing `e_sqlite3.dll` break anything?**
   - **No — safe and beneficial.** Native AOT does not verify `.deps.json` hashes on native DLLs (`e_sqlite3.dll` is loaded via `LoadLibrary`), `publish-uno-aot.ps1` has already completed before signing, `vpk pack` runs after `signtool` so `CodeSign.ShouldSign` skips the already-trusted `e_sqlite3.dll` (no double-signing) and computes `releases.win.json` / delta hashes from the signed file, and both the portable zip and Velopack installer now ship identically signed `e_sqlite3.dll`.

---

## Blockers (Must Fix Before Merge)

### Blocker 1 — `[D]` `docs/guides/001-install-and-release.md:9`
**Literal ASCII `0x0B` (vertical tab) control character corrupts `%LOCALAPPDATA%\velopack` in user-facing documentation.**

Line 9 reads:
```
The installer framework keeps its own small log in `%LOCALAPPDATA% elopack`.
```
The `\v` sequence was interpreted as a vertical tab (`0x0B`) instead of literal `\v`, corrupting the path in the install guide. Replace with `` `%LOCALAPPDATA%\velopack` ``.

### Blocker 2 — `[D]` `src/SmartSnippets.Presentation/Services/UpdateCoordinator.cs:41, 43, 120-122, 137-145`
**`State` and `PendingVersion` are mutated on the calling/background thread before `_post` executes on the UI thread, leaving cross-thread races and post-`Dispose()` state corruption.**

At `UpdateCoordinator.cs:119-145`:
```csharp
var version = await _engine.CheckAndDownloadAsync(token);
if (token.IsCancellationRequested) return;
PendingVersion = version;
Set(version is null ? UpdateState.Idle : UpdateState.Downloaded);
...
private void Set(UpdateState state)
{
    if (State == state) return;
    State = state;
    _post(() =>
    {
        if (!_disposed) StateChanged?.Invoke(this, EventArgs.Empty);
    });
}
```
1. `State`, `PendingVersion`, and `_disposed` are non-volatile and accessed without synchronization across the background completion thread and the UI thread (`StopLoop()`, `Dispose()`, `SettingsViewModel` getters, `UnoAppHost.ExitAsync`).
2. If `Dispose()` runs on the UI thread after line 120 (`if (token.IsCancellationRequested) return;`) and before line 122, the background thread still writes `PendingVersion = version` and `State = UpdateState.Downloaded` after `Dispose()`.
3. Two rapid transitions (`Set(Checking)` then `Set(Downloaded)`) mutate `State` to `Downloaded` before the first `_post` callback runs, so subscribers receive two `StateChanged` invocations both seeing `State == Downloaded` and never observing `Checking`.

**Fix:** Perform the state/version mutation *inside* `_post` (guarded by `if (_disposed || token.IsCancellationRequested) return;` for async completions), so all reads and writes of `State`, `PendingVersion`, `_disposed`, and `StateChanged` are serialized on the UI thread.

### Blocker 3 — `[D]` `scripts/release-signed.ps1:54-55`
**Remote tag guard checks only tag name existence, not that `origin`'s tag points to `$tagged` (`HEAD`).**

At `scripts/release-signed.ps1:54-55`:
```powershell
git -C $repository ls-remote --exit-code --tags origin "refs/tags/$tag" | Out-Null
if ($LASTEXITCODE -ne 0) { Fail "Tag $tag has not been pushed to origin" }
```
If the maintainer re-tags locally (e.g., during the planned `v0.1.0` re-release) and forgets to push the updated tag, `origin` still has the old `refs/tags/v0.1.0` so `ls-remote --exit-code` exits `0`. The script then builds, spends 5 paid Azure Trusted Signing calls, and runs `gh release create $tag ... --verify-tag` (`:152-155`), publishing the new signed binaries onto the **wrong (old) commit** on GitHub.

**Fix:** Resolve the remote tag target commit (`git -C $repository ls-remote --tags origin "refs/tags/$tag" "refs/tags/$tag^{}"`, preferring the `^{}` dereferenced commit for annotated tags) and fail if it does not equal `$tagged`.

### Blocker 4 — `[D]` `scripts/release-signed.ps1:89-144`
**Azure signing credentials are cleared only on the happy path (no `try/finally`), arbitrary `AZURE_*` keys from `.env` are not cleaned up, and `dotnet tool restore` runs while secrets are in `env:`.**

- Lines 90-92 load any `AZURE_[A-Z_]+` variable from `.env` into `env:`, while line 144 clears only the 3 hardcoded names **outside any `try/finally` block**. Any failure between lines 91 and 142 (`signtool` missing, `dotnet tool restore` error, `$dlib` missing, signing failure, `Assert-Signed` failure, zip layout failure, `vpk pack` failure, or any thrown exception) calls `Fail` (`exit 1`) and skips line 144 — leaving Azure service-principal secrets in the caller's PowerShell session.
- Lines 98 and 129 execute `dotnet tool restore` while `AZURE_CLIENT_SECRET` is loaded in `env:`.

**Fix:** Run `dotnet tool restore` and verify `$signtool`/`$dlib` *before* loading `.env`; track every `AZURE_*` variable name loaded from `.env`; wrap the signing + `vpk pack` section in `try { ... } finally { ... }` that removes all loaded `AZURE_*` env vars (and restores `DOTNET_ROLL_FORWARD`).

### Blocker 5 — `[B]` `tests/SmartSnippets.Uno.Tests/Flows/UpdateFlowTests.cs:29-31` and `tests/SmartSnippets.Presentation.Tests/UpdateCoordinatorTests.cs:60-61, 185-198`
**No test verifies that `UpdateCoordinator` actually dispatches `StateChanged` through `post` or suppresses a queued `post` callback after `Dispose()`.**

- Every test in `UpdateCoordinatorTests.cs` uses default `post: null` (inline execution).
- `UpdateFlowTests.cs:29-30` calls `f.Boundary.TickUpdates(); f.Boundary.Drain();` without asserting anything *between* `TickUpdates()` and `Drain()`.
- **Cheapest wrong implementation that passes:** Ignore the `post` parameter in `UpdateCoordinator` completely and invoke `StateChanged?.Invoke(this, EventArgs.Empty)` directly inline (and omit `if (!_disposed)` inside `_post`) — **every single test in both `UpdateCoordinatorTests` and `UpdateFlowTests` still passes!**
- **Fix:** Add a `UpdateCoordinatorTests` test using a manual queue for `post` asserting (1) `StateChanged` does not fire until the posted queue drains, and (2) if `Dispose()` is called while a `post` callback is queued, draining the queue fires `StateChanged` zero times; and in `UpdateFlowTests.DownloadedUpdate_NotifiesTrayOnce...`, assert `f.Boundary.Notices` is empty before `f.Boundary.Drain()`.

---

## Improvements

### Improvement 6 — `[D]` `src/SmartSnippets.Presentation/Services/UpdateCoordinator.cs:79-111`
**`CancellationTokenSource` leak, missing `Downloaded` guard in `BeginLoop()`, and missing post-`previous` cancellation check.**

- `StopLoop()` (`:86-91`) removed `_loop?.Dispose()`, and `RunAsync` never disposes `source` in a `finally` block — leaking every `CancellationTokenSource` allocated by `BeginLoop()` (`:82`). Pass `source` to `RunAsync` and dispose it in `finally` once `RunAsync` exits (so `token.Register` inside `RunAsync` can never hit `ObjectDisposedException`).
- `BeginLoop()` (`:79-84`) does not check `if (State == UpdateState.Downloaded) return;`, so toggling `Enabled` off then on after an update is downloaded spawns an unnecessary 1-minute delay timer that wakes up only to return immediately at `:115, 104`.
- `RunAsync` (`:98-100`) should call `token.ThrowIfCancellationRequested()` after `await previous;` so an already-superseded loop does not call `_delay(_firstDelay, token)`.

### Improvement 7 — `[D]` `src/SmartSnippets.Uno/Services/InstallerHooks.cs:20`
**Redundant narrow catch filter in Velopack uninstall fast callback.**

`StartupRegistration.IsEnabled()` and `Disable()` (`StartupRegistration.cs:36, 62`) already catch `UnauthorizedAccessException`, `SecurityException`, and `IOException`. The identical `when` filter at `InstallerHooks.cs:20` adds no protection and leaves any other unexpected exception uncaught, which causes `VelopackApp.Run()` to abort the uninstall hook with exit code `-1`. Catch `Exception` in `InstallerHooks.RemoveStartupEntry`.

### Improvement 8 — `[A]` `scripts/release-signed.ps1:78, 80, 122, 148`
**`-LiteralPath` fix was applied at 9 sites but missed at 4 sites.**

- **Applied at:** `scripts/release-signed.ps1:87, 90, 100, 101, 113, 135, 140, 146, 152` (in addition to existing `:32, 40, 63, 72, 79`).
- **Missed at:**
  - `scripts/release-signed.ps1:78` (`Get-ChildItem $stage -Filter *.pdb -Recurse`)
  - `scripts/release-signed.ps1:80` (`(Get-Item (Join-Path $stage 'SmartSnippets.exe')).VersionInfo`)
  - `scripts/release-signed.ps1:122` (`(Get-FileHash $zip -Algorithm SHA256)`)
  - `scripts/release-signed.ps1:148` (`((Get-Item $_).Length / 1MB)`)

### Improvement 9 — `[D]` `scripts/release-signed.ps1:46-47, 85, 104, 118-120, 129`
**Guard order and minor script defects.**

- **Stage/zip layout check after signing (`:104` vs `:118-120`):** Validating `$stage` contents (required files present, forbidden files absent) before line 104 prevents spending 2 signatures on a broken stage.
- **`.Trim()` before `$LASTEXITCODE` (`:46-47`):** `(git -C $repository rev-parse HEAD).Trim()` throws a raw null-method exception if `git` produces empty stdout on error, bypassing `Fail`.
- **Duplicate `dotnet tool restore` (`:98` and `:129`):** Runs twice when `!$NoSign`.
- **Cosmetic (`:85`):** Step title still says `Sign SmartSnippets.exe (Azure Trusted Signing)` although it signs both `SmartSnippets.exe` and `e_sqlite3.dll`.

### Improvement 10 — `[C]` `docs/guides/001-install-and-release.md:13`
**Doc claim about re-finding an unapplied download on next start is unsupported offline, when disabled, or within the first minute.**

- Quoted (`docs/guides/001-install-and-release.md:13`): *"an update that was downloaded but not applied at exit is found again on the next start and applied at the next exit."*
- Reality: Because `Program.cs:34` disables startup auto-apply and `VelopackUpdateEngine` never checks `UpdateManager.UpdatePendingRestart` locally, an unapplied `.nupkg` in `packages\` is only re-found if automatic checks are enabled, the machine is online (GitHub API succeeds), and the app stays open past the 1-minute startup delay. Either check `UpdatePendingRestart` locally on startup or qualify the sentence ("when it next checks for updates").

### Improvement 11 — `[C]` `docs/review/018-velopack-installer-review-round1.md:20` and `docs/plan/026-velopack-installer-and-auto-update.md:147`
**Two minor unsupported documentation claims remain.**

- Quoted (`docs/review/018-velopack-installer-review-round1.md:20`): *"`assets.win.json` is still uploaded on purpose (feed metadata)"*
  - Reality: `releases.win.json` is Velopack's update feed. `assets.win.json` is `Velopack.Core.BuildAssets`'s internal CLI handoff file (and still references `PMTLabs.SmartSnippets-win-Portable.zip`, which `scripts/release-signed.ps1:146` excluded from upload).
- Quoted (`docs/plan/026-velopack-installer-and-auto-update.md:147`): *"confirm the measurement build excludes the updater."*
  - Reality: Contradicts the updated line 105 (*"the package is still linked"*); the measurement build skips running the hook/engine, not linking the package.

---

## Oracle Audit of New/Updated Tests in `8451991..HEAD`

*(Blocker 5 covers the missing `post`/dispatcher oracle across `UpdateCoordinatorTests.cs` and `UpdateFlowTests.cs`.)*

| Test (`file:line`) | Classification | Cheapest Wrong Implementation That Still Passes |
|---|---|---|
| `TogglingWhileACheckIsInFlight_NeverRunsTwoChecksAtOnce_AndStaysQuietWhileOff` (`tests/SmartSnippets.Presentation.Tests/UpdateCoordinatorTests.cs:163-182`) | `[B]` | Set `State = UpdateState.Failed` on `gate.SetException(...)` without calling `_logFailure`, or leave `State == Checking` while `Enabled == false` (`updates.State` is never asserted anywhere in the test); also never tests `gate.SetResult("0.1.1")` arriving after `Enabled = false`. |
| `DisposeDuringACheck_RaisesNothingAfterwards` (`tests/SmartSnippets.Presentation.Tests/UpdateCoordinatorTests.cs:185-198`) | `[B]` (**Blocker 5**) | Omit `if (!_disposed)` inside `_post` (`UpdateCoordinator.cs:143`) — passes because the test uses inline `post: null`; also never tests `gate.SetResult("0.1.1")` after `Dispose()` or checks `updates.State`. |
| `ATimeoutThatIsNotOurCancellation_FailsTheCheckAndTheLoopKeepsRetrying` (`tests/SmartSnippets.Presentation.Tests/UpdateCoordinatorTests.cs:148-160`) | `[B]` | Retry after `TimeSpan.Zero` instead of `interval` (`_clock.Spans` not checked) and leave `PendingVersion == null` (`PendingVersion` not checked). |
| `CancelledAdministratorRestart_DoesNotBlockALaterNormalExitFromApplyingTheUpdate` (`tests/SmartSnippets.Uno.Tests/Flows/UpdateFlowTests.cs:89-98`) | `[B]` | Second `ExitAsync()` schedules apply (`Applied == [false]`) and returns early without calling `boundary.Exit()` (`f.Boundary.Exits == 1` is not asserted on line 97). |
| `InstallerThatCannotBeLaunched_DoesNotKeepTheAppFromExiting` (`tests/SmartSnippets.Uno.Tests/Flows/UpdateFlowTests.cs:101-108`) | `[B]` | `ExitAsync` catches the `ScheduleApplyOnExit` exception and calls `boundary.Exit()` while skipping `ReleaseResources()` (`TrayDisposals`, `MessageDisposals`, `Main.Disposals` are not asserted). |
| `VelopackEngine_ReadsInstalledStateFromTheManager` (`tests/SmartSnippets.Uno.Tests/Flows/UpdateFlowTests.cs:152-157`) | `[B]` | `VelopackUpdateEngine.CheckAndDownloadAsync` (`VelopackUpdateEngine.cs:31-47`) — including the round 1 fixes for `ThrowIfCancellationRequested()` and `_pending = null` — is completely untested (`CheckAndDownloadAsync` is never called by any test). |
| `VelopackEngine_ApplyWithNothingDownloadedDoesNothing` (`tests/SmartSnippets.Uno.Tests/Flows/UpdateFlowTests.cs:160-166`) | `[B]` | Empty `ScheduleApplyOnExit(bool restart) { }` (no test covers the non-null `_pending` apply path). |
| `UninstallHook_RemovesTheStartupEntryOnlyWhenItPointsAtThisExecutable` (`tests/SmartSnippets.Uno.Tests/Flows/UpdateFlowTests.cs:169-181`) | `[B]` | Remove the `try/catch` in `InstallerHooks.RemoveStartupEntry` completely (no test makes `read`/`delete` throw an exception). |

---

## IS THIS BRANCH READY TO MERGE?

**No — Request Changes.**

- **Blockers (5):**
  1. `[D]` `docs/guides/001-install-and-release.md:9` — Literal `0x0B` vertical tab corrupts `%LOCALAPPDATA%\velopack` into `%LOCALAPPDATA%<0x0B>elopack`.
  2. `[D]` `src/SmartSnippets.Presentation/Services/UpdateCoordinator.cs:41, 43, 120-122, 137-145` — `State` and `PendingVersion` are mutated on the background/calling thread before `_post` runs on the UI thread (cross-thread data race, post-`Dispose()` overwrite window, collapsed/duplicated `StateChanged` events).
  3. `[D]` `scripts/release-signed.ps1:54-55` — Remote tag check verifies only tag existence, not that `origin`'s tag points to `$tagged` (`HEAD`), allowing a locally re-tagged release to burn 5 paid signatures and publish against an old commit.
  4. `[D]` `scripts/release-signed.ps1:89-144` — Azure credentials are cleared only on the happy path (no `try/finally`), extra `AZURE_*` keys from `.env` are never cleared, and `dotnet tool restore` (`:98, 129`) runs while secrets are in `env:`.
  5. `[B]` `tests/SmartSnippets.Uno.Tests/Flows/UpdateFlowTests.cs:29-31` & `tests/SmartSnippets.Presentation.Tests/UpdateCoordinatorTests.cs:60-61, 185-198` — No test verifies that `UpdateCoordinator` actually dispatches through `post` or suppresses queued `post` callbacks after `Dispose()` (dropping `_post` passes all tests).
- **Improvements (6 + remaining oracle hardening):**
  - `[D]` Dispose `CancellationTokenSource` in `UpdateCoordinator.RunAsync` `finally`, short-circuit `BeginLoop()` when `State == UpdateState.Downloaded`, and check `token.ThrowIfCancellationRequested()` after `await previous;` (`UpdateCoordinator.cs:79-111`).
  - `[D]` Catch `Exception` in `InstallerHooks.RemoveStartupEntry` (`InstallerHooks.cs:20`) instead of a redundant 3-exception filter.
  - `[A]` Add `-LiteralPath` to the 4 missed sites in `scripts/release-signed.ps1:78, 80, 122, 148`.
  - `[D]` Validate stage layout before spending signatures (`scripts/release-signed.ps1:104, 118-120`), check `$LASTEXITCODE` before `.Trim()` (`:46-47`), avoid duplicate `dotnet tool restore` (`:98, 129`), and update step title (`:85`).
  - `[C]` Qualify `docs/guides/001-install-and-release.md:13` for offline/disabled/1-minute delay (or check `UpdatePendingRestart` locally), and fix the `assets.win.json` / `docs/plan/026:147` wording (`docs/review/018:20`, `docs/plan/026:147`).
  - `[B]` Strengthen the remaining new test oracles (state/result assertions in `TogglingWhileACheckIsInFlight`, disposal assertions in `InstallerThatCannotBeLaunched`, exit count in `CancelledAdministratorRestart`, exception handling in `UninstallHook`, and direct coverage of `VelopackUpdateEngine.CheckAndDownloadAsync`).

REVIEW-COMPLETE 026-r2