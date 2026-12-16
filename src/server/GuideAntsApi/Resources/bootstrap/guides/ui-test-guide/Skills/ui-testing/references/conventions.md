# Shared conventions

One page covering the UI patterns that repeat across screens, so the area files can state a control in one row instead of re-explaining the mechanism each time. Read this once per session alongside the area file you need.

## Locators

Prefer `snapshot()` refs. When you must address a control from a reference row, the client provides stable attributes:

| Attribute | Coverage | How to use |
|---|---|---|
| `data-tour-id` | 164 distinct values across 72 components — broadest stable hook in the client | `snapshot(include='[data-tour-id="home.quick-start"]')` |
| `data-testid` | Sparse — mostly host-mount, MCP panel, and the confirm button | same idea, far fewer targets |
| `role`/accessible name | good for dialogs (`role="dialog"`), tabs (`role="tab"`), alerts (`role="alert"`) | `get_text(role='alert')` |

Two traps, both observed in real runs:

- **Tabs are often plain `<button>`s, not `role="tab"`.** Guides dashboard tabs and Settings tabs are buttons; asking for `role=tab` returns `BLOCKED / target-not-found`. Use the tour-id or the visible text.
- **Icon-only controls have phrase names, not visible text** ("Open Settings", "Start tour", "More actions"). A `⋯` label is *not* unique — the overflow button appears once per card on a grid page, so act by ref.

## Roles and what a role can't do

`canEdit()` = Admin or Contributor (`contexts/ProjectContext.tsx:190`); `isOwner()` = Admin only (`:191`). Route guards are in `routes.md`. Within a page the usual pattern is `{canEdit() && <button …>}` — the control is **absent**, not disabled.

**Rendered-but-inert** is a separate, deliberate pattern you must not report as a bug and must not "fix":

| Case | What the UI does | Why |
|---|---|---|
| Assistant selector in a conversation header | shown to a Reader with `disabled={!canEdit}` | discoverability |
| Project row context menu (Edit / Copy / Delete) | menu is rendered to **all** roles; `isUserOwner()` always returns `true` in `pages/Projects.tsx:144` | server rejects a Reader's mutation |
| Quick Start (Home) | rendered to a Reader but disabled with the tooltip "Quick Start is disabled for Reader accounts" | discoverability |

So for a Reader, the assertable fact is *the mutation does not succeed* or *the control is disabled*, not *the control is missing*. State which one the check claims.

## Confirm and unsaved dialogs

`ConfirmationDialog` (`components/common/ConfirmationDialog.tsx`) is the app-wide pattern:

- `role="dialog"`, `<h2>` title, message paragraph, optional custom body.
- Footer: **Cancel** (default `cancelText='Cancel'`) and the confirm button carrying `data-testid="confirm"` and `confirmText` — the text is per-call ("Delete", "Approve", "Undo Last Turn"), default `'Confirm'`.
- While the action runs the confirm label becomes `<confirmText>ing…` and both buttons are disabled.
- **Escape closes** it (unless `isLoading`), **Enter confirms** it (unless focus is already on a button or `confirmDisabled`). The confirm button takes focus ~50 ms after open — act before that and Enter may hit the wrong target.
- Backdrop does **not** close it.

Unsaved-work dialog (guide/assistant editor) uses the same component: title **"Unsaved Changes"**, message "You have unsaved changes that will be lost if you leave. Are you sure you want to continue?" (`BaseEntityEditor.tsx:1347-1348`).

## Context menus (right-click / `⋯`)

Client-rendered menus (`FolderTree`, `NotebookFolderTree`, `Projects`, sidebar sections), not native. Behaviours that matter to a test:

- Opened at the cursor, portalled to `document.body` under `[data-context-menu]`; the trigger is `[data-menu-trigger]`.
- **Closes on Escape** and on any click outside the menu or trigger (`pages/Projects.tsx:65-87`). A click that lands elsewhere is silently a *close*, not a miss — re-snapshot before concluding a menu item is missing.
- Menu contents depend on selection count. Multi-select item text interpolates the count, so assert the **word**, never a literal number (exact strings are in `project.md` and `notebook.md`).

## What the tester can and cannot do

Its tool set is fixed: `session_start` `session_status` `session_stop` `login` `navigate` `wait_for` `snapshot` `get_text` `get_attribute` `list_options` `get_console_errors` `click` `type_text` `press_key` `select_option` `hover` `scroll` `screenshot` `write_file`. There is no drag, no file-chooser, no camera/microphone, and no general code execution beyond the run-scoped file tool — and **no file reading at all**: the tester cannot read any file in the run directory, not the guide’s and not its own.

