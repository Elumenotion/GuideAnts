# Guides & Assistants — dashboards, cards, editors, publish, usage reports

Admin-only throughout. Two dashboard variants exist and they are **not interchangeable** — read the URL before judging anything on this surface (`routes.md`). Locator and dialog conventions: `conventions.md`.

| Variant | URL | Publishing UI | Scope |
|---|---|---|---|
| Project-scoped | `/projects/:projectId/guides` | **yes** — publish / manage / deactivate | one project |
| Global | `/guides` | **none, by design** | all projects; editor manages the guide *default* environment |

## Dashboard chrome (both variants)

| Control | Locator | Notes | Src |
|---|---|---|---|
| Title | `<h1>` **"Guides & Assistants"**, `[data-tour-id=guides.header.title]` | project variant also renders subtitle "Manage guides and assistants" (`GuidesDashboard.tsx:873`) | `GuidesHeader.tsx:46` |
| Tab **Guides** | `[data-tour-id=guides.tabs.guides]`, sets `?tab=guides` | **plain buttons**, not `role="tab"`; the count is rendered as a sibling badge, so the accessible text reads like "Guides21" | `GuidesTabs.tsx:13-24` |
| Tab **Assistants** | `[data-tour-id=guides.tabs.assistants]`, `?tab=assistants` | | `:29` |
| Search | `placeholder="Search guides and assistants…"`, `[data-tour-id=guides.filter.search]` | client-side filter of the visible cards | `GuidesFilterBar.tsx:29-31` |
| **Import** | `[data-tour-id=guides.header.importGuide]` on the guides tab, `…importAssistant` on the assistants tab | **opens an OS file picker — not drivable** (`conventions.md`) | `GuidesHeader.tsx:58,83` |
| **Create Guide** | `[data-tour-id=guides.header.createGuide]` | → `…/guides/guide/new` | `:69` |
| **Create Assistant** | `[data-tour-id=guides.header.createAssistant]` | → `…/guides/assistant/new` | `:94` |

Import and Create appear **only on the tab you are on**, so a check that expects "Create Assistant" must be on the Assistants tab. The header sits inside `ProjectLayout` on the project variant with `canEdit={false}` (`GuidesDashboard.tsx:871`) — i.e. **no Edit Project pencil** on that page.

Empty states, verbatim: **"No results found"** when a search filters everything out, **"No guides yet"** / **"No assistants yet"** when the tab is genuinely empty (`EmptyState.tsx:25,46,92`). Those three strings distinguish "filtered empty" from "actually empty" — use them rather than inferring.

Project load failure renders an `ErrorScreen` titled **"Failed to Load Project"** with Retry and Back (`GuidesDashboard.tsx:743-752`).

## Guide card (`components/guides/GuideCard.tsx`)

