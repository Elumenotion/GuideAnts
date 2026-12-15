# Project workspace — `/projects/:projectId`

Layout, sidebar, and the content pane that changes with what is selected in the sidebar. Guards: `routes.md`. Locators, context-menu and dialog behaviour: `conventions.md`.

## Layout header (`components/layouts/ProjectLayout.tsx`)

Title `<h1>` = project name, optional subtitle, and "Created on <date>" beneath (`:74-80`). Header actions: Guide flyout, **Edit Project** (`aria-label`/`title` = `editButtonLabel`, default "Edit Project", **only when `canEdit && onEdit`** — A/C only), Home, Guides (A only), Settings, user menu, Tour (`:75-95`). Mobile renders a hamburger (`aria-label="Toggle sidebar"`); that control is hidden at `md:` widths and above, so a desktop run will not find it.

The Guides dashboard reuses this layout with `canEdit={false}`, which is why the pencil is absent there by design (`pages/GuidesDashboard.tsx:871`).

## Sidebar (`components/project/sidebar/ProjectSidebar.tsx`)

Search box `placeholder="Search notebooks, files, links, collaborators…"` (`ProjectSidebar.tsx:999`) with a `×` clear button that appears **only once text is entered** (`:1013-1022`). Typing filters the sections; when nothing matches, the sidebar renders **"No results found for "<term>""** plus "Try searching for notebooks, files, links, or collaborators" (`:1037-1041`) — that pair distinguishes a filter miss from an empty project.

| Section | Visible to | Header actions | Src |
|---|---|---|---|
| **Notebooks** (`sidebar.section.notebooks`) | all | **Recent** (`title="Sort by last activity"`), **A-Z** (`title="Sort alphabetically"`), **+** add (A/C) | `ProjectSidebar.tsx:1045-1112` |
| **Files** (`sidebar.section.files`) | all | chevron, **Upload** (A/C) → Upload Files dialog | `:1114-1187` |
| **Links** | **nobody** — wrapped in `{false && …}` | — | `:1189-1226` |
| **Job Schedule** (`sidebar.section.jobSchedule`) | **A only** (`isCurrentUserOwner`) | **+** → Create/Edit Scheduled Job dialog; empty text **"No scheduled jobs yet."**; each row shows name, schedule summary, and **"Disabled"** when off | `:1230-1274` |
| **Guide Authorization** | **A only, and only when templates exist** | — | `:1277-1295` |
| **Guides** button (`sidebar.section.guides`) | **A only** | navigates to `/projects/:id/guides` | `:1298-1312` |

The prop is `isCurrentUserOwner={isOwner()}` (`pages/ProjectDetails.tsx:917`) and `isOwner()` is *Admin role*, not per-project ownership (`contexts/ProjectContext.tsx:191`).

**Links is dead UI.** It is compiled out, so "the Links section is missing" is intended behaviour — never a finding. Same for Artifacts (no sidebar entry).

### Notebooks list

Single click **selects**; double-click (or mobile tap) **navigates** to the notebook. A test that clicks once and expects navigation will read a false FAIL — use `click(double=true)` or two calls, and note which the check claims. Right-click opens the context menu (Copy / Rename / Delete for one selection). Multi-select renders `Delete {selectedCount} Notebooks` (`ProjectSidebar.tsx:1406`) — the count is interpolated, so assert the words **Delete** and **Notebooks**, never a literal number. Keyboard on the focused list: `↑/↓`, `Home/End`, `Enter`, `Space`, `Shift+↑/↓`, `Delete`, `F2`, `Ctrl/Cmd+A`, `Escape` (`hooks/useListKeyboardNavigation.ts`) — chords are not drivable by the tester (`conventions.md`).

**Create notebook dialog** (`components/project/dialogs/CreateNotebookDialog.tsx`): heading **"New Notebook"**, or **"Create Notebook from Files"** when opened from a file selection (`:184-185`, which then shows "<file> will be copied to the new notebook" / "N files will be copied to the new notebook", `:211-212`). Fields: title `placeholder="Enter notebook title"` (`:230`), description `placeholder="Describe what this notebook will be used for…"` (`:245`), **Pick a Guide** with search `placeholder="Search guides by title or description"` (`aria-label="Search guides"`, `:263-265`), a sort select (`aria-label="Sort guides"`, `:275`), and a template list rendered as `role="radiogroup"` `aria-label="Guide templates"` (`:284`). Buttons **Cancel** and **Create** ("Creating…", or "Creating & Copying…" from files) (`:344-351`).