- **`press_key` takes one key** (`key`: "Key name, e.g. Enter, Escape, Tab, ArrowDown"). There is no modifier argument, so **multi-key chords (`Ctrl+A`, `Shift+↓`) cannot be expressed**, and neither can drag-and-drop. The sidebar implements them for a real user (`hooks/useListKeyboardNavigation.ts`, `hooks/useSidebarKeyboardShortcuts.ts`) — record a check that needs one as **BLOCKED, cause `capability-not-available`** (a cause this reference assigns; not a string the tool emits) — not a FAIL, and never faked with a click.
- **File pickers are OS-native and undrivable**: Export zip, Import zip, Upload Files, Download. Same for camera capture and microphone recording. The *menu item that opens* the picker is testable; what happens after it is not.

**The run-file mailbox (one-way).** `write_file` is the tester’s only file tool and it is **confined to the active run’s directory** (absolute paths and `..` are rejected as `bad-path`); `content` is capped at 1 MB. The tester may write its own notes into the run directory but **cannot read them back**, and cannot read any of the guide’s files — the guide inspects what the tester wrote with its own tools. It reaches only the run’s own state — never the product, never another run, never a credential.

## Toasts and inline errors

Toasts are transient and portalled; **a toast is not a stable assertion target** — it can expire between the action and the screenshot. Prefer the persistent surface: a `role="alert"` panel (login, CLI authorize), an inline field error, or the changed list/card state. If the only observable was a toast, capture it immediately after the action and say so in `observed`.

## Latency and settle

SPA views settle after the action; `snapshot` taken too early shows the previous state. Actions accept `settle_ms`; `wait_for` accepts `selector | url_contains | text | network_idle`. A timeout is a finding, never a reason to proceed: `wait-timed-out` means the promised state never appeared.

## Evidence path shape

Every action tool writes a numbered PNG and returns its path. When a run is active (`session_start` creates one and returns its `run_id`), screenshots land under **`runs/<run-id>/evidence/NNN_*.png`** and are notebook-root relative — e.g. `runs/20261125-214012/evidence/001_login_login-form.png`. Cite exactly the string the tool returned, never rename it and never reconstruct it from a pattern; the run id comes back from `session_start` / `session_status`, so you have it in the run.

## BLOCKED codes, and who caused them

The tool answers `status: OK | BLOCKED | ERROR` with a machine `code`. The table below is the set the **live tester** actually emits (checked against its source by `verify_refs.py --tester`); an unfamiliar code means you are reading a message, not a code.

| Code | Meaning | Yours or the product's? |
|---|---|---|
| `stale-ref` | page changed since the snapshot | **yours** — re-snapshot and continue |
| `target-not-found` | no element matched the ref/role/name/text/testid/label | usually **yours** (bad locator guess) — re-express via `data-tour-id`. Read it as the product's only after you confirmed the control should exist |
| `ambiguous-ref` / `ambiguous-target` | several elements matched; the tool refuses to pick | **yours** — use a ref or `nth` |
| `wait-timed-out` | `wait_for` deadline passed with the condition unmet | **the product's** |
| `wait-selector-missing` | `navigate` loaded the page but its `wait_for` selector never appeared | usually **yours** — you passed prose where a CSS selector was required |
| `login-rejected` | the app refused the credentials | **the product's** |
| `option-not-found` | the requested select/listbox option is absent | **the product's** |
| `element-covered` / `element-hidden` / `element-offscreen` | the control exists but a user cannot reach it | **the product's** — this is a finding |
| `screenshot-failed` | capture itself failed | **yours** — retry, then record if it persists |
| `browser-unreachable` | Chromium not reachable over CDP | **yours** — `session_start`, continue |
| `browser-failed-to-start` | the browser process died at launch | **yours** — `session_start` again |
| `no-target` | an action tool was given no ref/role/text/testid/label | **yours** — target something |
| `bad-ref` | a ref could not be turned into a locator | **yours** — re-snapshot |
| `no-url` | `navigate` with no url | **yours** — supply the url |
| `no-value` | `wait_for` with no value | **yours** — supply the value |
| `no-path` / `bad-path` | `write_file` missing a path, or a path that escapes the run dir | **yours** — use a run-relative path |

`ERROR` is a different status and never a verdict. Observed in a real run: `tool-error — NO_SESSION` (several tools issued in parallel against one CDP connection — issue them serially), `tool-error` on an unsupported CSS token, and `tool-error — name 'name' is not defined`. Retry once; if it persists, the check is BLOCKED with the message quoted.

Fixing your own machinery is required, not a workaround. The distinction to keep: **if changing what you do would change what a user experienced, you are working around the product** — stop and record it.

## Uncertainty to record, not resolve

Anything you could not observe goes in `observed` as "not observable: <reason>". Do not fill a gap from general knowledge about how apps usually behave, and do not treat a server response, a database row, or a console message as a substitute for what the screen shows.
