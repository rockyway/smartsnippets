# 027 — Direct shortcuts for snippets

**Status:** Complete (2026-12-17)
**Size:** L
**UI:** mockup approved in chat, https://claude.ai/artifact/DXVETj8gPqLYHAQy5FNPnK

## Requirement (confirmed)
Each snippet may have one global key combination that pastes it into the focused textbox without opening a window.
Set or clear it in both editors; show it on rows in both lists; include it in native export/import.
Password snippets are treated like any other, with no warning.

Rules: needs Ctrl, Alt or Win; Ctrl+A/C/V/X/Z refused; unique across snippets, popup hotkey and other apps.
A successful paste is silent and counts as a use; a failed one pastes nothing and shows a tray notification.
Nothing happens while the popup is open or a Smart Snippets window has focus.
Import drops conflicting or invalid shortcuts and reports the count; duplicates leave the existing snippet unchanged.

Acceptance: survives restart; inserts with modifiers still held; clipboard restored; conflicts unsavable;
change/clear/delete immediate; rows current; export/import round trip; failure notifies and records no use.

## Design
- Core: `Snippet.Shortcut`, migration 4 (`snippets.shortcut`, unique when set), store validation, porting field.
- Presentation: `SnippetShortcutService` owns registrations (delegates to the OS), follows `store.Changed`,
  and validates editor input. A focused recorder receives combinations that are already registered.
- Uno: `WM_HOTKEY` id routes to popup or snippet; the host captures the target and calls the existing
  `DesktopInsertionCoordinator.InsertAsync`. No second insertion path.

## Verification
Final pass only: three test projects in sequence, strict AOT publish, then a short live check.

Result 2026-12-17: Core 476, Presentation 675 and Uno 190 tests passed; the AOT artifact gate passed.
The user tried the builds and asked for these changes, now included: a visible listening state that takes one
click, the hint moved to an info icon, a narrower folder dropdown, rejected shortcuts kept out of the box with a
clearer message, a readable badge on selected rows, and the right-clicked row staying highlighted.
Not done: independent review.
Rollback: an older build refuses the migrated database; restore the automatic pre-upgrade backup.
