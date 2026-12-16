# Notebook workspace — `/projects/:projectId/notebooks/:notebookId`

The largest surface in the app: layout header, sidebar (Conversations + Files), the chat main pane, the Admin service toolbar, and the file preview. Guards: `routes.md`. Locators and dialogs: `conventions.md`.

## Layout header (`components/layouts/NotebookLayout.tsx`)

Guide flyout, **Edit Notebook** (`aria-label`/`title="Edit Notebook"`, only when `canEdit && onEdit` → A/C), **Back to Project** (`aria-label`/`title="Back to Project"`, all roles), Home, Guides (A only), Settings, user menu, Tour (`:103-128`). The **service toolbar** is passed into the header's centre column by `pages/NotebookDetails.tsx` and rendered only for an authenticated Admin (`:45-46,1398`).

## Sidebar (`components/notebook/sidebar/NotebookSidebar.tsx`)

Search box and the "No results found for …" fallback work exactly as in the project sidebar (`project.md`). **Links is `{false && …}` here too** (`:988-991`).

| Section | Header actions | Src |
|---|---|---|
| **Conversations** (`notebook.sidebar.conversations`) | **Recent** (`title="Sort by last activity"`, `:899`), **A-Z** (`title="Sort alphabetically"`, `:912`), **+** → Create Conversation dialog (A/C) | `:880-946` |
| **Files** (`notebook.sidebar.files`) | chevron, upload (A/C) | `:949-986` |

**Create Conversation dialog** (`dialogs/CreateConversationDialog.tsx`): heading **"Create Conversation"** (`:70`), one field `placeholder="Enter conversation title"` (`:81`), **Cancel** (`:92`) and **Create** ("Creating…" while submitting, `:99`).

Conversation context menu (single, only when `canEdit`): **Copy**, **Save Conversation** (exports markdown), **Rename**, **Delete**; multi-select renders `Delete {selectedCount} Conversations` (`NotebookSidebar.tsx:1116`) — the count is interpolated, so assert the words **Delete** and **Conversations**, never a literal number. Deletions route through a dialog titled **"Confirm Deletion"** (`NotebookSidebar.tsx:1128,1137`). Keyboard: `Delete`, `F2`, `Ctrl/Cmd+A`, `Escape`.

### Files tree (`components/notebook/sidebar/NotebookFolderTree.tsx`)

Same shape as the project tree (`project.md`) plus notebook-specific items: **Preview** (`NotebookFolderTree.tsx:1325`), **Publish to Project** (`dialogs/PublishToProjectDialog.tsx`), **Set as Notebook Home Page** / **Clear as Home Page**, and **Delete** / **Delete on host** (the label changes on a host-mapped path).

Admin-only, on the notebook root folder: **Map host folder here** (`NotebookFolderTree.tsx:1037`, opens `dialogs/MapHostFolderDialog`), **Check mapped folders** (`:1047`). On a mount root: **Remove mapped folder** (`:1065`), **Show apply command** (`:1075`), **Show remove command** (`:1085`).

**Linked/mounted files and folders are read-only by design**: Rename, New Markdown, Create Subfolder, Upload and Delete are suppressed on linked paths, and a read-only notice is shown instead. Their absence is correct behaviour, not a defect.

## Chat main pane

Tour-id anchors: `conversation.header`, `conversation.messages`, `conversation.editor`, plus two banners — **`conversation.no-model-warning`** (amber) and **`conversation.error`** (red) (`components/notebook/conversations/ConversationPanel.tsx:68-84`). A run that shows the no-model warning is blocked from sending, and that banner is the evidence — record it as `BLOCKED / precondition-unavailable`.

| Control | Locator | Roles | Src |
|---|---|---|---|
| **Stop** | `title` "Stop generation" → **"Stopping…"** while cancelling; label **Stop** | all | `ConversationHeader.tsx:60,87` |
| **New conversation** | `aria-label`/`title="New conversation"` | A/C, mobile header | `:96-97` |
| Assistant selector | `[data-tour-id=conversation.assistant.selector]` → `…selector.dropdown` | **rendered to Readers with `disabled={!canEdit}`** | `:106-112` |
| Composer | `aria-label="Compose message"`, `placeholder="Write your message…"`; wrapped in `[data-tour-id=conversation.editor]` (`CellList.tsx:1037`) | A/C | `DraftUserCell.tsx:703,727` |
| Send | hint chip **"Ctrl+Enter to send"**; while sending the row shows **"Sending…"** | A/C | `:933,999` |
| Thinking-level toggle | hint chip rendered as `<kbd>Ctrl+\`</kbd> to set thinking` — **two elements**, so `get_text` on the chip and on the sentence return different strings; also `aria-label="Clear thinking level"` | A/C | `DraftUserCell.tsx:755,926,941` |
| **Take photo** | `aria-label`/`title="Take photo"` | A/C | `:968-969` |
| Attachment chips | click to preview; **×** removes a pending one | all / A/C | `:890,900` |

