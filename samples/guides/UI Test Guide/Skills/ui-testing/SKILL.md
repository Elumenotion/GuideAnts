---
name: ui-testing
description: "GuideAnts UI test knowledge and judge-side scripts: route map with role gates, per-area control catalogues with visible text and locators, the report contract, report_write.py (evidence-verified report writer) and verify_refs.py (checks the catalogues against the client code). The judge inspects evidence screenshots directly with GetImageForInspection. Read before judging any check."
metadata:
  guideants:
    enabled: true
    display_order: 10
---
# UI testing — the judge's skill

The UI Tester (crew) drives the browser; you judge from what it returns. This skill carries the **expectations** — what the app is supposed to show, screen by screen — plus the judge-side scripts. Everything here is derived from the client code, and every row cites the component and line it came from.

## Which file to read

You can open a reference only by its exact name (`skills_read` with `file_path`), and there is no search inside the skill — so use this table, do not guess a filename. Key it on the **URL you are already at**: the tester's results always carry it.

| URL you are judging | Read |
|---|---|
| any URL · guards · redirects · the 404 | `references/routes.md` |
| `/login` `/register` `/pending` `/change-password` `/oauth/callback` `/redirect` `/cli/authorize` `/terms` `/privacy` `/public/:friendlyName` | `references/auth.md` |
| `/` `/projects` `/conversations` `/usage` `/new-project` `…/edit` · the header icon bar on any page | `references/navigation.md` |
| `/settings` `/settings/system-guides` | `references/settings.md` |
| `/projects/:projectId` | `references/project.md` |
| `/projects/:pid/notebooks/:nid` (incl. `…/files/preview`) | `references/notebook.md` |
| `/guides…` `/projects/:pid/guides…` (dashboards, cards, editors, publish, usage reports) | `references/guides.md` |
| **before your first check, once per session** | `references/conventions.md` |
| when you write the report | `references/report-contract.md` |

`references/screens.md` is the same map phrased by subject rather than by URL, and it lists what is **not yet mapped**.

Every area file stands alone apart from `conventions.md`. Read one area file per check; do not read them all.

## Scripts

- `scripts/report_write.py` — writes the **one** report for the goal and stat-checks every cited evidence path, flagging MISSING EVIDENCE. Run once, at the end, with every check.
- `scripts/verify_refs.py` — checks these references against the client source. Run it when a catalogue is suspected stale, or after client changes:
  `python3 scripts/verify_refs.py --skill . --client <repo>/src/client/src [--strict]`
  It proves routing, that every cited file and line exists, and that every **verbatim visible-text claim** still appears in the client. A claim is `**"Label"**`, “Label”, a `data-tour-id`/`data-testid`/`aria-label`/`placeholder` value, a `GET|POST /route`, or a bold name in a table's **first** column. `GONE` = the text exists nowhere, so the row is wrong; `--strict` adds `MOVED` = it exists but not in the file cited.
  **Writing convention:** a run-time label is written as its own quoted bold string — **"Last 7 days"**, not **Last 7 days / Last 30 days**. Bold without quotes reads as emphasis and is deliberately unchecked, so an unquoted label is an unverified claim. A row that quotes an inline `${…}` template and says `renders as` is composed at run time and exempt.
  The **tester’s** own contract (tool names, BLOCKED codes) cannot be checked from the client — that code ships in the deployed assistant package, not this repo. Pass `--tester <dir with uit_*.py / instructions.md>` and the script also reports `TOOL` (a tool name the tester does not expose) and `CODE` (a BLOCKED code it never emits); without it the result reports `tester_contract: absent` rather than passing silently.

- `scripts/check_completeness.py` - the second accuracy axis: every client route is documented in `references/routes.md`, every `pages/` component is either catalogued or on the declared-unmapped list, and no citation reaches into an unmapped file. Run it alongside `verify_refs.py` after client changes:
  `python3 scripts/check_completeness.py --skill . --client <repo>/src/client/src`
  Hard findings: uncovered client routes, phantom documented routes, unmapped components, citations into unmapped files, gate claims without citations. `data-tour-id` is used here only as a locators spot-check (catalogue -> live direction, via a snapshot), never as a completeness source.
- `scripts/test_negative_battery.py` - proves the two validators actually fail when they should: mutates a throwaway copy of the skill (and, with `--tester`, the package) so each known defect class exists, and asserts the matching finding fires.
  `python3 scripts/test_negative_battery.py --skill . --client <repo>/src/client/src [--tester <dir with uit_*.py>]`
- `scripts/test_report_write.py` - fixture contract test for `report_write.py`: builds a throwaway run layout and asserts the observable JSON contract, that a verdict citing a missing file lands in the writer's unsupported-claims warning and is flagged MISSING EVIDENCE in the report, and that no screenshot is ever embedded that is not on disk.

## Method (judge side)

1. Read the goal; enumerate its checks. For each, load the area file for the screen and state the expected result **per role** — Admin, Contributor, Reader.
2. Delegate each check to the UI Tester: the exact steps, and a request for URLs, observed states, evidence paths, and BLOCKED codes verbatim. One check per delegation keeps evidence traceable; the tester has no report tool.
3. Judge from what was returned. For every verdict you publish, prove the cited screenshot exists (`run_python` stat) and look at it: call `GetImageForInspection` with the exact notebook-relative path the tester returned and a `reason` naming the numbered checks for that verdict.
4. At the end of the goal run `report_write.py` once with every check, delegate `session_stop`, and tell the user the report path and outcome in one short paragraph.

## Rules

- **UI-only.** Nothing you do may cause, verify, or clean up product state except through the UI Tester's operations. Your own run artefacts — evidence PNGs, run state, the report — are yours to inspect; that is the job, not a workaround.
- **BLOCKED is terminal for a check** and is never converted to PASS.
- Cite only evidence paths a tool returned; the writer proves each file exists.
- Credentials never enter context, a report, or the `reason` you give when inspecting an image.
- When a screen is **not mapped** (see `screens.md`), delegate it as an observation task, cite the snapshot, and record `BLOCKED / target-not-found` if the control is not there. Never infer a control from how apps usually behave.

## What "complete" means here

Complete = every route in `routes.md` has an area file, and every row in an area file is something a check could assert, with a source citation that `verify_refs.py` accepts. It does **not** mean every field of every form: the Settings per-provider forms and the guide editor's tab internals are declared unmapped in `screens.md`. Say so rather than guessing.
