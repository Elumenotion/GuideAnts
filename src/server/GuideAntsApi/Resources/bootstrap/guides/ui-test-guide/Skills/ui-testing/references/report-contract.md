# Verdicts and the report

## Verdict vocabulary

| Verdict | When |
|---|---|
| **PASS** | You performed the steps and the UI showed the expected result, with a screenshot proving it. |
| **FAIL** | The UI was reachable and behaved differently from what it should. This is a product finding — describe expected vs observed. |
| **BLOCKED** | The UI did not permit the test to proceed: a control is missing, unreachable, ambiguous, or a promised state never appeared. Blocked is terminal for that check; no workaround, no API fallback. |
| **NOT-RUN** | You did not attempt it (for example a later check behind a blocked one). Say why. |

FAIL vs BLOCKED: **FAIL** means you could act and the result was wrong. **BLOCKED** means you could not act at all. Do not convert a blocked attempt into a pass because the underlying feature "obviously works".

## Evidence rules

- Every PASS / FAIL / BLOCKED verdict cites at least one screenshot path
returned by a tool (`evidence/NNN_*.png`). `report_write.py` (this skill, judge-side) verifies each cited file exists and flags any check that cites nothing or a missing file. With a run active the paths are `runs/<run-id>/evidence/NNN_*.png`.
- One screenshot per claim, not one per run. A check with three assertions needs three shots, or one shot that plainly shows all three.
- Cite the paths exactly as the tools returned them; do not rename files.
- A screenshot showing an error dialog is valid evidence for FAIL. A blank or
irrelevant screenshot is not evidence for anything.
- An **accessible-name claim** (the reference cites an `aria-label`, `title`,
  or the visible text of an icon-only button) is proven by the **structured
  read** — the `name` field the `snapshot` targets carry — not by pixels. Pixels
  cannot show aria names and can only suggest icon shapes, so an impression
  from looking at the image ("the icon looks like X") is **not** evidence
  against a name the accessibility tree confirms. Record the disagreement in
  the check's notes and keep the structured read's verdict; convert the check
  to FAIL only when the disagreement is about something the pixels do settle
  (a heading, a field label, a row's visible text).

## Report structure

`report_write.py` writes `ui-test-report-<utc>.md` into the notebook and returns the path. Each check object:

```json
{
  "name": "Publish dialog blocks a duplicate friendly name",
  "verdict": "FAIL",
  "expected": "Inline error naming the taken friendly name",
  "observed": "Dialog closed silently, no message",
  "steps": [
    "login",
    "navigate /projects/<id>/guides",
    "click Publish on the PPTX Guide card",
    "type_text friendly_name = 'pptx-guide' (already taken)",
    "click Publish Guide"
  ],
  "evidence": ["evidence/014_type_text_friendly-name.png",
               "evidence/015_click_publish-guide.png"],
  "notes": "Reproduced twice from the same card."
}
```

The report also carries an outcome rollup (PASS only if no FAIL and no BLOCKED), a tool-call log, and an inline rendering of every cited screenshot.

## Narration style

State what the UI did. "The Save button stayed disabled after filling both required fields" is a finding. "The app is broken" is not. Quote visible text exactly — it is what a user reads.

## Verifying evidence (the judge's own checks)

The tester's tool results are claims about pixels. Before you accept a check:

1. **Existence** — `run_python` stat each cited path (notebook-root relative, e.g. `evidence/001_login_login-form.png`). A cited path that does not exist on disk is a finding against the run, not a screenshot. 2. **Content** — inspect the actual image with `GetImageForInspection` (exact notebook-relative path, `reason` naming the numbered checks for the verdict). If what you see disagrees with the tester's description, your observation is the finding and the check is FAIL or BLOCKED accordingly — never the other way round.

Exactly one report per goal, written at the end by **you** (the judge) with `report_write.py`, containing every check the goal enumerates. The tester drives the browser and returns evidence; it has no report tool of its own. (The one-way mailbox — the tester’s `write_file` into the run dir, read by the guide with its own tools — is not a report.)
