# Settings — `/settings`

Route is open to every authenticated user; the **tabs** are the gate (`pages/Settings.tsx`, `pages/settings/components/SettingsTabNavigation.tsx`). Dialog, toasts, and select conventions: `conventions.md`.

## Tab bar

Tabs render in this order, each with `adminOnly` except Personalization (`SettingsTabNavigation.tsx:13-21`):

| Tab | Visible to | Key |
|---|---|---|
| Overview | A | `overview` |
| **Personalization** | **A, C, R** | `personalization` |
| Users | A | `users` |
| Connections | A | `connections` |
| Models & Runtime | A | `models-runtime` |
| Services | A | `services` |
| **Sandbox** | A | `sandbox` |
| Infrastructure | A | `infrastructure` |
| Telemetry | A | `telemetry` |

The nav carries `aria-label="Settings tabs"` (`pages/settings/components/SettingsTabNavigation.tsx:32`); and the tabs are **plain buttons with no `data-tour-id` and no `role="tab"`** — `SettingsTabNavigation.tsx` emits neither. Snapshot the page and act on the ref, or target `nav[aria-label="Settings tabs"] button`; do not ask for `role=tab` (`conventions.md`). The only tour anchor on this screen is the Admin **System Guides** header icon, `[data-tour-id=settings.actions.system-guides]` (`pages/Settings.tsx:623`).

Behaviour that matters to a verdict:

- Landing tab is `overview` for Admin, `personalization` otherwise (`Settings.tsx:53`).
- A non-Admin on any other tab is forced back to Personalization (`:112-115`), and the content guard additionally renders the notice **"You are not authorized to access this settings section. Showing Personalization instead."** above the Personalization tab (`:472-479`). Assert the *notice plus* Personalization, not a redirect: the URL stays `/settings`.
- **The tab state is component state, not the URL** — `Settings.tsx` and `SettingsTabNavigation.tsx` contain no `useSearchParams`. Deep links like `/settings?tab=users` therefore do **not** open a tab; a check written against such a URL is testing something the app does not do. Navigate by clicking the tab.
- For C and R, the assertable fact is the **absence** of the eight admin tabs. That absence is the control working, not a missing feature.

## Personalization (A, C, R) — `PersonalizationTab.tsx`

Profile fields and a password section. Controls: **Reset** (`:192-193`, disabled while nothing is dirty: `disabled={!isDirty || saving}`), **Save** (`:197-201`, "Saving…" spinner while submitting), a password group with **Change Password** (`:298`, label reads "Updating…" while saving) and **Sign Out** (`:301`). Save failure surfaces as a "Save failed" toast (`:103`) — transient, capture immediately; prefer re-reading the field after a save as the durable evidence.

## Overview (A) — `OverviewTab.tsx`

**Refresh** (`title="Refresh overview."`, `:265-267`), chat provider summary with a fallback block **"Chat provider summary unavailable"** (`:273`), chat-default model pickers, and **Save chat defaults** (`:374-376`, spinner while saving; success banner `showOverrideSavedBanner` `:150,314`; failure toast "Save failed." `:244`). Per-row deep-link buttons jump to the Connections / Services / Models & Runtime tab inside the same page (`Settings.tsx:450-465`) — clicking one is an in-page tab change with no URL change (see the note above).

## Users (A) — `UsersTab.tsx`

Intro line "Approve, assign roles, manage account status, and set temporary passwords." (`:179`).

| Control | Values / locator | Src |
|---|---|---|
| Status filter select | **"All"**, **"Pending"**, **"Active"**, **"Inactive"** | `:189-201` |
| Role filter select | **"All roles"**, **"Pending"**, **"Reader"**, **"Contributor"**, **"Admin"** | `:202-215` |
| Per-row role select | role options per user | `:260` |
| **Approve user** | icon action, pending rows | `:271` |
| **Update role** | icon action | `:279` |
| **Set password** | icon action → modal: Password + Confirm, **Cancel** / **Set password** (min 8 chars, must match) | `:287` |
| **Deactivate user** / **Reactivate user** | label flips on `user.isActive` | `:294` |

Deactivate/Reactivate route through the app `ConfirmationDialog` (`data-testid="confirm"`). **These mutate real accounts.** Only act on a fixture account the goal names; a check that only needs to *see* the control should read the label and stop, and say so.

## Connections, Models & Runtime, Services, Sandbox, Infrastructure, Telemetry (A)

Five of these share an action vocabulary — **Refresh**, **Reset**, **Save**, **Test connection / Test**, **Add model** (opens `AddModelWizard`), **Delete** (confirm), plus **Load** / **Unload** for the local runtime and **Import** / **Export** for runtime profiles (`ConnectionsTab.tsx` 887 lines, `ModelsTab.tsx` 409, `LocalLlamaRuntimeTab.tsx` 333, `ServicesTab.tsx` 68, `SandboxTab.tsx` 225, `InfrastructureTab.tsx` 481, `TelemetryTab.tsx` 598).

Per-provider forms live in `settings/components/catalog/providers/`: Anthropic, Azure OpenAI (Chat and Responses), Google Gemini, Hugging Face Inference, Llama.cpp, OpenAI (Chat and Responses), OpenAI-compatible, Open Router — 10 components, roughly 1,990 lines including `AddModelWizard.tsx` (810) and `CatalogRowEditModal.tsx` (406). **Field-level detail for these tabs is not yet enumerated here.** A check that needs a specific provider field should be written as an observation task, and if the field cannot be located, that is `BLOCKED / target-not-found` with the snapshot cited — not a guess.

The **Admin install progress banner** appears while a model install is in flight and offers **Open progress** → Models & Runtime.

## System guides workspace — `/settings/system-guides` (A only, fallback `/settings`)

Loads the system project and renders the ordinary project workspace, so every project-workspace control applies (`project.md`). Its error screen offers **Retry** and **Back** → `/settings`.

## Provenance

Derived from `src/client/src/pages/Settings.tsx` and `pages/settings/components/{SettingsTabNavigation,PersonalizationTab,OverviewTab,UsersTab,ConnectionsTab,ModelsTab,ModelsRuntimeWorkspace,LocalLlamaRuntimeTab,ServicesTab,SandboxTab,InfrastructureTab,TelemetryTab}.tsx` plus `settings/components/catalog/**`. Verified against the client code on 2026-11-19.
