# Shell, Home, Projects, Conversations, Usage, project/notebook forms

Unguarded layout chrome plus the four authenticated landing screens. Guard order: `routes.md`. Locator and dialog conventions: `conventions.md`.

## Global header bar

The bar is **not one fixed set of icons** — each screen composes its own children inside `HeaderActionsBar`, and the bar **measures available width and collapses the trailing icons into a `⋯` menu** (`components/common/HeaderActionsBar.tsx:6-9,39-45`). Which icons you see therefore depends on viewport width: on a narrow run, an icon a check expects may legitimately be inside `⋯`. If an expected header icon is missing, open the `⋯` overflow (`aria-label="More actions"`, `title="More"`, `:208-216`) before calling it absent.

| Control | Locator | Visible to | Notes | Src |
|---|---|---|---|---|
| GuideAnts Guide | `GuideAntsGuideButton` | all | opens the right-hand guide flyout | all authenticated pages |
| New Project | `title/aria-label="New Project"`, `[data-tour-id=home.actions.new-project]` | A, C | `canCreateContent` gate; **only Home and NewProject render it** | `pages/Home.tsx:461-468` |
| Usage | `title="Usage"`, `[data-tour-id=home.actions.usage]` | **A only** | link to `/usage`; the *route* is open to all | `Home.tsx:469-476` |
| Setup Wizard | `title="Setup Wizard"` | **A only** | opens the Add AI Services wizard modal | `Home.tsx:477-483` |
| System Guides | `title="System Guides"` | **A only** | link to `/settings/system-guides`; **Settings page only** | `pages/Settings.tsx:618-625` |
| Home | `aria-label="Back to Home"`, `title="Home"` | all | unguarded component | `components/common/HomeButton.tsx:13-14` |
| Guides | `aria-label="Open Guides"`, `title="Guides"` | **A only** | returns `null` for other roles → the button is genuinely absent; goes to global `/guides`, not the project dashboard | `components/common/GuidesButton.tsx:17-26` |
| Settings | `aria-label="Open Settings"`, `title="Settings"` | all | **disabled when already on `/settings`** (`disabled={isCurrentPage}`) — assert disabled, not missing | `components/common/SettingsButton.tsx:16-23` |
| User avatar | `aria-label="User menu"`, `title="<name> (<role>)"` | all | opens a panel showing name, email, `Role: <role>` and **Sign Out** (`→ /login`) | `components/common/HeaderUserMenu.tsx:35-64` |
| Tour | `TourStartButton`, screen-specific id | all | starts the tour for that screen | per page |
| More actions | `aria-label="More actions"` | all | overflow for icons that do not fit | `HeaderActionsBar.tsx:208` |

Because `GuidesButton` is role-gated inside the component, "the Guides icon is absent" is a valid Reader/Contributor assertion; "the Settings icon is absent" is never one.

## Home — `/` (`pages/Home.tsx`)

Heading "GuideAnts Notebooks", subtext "AI for people" (`pages/Home.tsx:454-455`).

| Control | Locator | A | C | R | Src |
|---|---|---|---|---|---|
| **Quick Start** | `[data-tour-id=home.quick-start]` | ✓ | ✓ | rendered, **disabled** | `:497-511` |
| Tab **Recent Conversations** | `[data-tour-id=home.tabs.conversations]` | ✓ | ✓ | ✓ | `components/home/TabbedContentArea.tsx:72` |
| Tab container | `[data-tour-id=home.tabs]` | ✓ | ✓ | ✓ | `components/home/TabbedContentArea.tsx:64` |
| Tab **Recent Projects** | `[data-tour-id=home.tabs.projects]` | ✓ | ✓ | ✓ | |
| Search conversations | `placeholder="Search conversations…"` | ✓ | ✓ | ✓ | `components/home/RecentConversationsList.tsx:144` |
| Sort select | options: Date (Newest/Oldest First), Project (A-Z/Z-A), Notebook (A-Z/Z-A) | ✓ | ✓ | ✓ | `:154-159` |
| Conversation row | click | ✓ | ✓ | ✓ | |
| **See all** (conversations) | `[data-tour-id=home.conversations.see-all]` | ✓ | ✓ | ✓ | `:135` |
| **Previous** / **Next** | pagination | ✓ | ✓ | ✓ | `:232,243` |
| Project row | click → `/projects/:id` | ✓ | ✓ | ✓ | `components/home/RecentProjectsList.tsx:71` |
| Row menu `⋯` | Edit / Copy / Delete | rendered to **all** | all | all | `:82,113-131` |
| **See all** (projects) | `[data-tour-id=home.projects.see-all]` → `/projects` | ✓ | ✓ | ✓ | `:56-57` |

