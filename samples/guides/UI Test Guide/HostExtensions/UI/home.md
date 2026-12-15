# UI Test Guide

Tests the GuideAnts application **through its user interface** and hands you a report with screenshot evidence.

## What it does

You give it a goal — *"verify a Contributor cannot reach the admin Settings tabs"*, *"reproduce: publishing a guide with a taken friendly name gives no error"* — and it drives a real browser to the screens involved, performs the steps a user would perform, and writes `ui-test-report-<utc>.md` with a PASS / FAIL / BLOCKED verdict per check and the screenshots behind each one.

## What it will not do

- **Use the API.** Everything is observed on screen. A fact the UI will not show becomes a blocked check, not a database query.
- **Work around a problem.** A missing or unreachable control is the finding. It will not invent a shortcut, a different locator, or a route that hides it.
- **Call a blocked check a pass.** Blocked ends that check.
- **Ship a run without a report** — exactly one per goal, even a run blocked at sign-in.

## How it works

The guide judges; its crew member **UI Tester** performs. Every run gets its own state directory (`Output/runs/<run-id>/`) with the plan, the tool log, and the evidence, so runs never corrupt each other and the browser is released at the end. The guide's own `ui-testing` skill carries the route map with role gates, the per-screen control visibility, and the report contract; it verifies evidence by stat-checking the cited screenshots and reading them back through the sandbox wire API before it publishes a verdict.

## Setup

The notebook environment provides the app URL and the test account: `GA_UI_URL`, `GA_TEST_USER`, `GA_TEST_USER_PWD`. The tester reads them itself and never puts a credential in a report.

Work in a dedicated QA project where you can. It creates its own fixtures and only deletes or deactivates what a goal explicitly names.

## Crew

| Member   | Role     |
|----------|----------|
| **UI Tester** | 19 browser operations plus two run-file operations (plan / observation log). Fine-grained primitives — no general code execution, no report tool. |
| **Wire Target** | Bare routing target for the guide's sandbox wire API; the vision QA reads are answered under its identity. No instructions, no tools. |
