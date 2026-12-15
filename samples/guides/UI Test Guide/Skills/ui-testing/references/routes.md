# Route map and role gates

Every URL the client answers, what renders there, and who may see it. Each row carries a **Src** citation (`file:line` under `src/client/src`) so a verdict can be re-checked against the component that produces it instead of against prose.

Roles: **A** Admin · **C** Contributor · **R** Reader · **P** Pending.
`canEdit()` = Admin or Contributor (`contexts/ProjectContext.tsx:190`). `isOwner()` = Admin only (`:191`).

## Guard order (`components/ProtectedRoute.tsx`)

The checks below run **in this order** and the first match wins, issuing a `replace` navigation. Order matters to a test: a Reader whose account also has `mustChangePassword` lands on `/change-password`, not on the editor bounce, because the password check runs first.

| # | Condition | Result | Src |
|---|---|---|---|
| 1 | auth `status === 'loading'` | spinner "Checking authentication...", no route content | `ProtectedRoute.tsx:20` |
| 2 | not authenticated | `/login?returnUrl=<pathname+search>` | `:24-26` |
| 3 | role `Pending` and path is not `/pending` | `/pending` | `:29-30` |
| 4 | `mustChangePassword` and path is not `/change-password` | `/change-password` | `:33-34` |
| 5 | path `/pending` and role is not `Pending` | `/` | `:37-38` |
| 6 | path `/change-password` and `!mustChangePassword` | `/` | `:41-42` |
| 7 | `requireAdmin` and role is not `Admin` | `adminFallbackPath` (default `/`) | `:45-46` |
| 8 | `requireEditor` and role is `Reader` | `/` | `:49-50` |

## Public routes (no guard)

| Path | Screen | Src |
|---|---|---|
| `/login` | Login | `AppContent.tsx:67` |
| `/register` | Create account | `:68` |
| `/oauth/callback`, `/redirect` | OAuth hand-off: spinner only, redirects | `:69-70` |
| `/terms` | Terms of Service | `:71` |
| `/privacy` | Privacy Policy | `:72` |
| `/public/:friendlyName` | Published guide viewer, no sign-in | `:73` |

## Authenticated routes — A C R

| Path | Screen | Notes | Src |
|---|---|---|---|
| `/` | Home | Quick Start and header icons are role-gated within the page | `:77` |
| `/projects` | Projects list | | `:78` |
| `/conversations` | All Conversations | | `:79` |
| `/usage` | Usage dashboard | **No admin guard.** Only the Home header link is Admin-only, so a Reader or Contributor who is given the URL sees the page. Test the absence of the link, not the absence of the route | `:80` |
| `/cli/authorize` | CLI mount authorization (Approve / Deny) | Needs `?session=`; without it renders "Invalid Link" | `:81` |
| `/settings` | Settings | Route open to all; non-admins are forced to Personalization | `:82` |
| `/projects/:projectId` | Project workspace | | `:88` |
| `/projects/:projectId/notebooks/:notebookId` | Notebook workspace | | `:90` |
| `/projects/:projectId/notebooks/:notebookId/files/preview` | File preview page (`?path=`) | | `:92` |

## Editor routes (`requireEditor` — Reader bounces to `/`)

| Path | Screen | Src |
|---|---|---|
| `/new-project` | New project form | `:87` |
| `/projects/:projectId/edit` | Edit project | `:89` |
| `/projects/:projectId/notebooks/:notebookId/edit` | Edit notebook | `:91` |

## Admin-only routes (`requireAdmin`)

| Path | Screen | Fallback | Src |
|---|---|---|---|
| `/settings/system-guides` | System guides workspace | `/settings` | `:83-86` |
| `/guides` | **Global** (all-projects) Guides & Assistants dashboard | `/` | `:95` |
| `/guides/guide/new` | New guide editor (global) | `/` | `:96` |
| `/guides/guide/:guideId` | Edit guide (global) | `/` | `:97` |
| `/guides/guide/:guideId/usage` | Guide usage report (global) | `/` | `:98` |
| `/guides/assistant/new` | New assistant editor (global) | `/` | `:99` |
| `/guides/assistant/:assistantId` | Edit assistant (global) | `/` | `:100` |
| `/guides/assistant/:assistantId/usage` | Assistant usage report (global) | `/` | `:101` |
| `/projects/:projectId/guides` | Guides dashboard (project-scoped) | `/` | `:103` |
| `/projects/:projectId/guides/guide/new` | New guide editor (project) | `/` | `:104` |
| `/projects/:projectId/guides/guide/:guideId` | Edit guide (project) | `/` | `:105` |
| `/projects/:projectId/guides/guide/:guideId/usage` | Guide usage (project) | `/` | `:106` |
| `/projects/:projectId/guides/assistant/new` | New assistant editor (project) | `/` | `:108` |
| `/projects/:projectId/guides/assistant/:assistantId` | Edit assistant (project) | `/` | `:109` |
| `/projects/:projectId/guides/assistant/:assistantId/usage` | Assistant usage (project) | `/` | `:107` |

**Global vs project-scoped guides are different screens.** The global pair (`/guides…`) lists guides across every project and its editor manages the guide *default* environment inherited by projects that do not override; it carries **no publishing UI**. Publishing lives only on the project-scoped dashboard. A check that says "the Publish action is missing" must first say which of the two it is looking at — on the global dashboard the absence is by design.

## Catch-all

| Path | Screen | Src |
|---|---|---|
| `*` | **Page not found**: title "Page not found", message "This address is not a valid GuideAnts page. Check the link or go home to continue.", the offending path, a **Go to Home** button, and a live "Redirecting to home in Ns…" countdown that navigates to `/` on its own after 30 s | route `components/AppContent.tsx:110`; screen `pages/NotFound.tsx:5,53-70` |

The 30-second auto-redirect is a live hazard for evidence: a screenshot taken more than 30 s after landing shows Home, not the 404. Capture early. Note the catch-all is **not** guarded, so an unauthenticated visitor reaching an unknown path sees the 404, not the login page.

## Judging rules

- A guard bounce is a **visible redirect**: assert on the URL you land on and the screen that renders. Never assume the requested screen loaded.
- **Unreachable-by-design is the feature.** A Reader bounced from `/new-project`, a non-admin bounced from `/guides`, and the UI-hidden Links sidebar section are correct behaviour. A test that reports one as a missing control is testing the wrong thing.
- Route reachability is not the same as action availability: several controls are rendered to roles that cannot use them (see `conventions.md` § Rendered-but-inert).