**Sending a message is a real model call.** It needs a configured chat model and a ready runtime; the reply streams, so re-snapshot before reading cells and use `wait_for` rather than assuming the answer has landed. A Reader has no composer at all — assert absence, not an error.

**Sent user message** (`UserCell.tsx`): `aria-label="User message"`; attachment chip `title="Click to preview <file>"`; **Full screen** / **Exit full screen** (`UserCell.tsx:155-156,66-67`); **Undo last turn** (`aria-label`/`title`, `UserCell.tsx:165-166`) opening a confirm whose confirm label is "Undo Last Turn". Undo rewrites conversation history — only against a fixture conversation the goal names.

**Assistant message** (`AssistantCell.tsx`): `aria-label="Assistant message"` (`AssistantCell.tsx:454`); **Save to notebook** (`:525-526`, → `SaveAssistantContentDialog`); **Edit message** (`:431-432` — only when not streaming, **only on the last message**, and only with `canEdit`); **Copy to clipboard**; **View original assistant response** (`:464`) with a **Close** (`:323-324`) and a **Show diff** toggle; file pills for created/modified files (click → preview); collapsible tool-call rows and workflow sections.

## Admin service toolbar (`components/notebook/header-toolbar/NotebookServiceToolbar.tsx`)

Buttons, verbatim (`:174-189`): **Chat**, **Image generation**, **Speech synthesis (TTS)**, **Speech transcription (ASR)** — each `aria-label` = its label (`:213`), plus **Refresh toolbar** (`aria-label`/`title`, `:233-234,309-310`). Tooltips carry live status, e.g. `Chat: <model> — <status>` or `Chat — <status>` (`:165-166`), so the button's own tooltip is a legitimate read of what the runtime is doing.

Panels offer model pickers, **Load model** / **Unload** (unload asks a confirm titled **"Turn off local chat runtime?"**, `:276,324`) and **Open Settings** → `/settings`. Escape closes an open panel. Loading a model can take minutes — `wait_for` with a generous timeout, and a timeout is a finding about the runtime, not about the control.

## File preview (`components/notebook/content/FilePreviewOverlay.tsx`, also a route)

As an overlay from the Files tree, or as the standalone route `…/files/preview?path=…` (`pages/FilePreviewPage.tsx`, which re-reads `?path` so navigating to another file updates the URL). Regions: `file-preview.header`, `file-preview.controls`, `file-preview.tabs`, `file-preview.content` (`:1243,1247,1314,1352`).

| Control | Locator | Src |
|---|---|---|
| Edit | `aria-label="Edit markdown"` or **"Edit text"** depending on the file type | `:1253,1264` |
| **Open in new window** | `aria-label="Open in new window"` | `FilePreviewOverlay.tsx:1274` |
| **Download** | `aria-label="Download"` (picker-bound, `conventions.md`) | `FilePreviewOverlay.tsx:1284` |
| Full screen | toggle, `setIsFullScreen(!isFullScreen)` | `FilePreviewOverlay.tsx:1291` |
| **Close** | `aria-label="Close"`; backdrop click and Escape also close it when not editing | `:1303,1235` |
| Tabs (`file-preview.tabs`) | **"Original Content"** and a markdown tab carrying a **status chip** whose text is the extraction status (`Completed` / `Processing` / `Failed`); the markdown tab is **disabled until extraction completes** | `:1314-1348` |

The disabled-until-extracted markdown tab is the single most common false FAIL on this screen: the tab is *present and disabled*, and the status chip says why. Assert `disabled` + chip text; do not report the tab as broken.

Note the label difference between surfaces: the project content pane and this overlay both say **"Original Content"**, while older notes say "Original". Cite the rendered text, not the paraphrase.

## Provenance

Derived from `src/client/src/pages/{NotebookDetails,FilePreviewPage}.tsx`, `components/layouts/{NotebookLayout,SidebarContainer}.tsx`, `components/notebook/sidebar/{NotebookSidebar,NotebookFolderTree}.tsx`, `components/notebook/dialogs/{CreateConversationDialog,PublishToProjectDialog,SaveAssistantContentDialog,MapHostFolderDialog}.tsx`, `components/notebook/conversations/{ConversationPanel,ConversationHeader,DraftUserCell,UserCell,AssistantCell}.tsx`, `components/notebook/header-toolbar/NotebookServiceToolbar.tsx`, `components/notebook/content/FilePreviewOverlay.tsx`. Verified against the client code on 2026-11-19.
