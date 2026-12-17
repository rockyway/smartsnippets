# Install and release Smart Snippets

## Install

**Installer (recommended).** Download `PMTLabs.SmartSnippets-win-Setup.exe` from the latest release and run it. It installs for your account only, so there is no administrator prompt, and it adds a Start menu entry and an Apps & Features entry. The app files live in `%LOCALAPPDATA%\PMTLabs.SmartSnippets\current`. Both `Setup.exe` and `SmartSnippets.exe` are signed by PMT Labs LLC; check the Digital Signatures tab in the file's Properties.

**Portable zip.** Download `SmartSnippets-win-x64-<version>.zip` and its `.sha256` file, compare `(Get-FileHash .\SmartSnippets-win-x64-<version>.zip -Algorithm SHA256).Hash` with the hash in the asset, then run `Expand-Archive .\SmartSnippets-win-x64-<version>.zip -DestinationPath "$env:LOCALAPPDATA\Programs" -Force`. In Explorer, **Extract All** proposes a folder named after the zip; change it to `%LOCALAPPDATA%\Programs` or you get an extra level. A zip copy never updates itself.

Data, settings and logs stay in `%LOCALAPPDATA%\SmartSnippets`, outside either install, and are shared by both. The installer framework keeps its own small log in `%LOCALAPPDATA%\velopack`. Run one copy at a time. If you move from the zip to the installer, start the installed app once: it points Start at login at the installed copy. Then delete the old zip folder, and the old `SmartSnippets.App.exe` if you still have it, and recreate any shortcuts or taskbar pins.

## Updates

An installed copy looks for a newer release on GitHub a minute after it starts and every six hours after that, and downloads it in the background. It never restarts a running app on its own. A tray notice says the update is ready; **Restart to update** in Settings applies it right away. Otherwise it is applied when you exit the app, or at the next start if the app was ended without exiting (for example by signing out or shutting down Windows). An app started in the background stays in the tray after that update. If an editor has unsaved changes, Exit and Restart to update ask whether to save first, as they always did. Copies older than 0.2.2 apply a downloaded update only on Exit or Restart to update, so update them once that way.

Updating needs a request to GitHub, the only network use the app has. The request carries no snippets or personal data. Turn **Check for updates automatically** off in Settings to stop it. A zip copy shows no update controls.

## Uninstall

Installed copy: use Apps & Features, or run `%LOCALAPPDATA%\PMTLabs.SmartSnippets\Update.exe uninstall`. Zip copy: turn off Start at login in Settings, Exit from the tray, and delete the folder. Neither removes `%LOCALAPPDATA%\SmartSnippets`; delete that folder too if you want your data and logs gone.

## Password snippets

Tick **Password** in the snippet editor to store a snippet's content encrypted with your Windows account (DPAPI). Labels, folders and tags stay unencrypted, and a password snippet needs a label you type yourself.

- Lists, hover and keyboard previews show a fixed mask. Search matches the label, folder and tags, not the password.
- JSON export leaves password snippets out and says how many it skipped.
- Pasting and the explicit **Copy** action still use the real text, so the target app and the clipboard briefly see it.
- The encrypted content can only be read by the same Windows account. A database copied to another account or PC opens with an error, and passwords are lost if that account's keys are lost.
- Encryption does not remove plaintext from earlier exports, backups (including the automatic pre-upgrade backup) or old disk data.
- Multiline passwords can't be edited while masked: untick **Password**, edit, then tick it again before saving. Pasting into the password box replaces the whole password, and multiline paste is refused.

## Build from source

Run `pwsh -NoProfile -File scripts/publish-uno-aot.ps1` from the repository root on Windows x64. The script selects the Uno-pinned SDK, performs fresh strict Native AOT/SQLite/zero-warning checks and writes the complete app to `publish/`. It never launches the app. See [the root README](../../README.md) for sequential test commands and prerequisites.

## Maintainers

Releases are built and signed on the maintainer's PC so the Azure Trusted Signing credentials never reach GitHub. Only tag a green main commit after explicit approval. A `v*` tag push runs the **Release gate** workflow (tests, strict AOT publish, version stamp); it publishes nothing.

1. Tag the commit and push the tag: `git tag -a v<version> -m "Smart Snippets <version>"`, then `git push origin v<version>`.
2. Write the release notes to a Markdown file.
3. From the repository root, check the build without signing or publishing: `pwsh -NoProfile -File scripts/release-signed.ps1 -Version <version> -NoSign -NotesFile <notes.md>`. Output goes to `release-out/<version>`.
4. Build, sign and publish: `pwsh -NoProfile -File scripts/release-signed.ps1 -Version <version> -NotesFile <notes.md> -Publish`. The script refuses to publish unless HEAD is the tagged commit, the tree is clean and the release does not exist yet.

The script signs `SmartSnippets.exe` and `e_sqlite3.dll` itself; `vpk` then signs whatever else in the package is still unsigned (`Setup.exe` and the installer's helper executables), and the Windows runtime DLLs arrive signed by their vendors. It writes the signed zip and its `.sha256`, packs the Velopack installer and update feed with the `vpk` version pinned in `dotnet-tools.json`, and uploads everything with `gh`. It reads the signing inputs from `-SigningDir` (default: the `signing` folder of the rephlo-desktop checkout) and never prints them. It builds from the output folder of the validated AOT build, so a running copy of `publish/SmartSnippets.exe` does not block it.

Keep prereleases for history unless the user decides otherwise. See the [upgrade runbook](003-release-upgrade-runbook.md) for the version-aware upgrade test. To re-release a version that nobody has installed, delete the GitHub release and the tag (local and remote) first, then repeat the steps.