| Action | Locator | Notes | Src |
|---|---|---|---|
| Edit | `title="Edit"` (pencil) | → guide editor | `:164-166` |
| Publish / Manage Publishing | `title` = **"Publish"**, **"Manage Publishing"** if already published | opens the publish dialog | `:172-180` |
| Usage Report | `title="Usage Report"` (chart) | → `…/usage` | `:191` |
| Export | `title="Export"` (download) | downloads a zip — **not observable** through the UI | `:198-202` |
| Delete | (trash) → confirm | title is a template literal — ``title={`Delete ${type === 'guide' ? 'Guide' : 'Assistant'}`}` (`GuidesDashboard.tsx:882`) — so it **renders as "Delete Guide"** or "Delete Assistant"; message renders `Are you sure you want to delete "<name>"? This action cannot be undone.`; confirm **Delete** / **Cancel** (`:883-885`) | `:210` |
| Published badge | text **"✓ Published"** or **"Inactive"**; `title` e.g. "Published with GuideAnts app identity auth — Click to manage" | clicking the badge **also** opens the publish dialog | `:29,117-120` |

**Every card renders the same five `title` values.** On a dashboard with 21 cards, `click(title="Edit")` is ambiguous by construction — resolve it to a `ref` from a fresh snapshot, or scope the snapshot to the card (`include='[data-tour-id=guides.card.guide]'` plus `nth`). This is the single most common cause of a false result on this screen.

## Assistant card (`AssistantCard.tsx`)

Edit (`:143`), Usage Report (`:153`), Export (`:164`), Delete (`:174`). **No publish action, and no published badge** — an assistant cannot be published, so "the Publish button is missing on the assistant card" is a correct observation of intended behaviour, not a defect.

## Guide / Assistant editor (`GuideEditor` / `AssistantEditor` → `BaseEntityEditor.tsx`)

Header (`guide.header.*`): **← Back to Guides/Assistants** (`guide.header.back`), **Export** (`guide.header.export`), **Cancel** (`guide.header.cancel`), **Save Guide** / **Save Assistant** (`guide.header.save`), plus a help control (`guide.header.help`).

Tabs (`EditorTabs.tsx:11-18`, each `?tab=`): **General**, **Configuration**, **Tools**, **Files**, then **Skills** (guide only), **Environment**, **Authentication** (guide only), **Crew** (guide only). `showSkills/showAuth/showCrew` are all driven by `isGuide` (`BaseEntityEditor.tsx:1190-1192`) — so an assistant editor legitimately has **four** tabs and a guide editor has **eight**. Assistant tabs render `guide.tabs.*` tour ids for the shared four; Skills carries `guide.skills.section`.

Leaving with unsaved edits opens the **Unsaved Changes** dialog (`BaseEntityEditor.tsx:1342-1348`, `conventions.md`): **Cancel** keeps you in the editor; **Leave without saving** discards.

Sub-tabs worth knowing (they are inside a tab, so a naive snapshot can read a tab name and stop too early):
- **General** has sub-tabs Basic / Context / Homepage / Instructions / Starters (`guide.general.subtab.*`).
- **Tools** has sub-tabs **Global** and **Connectors** persisted as `?toolsSubTab=` (`ToolsTab.tsx:51-64`), and inside Connectors the OpenAPI surface (`guide.tools.openapi.*`: add schema, add operation, server URL, toggle auth, and an operation-editor modal with Schema/Tool tabs) plus the sandbox wire panel (`guide.tools.sandbox-wire`).
- **Skills** (`SkillsTab.tsx`) lists skill packages with an import dialog and an authoring editor.
- **Crew** (`guide.crew.*`): available list, selected list, search, add, remove, reorder up/down.

Field-level detail inside these tabs is **not yet enumerated**; a check that needs a specific field should say which tab and sub-tab it expected it on, and record `BLOCKED / target-not-found` with the snapshot if it is not there.

## Publish Guide dialog (`components/guides/PublishGuideDialog.tsx`) — project variant only

Opened from a guide card's publish action, the Manage Publishing action, or a click on the Published badge. Heading is **"Publish "<name>""** in create mode and **"Manage Published Guide: "<name>""** in edit mode (`PublishGuideDialog.tsx:421-423`), with an active/inactive chip in edit mode.

Tabs, verbatim (`PublishGuideDialog.tsx:406-414`): **"General"**, **"Interface"**, **"Features"**, **"Limits"**, **"Auth"**, **"APIs"**, **"MCP and Skills"**. Note **APIs** and **"MCP and Skills"** are two separate tabs.

Buttons appear conditionally on whether a published guide already exists (`GuidesDashboard.tsx:893-899`): create mode offers **Publish Guide**; edit mode offers **Save Changes**, **Deactivate** (confirm) and **Reactivate Guide**; **Cancel / Close** dismiss either.

The **APIs** tab lists per-endpoint toggles with their routes shown as text — Models `GET /models`, Chat Completions `POST /chat/completions`, Responses `POST /responses`, Messages (Anthropic) `POST /messages`, Embeddings `POST /embeddings`, Image Generations `POST /images/generations`, Audio Transcriptions `POST /audio/transcriptions`, Audio Speech `POST /audio/speech` (`components/guides/configTabs/ApisTab.tsx:52-61`). Those strings are reliable assertion targets for what an endpoint flag controls.

Dialog scrolls inside a `max-h-[90vh]` panel and closes on Escape/Cancel; **it does not close on backdrop click**. A control near the bottom may need `scroll(ref=…)` before it is clickable — `element-offscreen` here is usually the scroll, not a defect, so bring it into view once and retry before judging.

## Guide usage report (`GuideUsagePage.tsx`)

Reached from a card's Usage Report icon on either variant. **← Back** returns to the dashboard tab; range 7d/30d/90d; **Tokens** / **Cost** chart switch; metric toggles (direct vs total); API source filter (all / internal / external); conversation rows open a detail panel; **Load more** paginates.

## System guides workspace — `/settings/system-guides`

Renders the system project's ordinary workspace; see `project.md` for its controls, plus **Retry** / **Back** on its error screen.

## Provenance

Derived from `src/client/src/pages/{GuidesDashboard,GlobalGuides,GuideEditor,AssistantEditor,GuideUsagePage,SystemGuidesWorkspace}.tsx` and `components/guides/{GuidesHeader,GuidesTabs,GuidesFilterBar,GuideCard,AssistantCard,EmptyState,PublishGuideDialog}.tsx`, `components/guides/editor/{EditorTabs,BaseEntityEditor,ToolsTab}.tsx`, `components/guides/configTabs/*`. Verified against the client code on 2026-11-19.
