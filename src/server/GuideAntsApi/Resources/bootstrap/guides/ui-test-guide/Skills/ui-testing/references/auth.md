# Auth and standalone screens

`/login` `/register` `/pending` `/change-password` `/oauth/callback` `/redirect` `/cli/authorize` `/terms` `/privacy` and the 404. Guard order and redirects: `routes.md`. Shared dialog/toast behaviour: `conventions.md`.

## Login — `/login` (`pages/Login.tsx`)

Heading **"GuideAnts Notebooks"** (`:117`), subtext "Sign in with your GuideAnts account." (`:118`).

| Control | Locator | Behaviour | Src |
|---|---|---|---|
| Email field | label **Email**, `input[type=email][name=username]` | required | `:133-144` |
| Password field | label **Password**, `input[type=password][name=password]` | required | `:147-158` |
| **Sign In** | submit button; text flips to **"Signing in…"** while submitting | disabled while submitting **or** either field is blank after trim | `:162-171` |
| **Create an account** | `a[href=/register]` | goes to `/register` | `:178-180` |
| **Terms of Service** / **Privacy Policy** | `a[href=/terms]`, `a[href=/privacy]` | legal pages | `:185-191` |
| Error banner | `role="alert"` | shows the server message, fallback "Sign in failed." | `:128-130` |

Post-auth destination is `getPostAuthPath` (`:11-33`), in this priority: `mustChangePassword` → `/change-password`; role `Pending` → `/pending`; else the `returnUrl` if present and safe, else `/`. A sign-in test asserts the **landed URL**, and a bad-credential test asserts the `role="alert"` text — the form does not clear the password on failure.

## Register — `/register` (`pages/Register.tsx`)

Heading **"Create Account"** (`:104`), subtext "Start using GuideAnts Notebooks." (`:105`). Fields **Name** (`:116`), **Email** (`:128`), **Password** (`:140`), **Confirm password** (`:152`). Submit button reads **"Create Account"**, "Creating account…" while submitting (`:170`). **Sign in** link → `/login` (`:178`). Note text: "The first account registered on a new install becomes the administrator." (`:184`). Same `getPostAuthPath` outcome as login (`:56`, `:90`).

**Never register an account as part of a test run** unless the goal explicitly says to — it mutates a shared install and the first account changes the admin seat.

## Pending — `/pending` (`pages/Pending.tsx`)

Heading **"Awaiting Approval"** (`:47`). Only two controls: **Refresh Status** ("Checking…" while in flight, `:61-65`) and **Sign Out** (`:68`), both Pending-only. On approval the refresh navigates to `/` or `/change-password`. Error surfaces in `role="alert"` (`:53`). A non-Pending visitor never sees this screen — the guard sends them to `/` (`routes.md` rule 5).

## Change password — `/change-password` (`pages/ChangePassword.tsx`)

Heading **"Change Password"** (`:67`). Fields **Current password** (`:81`), **New password** (`:92`), **Confirm new password** (`:103`). Submit **"Update Password"** ("Saving…" while submitting, `:120`); **Sign Out** (`:123`). Client validation messages, in order (`:19-25`): "Current password is required." → "New password must be at least 8 characters." → "New passwords do not match." Success goes to `/` or `/pending`; failure shows "Unable to update password." (`:55`).

Only reachable while `mustChangePassword` is set; an ordinary visitor is bounced to `/` (`routes.md` rule 6), so **this screen cannot be tested by navigation alone** with a normal test account.

## OAuth hand-off — `/oauth/callback`, `/redirect` (`pages/OAuthCallback.tsx`)

No user-visible controls: the page renders **a spinner and nothing else** (`:73-77`), then redirects to the stored `returnUrl`, else `/projects/<projectId>`, else `/`. Judge it by the URL it leaves you on. A stuck spinner means the hand-off did not complete.

## CLI authorize — `/cli/authorize` (`pages/CliAuthorize.tsx`)

Guarded but not admin-gated. Reads `?session=`. Four states, all rendered in a centred card with the GuideAnts logo:

| State | Heading | Controls | Src |
|---|---|---|---|
| no `session` param | **Invalid Link** — "This authorization link is missing its session identifier." | none | `:55-60` |
| default | **Authorize command-line mount access?** + explanation that approval is single-use and expires | **Approve** ("Approving…" while submitting), **Deny** | `:86-127` |
| approved | **Approved** — "Approved — this window will close automatically." | none; `window.close()` after 1.5 s | `:61-70`, `:10`, `:24-27` |
| denied | **Request Denied** — "Request denied — this window will close automatically." | none; closes after 1.5 s | `:71-79` |

Errors render in `role="alert"` (`:98-105`). Because the window self-closes 1.5 s after Approve/Deny, capture evidence **before** clicking, or the screenshot will show a different page.

## Legal — `/terms`, `/privacy`

Single headings, verbatim: **"Terms of Service"** (`pages/Terms.tsx:17`) and **"Privacy Policy"** (`pages/Privacy.tsx:17`). Static text, no controls, unguarded.

## Published guide viewer — `/public/:friendlyName` (`pages/PublicGuide.tsx`)

Unguarded, no sign-in. Three states:

| State | What renders | Src |
|---|---|---|
| loading | spinner + "Loading guide…" | `:86-95` |
| unknown / unavailable | heading **"Guide not found"** (or "Failed to load guide"), body "The guide you're looking for doesn't exist or is no longer available.", link **Go to Home** → `/` | `:97-118` |
| ok | header with optional avatar, `<h1>` guide name, optional description; body is the embedded `<guideants-chat pub-id=… >` web component | `:120-155` |

The chat is a **separate bundle** (`await import('guideants')`, `:10`) rendered inside a custom element, so its internals are not part of the React tree: `snapshot` sees a host element plus whatever the component exposes. Treat interaction *inside* that element as a distinct surface and say so in `observed`. `requiresAuth` is logged, not enforced, in this page (`:78-80`) — do not write a check that assumes a login prompt appears here.

## Not found — any unmatched path (`pages/NotFound.tsx`)

Unguarded catch-all (`components/AppContent.tsx:110`); the container carries `data-testid="not-found-page"` (`pages/NotFound.tsx:40`). Error screen: title **"Page not found"**, message "This address is not a valid GuideAnts page. Check the link or go home to continue.", the offending `pathname+search` shown as the detail, a **Go to Home** button, and a countdown "Redirecting to home in Ns…" that navigates to `/` after 30 s (`:5`, `:22-31`). No Retry/Back buttons are rendered (`:59-60`).

Two gotchas: the countdown means late screenshots show Home; and because the route is unguarded, an **unauthenticated** request to a bad path shows this 404 rather than the login page.

## Provenance

Derived from `src/client/src/pages/{Login,Register,Pending,ChangePassword,OAuthCallback,CliAuthorize,Terms,Privacy,PublicGuide,NotFound}.tsx` and `components/{ProtectedRoute,AppContent}.tsx`. Verified against the client code on 2026-11-19.