Quick Start states (`pages/Home.tsx:504-509`): tooltip/label is "Quick Start - Start a new chat in your latest notebook" when a recent notebook exists, "…Start a new project with a notebook and chat" otherwise; while running it reads "Starting chat in latest notebook…" / "Creating Quick Start Project…"; for a Reader it is disabled with **"Quick Start is disabled for Reader accounts"**. A Reader check asserts the disabled state and that tooltip text — not an error message.

**Add AI Services wizard** (Admin): auto-opens on first launch when there are **no configured connections and no models** (`:105-147`); dismissal is persisted in `localStorage` under `guideants.firstLaunch.addAiServicesWizard.dismissed.v1` (`:32`), so it will not reappear for a returning test account. If a check depends on seeing it, expect `BLOCKED / precondition-unavailable` rather than forcing it.

## Projects list — `/projects` (`pages/Projects.tsx`)

Header bar contains only Guide / Home / Guides / Settings / Tour (`:317-321`) — **no New Project icon here**; New Project is an in-page button.

| Control | Locator | A | C | R | Src |
|---|---|---|---|---|---|
| **New Project** | `[data-tour-id=projects.new]` | ✓ | ✓ | rendered, **opens the route bounce** - the button is present for Readers but `/new-project` is `requireEditor`, so clicking it sends them to `/` (`routes.md`) | `pages/Projects.tsx:344-346` |
| Project row | `[data-tour-id=projects.item]`, click → `/projects/:id` | ✓ | ✓ | ✓ | `pages/Projects.tsx:354` |
| Row menu trigger | `[data-menu-trigger]`, `[data-tour-id=projects.item.menu]` | ✓ | ✓ | ✓ | `pages/Projects.tsx:368-369` |
| Menu **Edit** / **Copy** / **Delete** | `[data-context-menu][data-tour-id=projects.context-menu]` | ✓ | ✓ | **shown to Readers too** | `Projects.tsx:388-425` |
| **Retry** (error state) | — | ✓ | ✓ | ✓ | `pages/Projects.tsx:294` |

**The project menu is the rendered-but-inert case at its sharpest** (`conventions.md`): the gate is `isUserOwner()`, which returns `true` unconditionally (`Projects.tsx:144-147`), so a Reader sees Edit/Copy/Delete. Copy and Delete each show a spinner while in flight; Delete opens a `ConfirmationDialog`. For a Reader the correct assertion is *the mutation does not take effect* (list unchanged after confirming), and a 403 may surface as a "Copy Failed" toast — transient, so capture immediately.

Menu closes on **Escape** and on outside click (`pages/Projects.tsx:65-87`).

## All Conversations — `/conversations` (`pages/Conversations.tsx`)

Table screen; filters sync to the URL (`?search=`, `?sort=`, `?page=` etc. from `useSearchParams`, `:19,90-97`), so a filter state can be re-created by URL — but a check that must prove the *UI* filters should use the control, not the URL.