### Files tree (`components/project/sidebar/FolderTree.tsx`)

Folder row: chevron expand/collapse, click to select; on hover with `canEdit`, **+** (subfolder) and **↑** (upload into that folder).

| Context menu | Items | Src |
|---|---|---|
| Folder, single | **Rename**, **New Markdown File**, **Create Subfolder**, **Upload Files**, **Delete** | `FolderTree.tsx:1171-1186` |
| File, single | **Edit** (markdown only), **Rename**, **Download**, **Delete** | `FolderTree.tsx:1258-1272` |
| Multi-select (files/folders) | `Create Notebook from {selectedCount} Files`, `Download {selectedCount} Items`, `Copy {selectedCount} Paths`, `Delete {selectedCount} Items` | `FolderTree.tsx:1145,1151,1157,1209` |

**Folder Delete is rendered disabled when the folder has children** (`disabled={hasChildren}`, greyed `opacity-50 cursor-not-allowed`, `FolderTree.tsx:1186`). That is a correct observation of intended behaviour: assert `disabled` via `get_attribute`, and do not report the greyed item as a defect. **Edit appears only for markdown files**, so its absence on a PDF is also intended.

Inline rename replaces the label with an input; it commits on blur or Enter and is cancelled by Escape. Keyboard: `Delete`, `F2`, `Ctrl/Cmd+A/C/V`, `Escape` (`hooks/useSidebarKeyboardShortcuts.ts`).

## Content pane — what renders depends on the selection (`pages/ProjectDetails.tsx`)

| Selection | Renders | Notes |
|---|---|---|
| nothing | the project **home page** markdown | defaults to `homePageContentFileId` (`:324-325`); the header is hidden when that file is the auto-home (`:807`) |
| content file | `ContentFileContent` | |
| link | `LinkContent` | reachable only if a link already exists (Links UI is hidden) |
| Guide Authorization template | `ProjectGuideAuthContent` (`:840`) | Admin only |
| artifact | `ArtifactContent` | placeholder UI, limited implementation |

**Content file view** (`components/project/content/ContentFileContent.tsx`): **Edit** (`title="Edit"`, `:492,503`), **Download** (`:517`, label flips to "Downloading…" while in flight), **History** (`:530-532`) opening a `HistoryDrawer` (`:669`), and view tabs **"Original Content"** (`:551`) / **"Extracted Text"** (`:562`) — note those exact labels, which differ from the notebook preview's shorter labels.

**Markdown editor** (full-screen): **Save** (`Ctrl+Enter`) and **Cancel** (`Esc`).

**Guide Authorization content** (Admin): OAuth override fields with **Test OAuth**, **Save OAuth override**, **Clear OAuth override**, and API-key fields with **Save API keys**.

## Judging notes

- Sidebar presence is role-gated in the component tree, so "Job Schedule / Guide Authorization / Guides are absent for a Contributor" is a valid PASS for a role-gate check — and the same absence for an Admin is a FAIL.
- "Files is empty" and "the folder exists but its Delete is disabled" are different claims; pick the one the check makes.
- Anything requiring a native file picker (Upload, Download) or a drag onto a folder is `BLOCKED / capability-not-available` (`conventions.md`).

## Provenance

Derived from `src/client/src/pages/ProjectDetails.tsx`, `components/layouts/{ProjectLayout,SidebarContainer}.tsx`, `components/project/sidebar/{ProjectSidebar,FolderTree}.tsx`, `components/project/dialogs/{CreateNotebookDialog,UploadFilesDialog}.tsx`, `components/project/content/{ContentFileContent,ProjectGuideAuthContent}.tsx`, `contexts/ProjectContext.tsx`. Verified against the client code on 2026-11-19.