| Control | Locator | Src |
|---|---|---|
| Search box | `placeholder="Search conversations by title, notebook, or project…"`, `[data-tour-id=conversations.search]` | `pages/Conversations.tsx:286-290` |
| Sort select | `[data-tour-id=conversations.sort]`; Date (Newest/Oldest First), Project (A-Z/Z-A), Notebook (A-Z/Z-A) | `pages/Conversations.tsx:297-304` |
| Page size select | `[data-tour-id=conversations.page-size]`; 10 / 20 / 50 / 100 per page | `pages/Conversations.tsx:314-319` |
| Result count text | `[data-tour-id=conversations.results.count]` | `pages/Conversations.tsx:326` |
| Results table | `[data-tour-id=conversations.table]`; column headers **"Title"**, **"Notebook"**, **"Project"**, **"Date"** (uppercase styling) | `pages/Conversations.tsx:333,353-356` |
| Row click | opens the notebook at that conversation | |
| **Previous** / **Next** | pagination | `pages/Conversations.tsx:391-415` |

Available to all three roles. Asserting "empty result list" is legitimate here: the count text plus an empty table is a durable, screenshot-able state.

## Usage — `/usage` (`pages/Usage.tsx`)

**No admin guard** (`routes.md`), so a Contributor or Reader can reach it if given the URL — but it is **not linked** for them: the only entry point is the Home header icon, Admin-only (`Home.tsx:469-476`). Header bar: Guide / Home / Guides / Settings / Tour (`:141-145`).

| Control | Locator | Src |
|---|---|---|
| Range select | `[data-tour-id=usage.range]`; **"Last 7 days"**, **"Last 30 days"**, **"Last 90 days"** — default 30d | `pages/Usage.tsx:150-160`, default `:26` |
| Bucket select | `[data-tour-id=usage.bucket]`; **"Day"**, **"Week"**, **"Month"** — default day | `pages/Usage.tsx:165-169` |
| Summary cards | e.g. "Total Cost", `<n> events` | `:186-190` |
| Time series | `[data-tour-id=usage.time-series]`, "Time Series (UTC)"; bar chart; literal **"No data"** when empty | `pages/Usage.tsx:192-217` |
| Projects (Owned) grid | `[data-tour-id=usage.projects.grid]`, shown only when no project is drilled into; per-project card with cost + events; literal **"No owned projects found."** | `pages/Usage.tsx:221-235` |
| **← All projects** | clears the drill-down | `pages/Usage.tsx:176-181` |
| Category breakdown | `[data-tour-id=usage.categories.list]`, read-only | |

The empty-state literals ("No data", "No owned projects found.") are the most reliable assertions on a fresh install. Range/bucket changes refetch — use `wait_for(network_idle)` or a settle before reading.

## New Project — `/new-project` (A, C)

`requireEditor`: a Reader is bounced to `/` (`routes.md`). Fields **Title** (`placeholder="Enter project title"`, `[data-tour-id=new-project.title]`), **Description** (`…project description`, `new-project.description`); buttons **Cancel** (→ `/`) and **Create Project** (`new-project.submit`, reads "Creating…" while submitting) (`pages/NewProject.tsx:83-139`). Success navigates into the new project workspace.

## Edit Project / Edit Notebook — `…/edit` (A, C)

Same shape: **Title**, **Description**, **Cancel**, and a submit reading **"Save Changes"** ("Saving…" while submitting) (`pages/EditProject.tsx:103-155`, `pages/EditNotebook.tsx:91-150`). Project edit additionally exposes collaborator management. Both are `requireEditor`.

## Provenance

Derived from `src/client/src/pages/{Home,Projects,Conversations,Usage,NewProject,EditProject,EditNotebook}.tsx`, `components/home/{RecentConversationsList,RecentProjectsList}.tsx`, `components/common/{HeaderActionsBar,HomeButton,GuidesButton,SettingsButton,HeaderUserMenu,HeaderIconLinkButton}.tsx`, `components/layouts/{ProjectLayout,NotebookLayout}.tsx`. Verified against the client code on 2026-11-19.
