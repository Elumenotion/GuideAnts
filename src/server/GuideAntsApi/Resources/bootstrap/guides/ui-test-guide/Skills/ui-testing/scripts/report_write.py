#!/usr/bin/env python3
"""report_write.py - the judge-side report writer (guide skill script).

Writes the ONE report for the goal. It stat-checks every cited evidence path
and flags anything missing, so a verdict cannot cite a screenshot that does
not exist on disk. It reads the run's tool-call log from the run directory and
renders it, and inlines every verified screenshot.

Runs in the guide's sandbox (run_python). CWD is the notebook Output
directory - the same coordinate system the UI Tester's tools use, so
evidence paths it returned (e.g. evidence/001_login_login-form.png) resolve.
State and evidence live in the notebook Output directory: in an active run
under runs/<run-id>/ (evidence/, .uitest/), and directly in that directory
when there is no active run. The evidence count follows the run context.

Usage:
  python3 report_write.py --goal "..." --checks checks.json \
      [--summary "..."] [--run-id run-...] [--filename name.md]

checks.json: [{"name","verdict","expected","observed","steps":[],
              "evidence":[], "notes"}, ...]

Prints one JSON object:
  {"ok": true, "report": "...", "outcome": "...", "counts": {...},
   "unsupported_claims": [...], "evidence_on_disk": N}
  {"ok": false, "error": "..."}
Exit 0 when ok, 1 otherwise. Stdlib only.
"""
import argparse
import json
import os
import sys
import time

VERDICTS = ("PASS", "FAIL", "BLOCKED", "NOT-RUN")


def find_state_dir(run_id=None):
    """Locate the tester's state holder and return (dir, run_id or None).

    Current layout: state is `.uitest/` directly in the notebook Output dir
    (ROOT), which is also this script's CWD. Legacy layout: `runs/<run-id>/`.
    """
    # A run active in this notebook wins: the tester's current state is
    # runs/<run-id>/.uitest, and a flat .uitest/ left over from the daemon's
    # first (pre-run) state write is NOT the run context.
    cur = os.path.join("runs", "current.json")
    if os.path.isfile(cur):
        try:
            rid = json.load(open(cur)).get("run_id")
            if rid and os.path.isdir(os.path.join("runs", rid, ".uitest")):
                return os.path.join("runs", rid), rid
        except Exception:
            pass
    if run_id:
        d = os.path.join("runs", run_id)
        return (d, run_id) if os.path.isdir(d) else (None, None)
    if os.path.isdir(".uitest"):
        return ".", None
    if os.path.isdir("runs"):
        runs = sorted(r for r in os.listdir("runs") if os.path.isdir(os.path.join("runs", r)))
        if runs:
            return os.path.join("runs", runs[-1]), runs[-1]
    return None, None


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--goal", required=True)
    ap.add_argument("--checks", required=True, help="path to checks JSON")
    ap.add_argument("--summary", default="")
    ap.add_argument("--run-id", default="")
    ap.add_argument("--filename", default="")
    a = ap.parse_args()

    try:
        checks = json.load(open(a.checks, encoding="utf-8"))
    except Exception as e:
        print(json.dumps({"ok": False, "error": "cannot read checks: %s" % e}))
        return 1
    if not checks:
        print(json.dumps({"ok": False, "error": "checks must be a non-empty list"}))
        return 1

    run_dir, run_id = find_state_dir(a.run_id or None)
    log, started = [], None
    if run_dir:
        sf = os.path.join(run_dir, ".uitest", "steps.json")
        if os.path.isfile(sf):
            try:
                data = json.load(open(sf))
                log = data.get("log", []) or []
                started = data.get("started")
            except Exception:
                pass
    ev_dir = os.path.join(run_dir, "evidence") if run_dir else "evidence"
    ev_count = 0
    if os.path.isdir(ev_dir):
        ev_count = sum(1 for f in os.listdir(ev_dir) if f.endswith(".png"))

    rows, unsupported = [], []
    for idx, chk in enumerate(checks, start=1):
        if not isinstance(chk, dict):
            print(json.dumps({"ok": False, "error": "check %d is not an object" % idx}))
            return 1
        name = chk.get("name") or "Check %d" % idx
        verdict = str(chk.get("verdict") or "").strip().upper()
        if verdict not in VERDICTS:
            print(json.dumps({"ok": False,
                              "error": "Check %r has verdict %r. Use one of %s." % (name, chk.get("verdict"), ", ".join(VERDICTS))}))
            return 1
        cited = [e for e in (chk.get("evidence") or []) if e]
        verified, missing = [], []
        for path in cited:
            real = path if os.path.isabs(path) else path
            if os.path.isfile(real) and os.path.getsize(real) > 0:
                verified.append(path)
            else:
                missing.append(path)
        if verdict in ("PASS", "FAIL", "BLOCKED") and not verified:
            unsupported.append(name)
        rows.append({"n": idx, "name": name, "verdict": verdict,
                     "expected": chk.get("expected"), "observed": chk.get("observed"),
                     "steps": chk.get("steps") or [], "evidence": verified,
                     "missing_evidence": missing, "notes": chk.get("notes")})

    counts = {v: sum(1 for r in rows if r["verdict"] == v) for v in VERDICTS}
    outcome = ("PASS" if counts["FAIL"] == 0 and counts["BLOCKED"] == 0 and counts["PASS"] > 0
               else "FAIL" if counts["FAIL"] else "BLOCKED")

    stamp = time.strftime("%Y%m%d-%H%M%S", time.gmtime())
    fname = a.filename or ("ui-test-report-%s.md" % stamp)
    if not fname.endswith(".md"):
        fname += ".md"
    path = os.path.basename(fname)

    lines = []
    lines.append("# GuideAnts UI Test Report")
    lines.append("")
    lines.append("| | |")
    lines.append("|---|---|")
    lines.append("| **Outcome** | **%s** |" % outcome)
    lines.append("| **Goal** | %s |" % " ".join(str(a.goal).split())[:400])
    lines.append("| **Run (UTC)** | %s |" % stamp)
    lines.append("| **Run id** | %s |" % (run_id or "-"))
    lines.append("| **Started** | %s |" % (started or "-"))
    lines.append("| **Tool calls** | %d |" % len(log))
    lines.append("| **Checks** | %d |" % len(rows))
    lines.append("| **PASS / FAIL / BLOCKED / NOT-RUN** | %d / %d / %d / %d |" % (counts["PASS"], counts["FAIL"], counts["BLOCKED"], counts["NOT-RUN"]))
    lines.append("| **Evidence files** | %d |" % ev_count)
    lines.append("")
    if a.summary:
        lines.append("## Summary")
        lines.append("")
        lines.append(" ".join(str(a.summary).split()))
        lines.append("")
    lines.append("## Checks")
    lines.append("")
    for r in rows:
        lines.append("### %d. %s - %s" % (r["n"], r["name"], r["verdict"]))
        lines.append("")
        if r["expected"] is not None:
            lines.append("- **Expected:** %s" % r["expected"])
        if r["observed"] is not None:
            lines.append("- **Observed:** %s" % r["observed"])
        if r["steps"]:
            lines.append("- **Steps taken:**")
            for s in r["steps"]:
                lines.append("  - %s" % s)
        if r["notes"]:
            lines.append("- **Notes:** %s" % r["notes"])
        if r["missing_evidence"]:
            lines.append("- **MISSING EVIDENCE (cited but not on disk):** %s" % ", ".join(r["missing_evidence"]))
        if r["evidence"]:
            lines.append("- **Evidence:**")
            for e in r["evidence"]:
                lines.append("  - `%s`" % e)
                lines.append("")
                lines.append("    ![check %d](%s)" % (r["n"], e.replace(os.sep, "/")))
                lines.append("")
        else:
            lines.append("- **Evidence:** none")
        lines.append("")
    lines.append("## Tool call log")
    lines.append("")
    lines.append("| # | tool | status | code | evidence |")
    lines.append("|---|---|---|---|---|")
    for i, entry in enumerate(log, start=1):
        lines.append("| %d | `%s` | %s | %s | %s |" % (
            i, entry.get("tool"), entry.get("status"),
            entry.get("code") or "-", entry.get("evidence") or "-"))
    lines.append("")
    lines.append("---")
    lines.append("")
    lines.append("*Produced by the GuideAnts UI Test Guide through the user interface only. No API calls were used to drive or verify product behaviour. A check marked BLOCKED means the UI did not permit the test to continue as specified; no workaround was attempted.*")
    lines.append("")

    with open(path, "w", encoding="utf-8") as fh:
        fh.write("\n".join(lines))

    out = {"ok": True, "report": path, "outcome": outcome, "counts": counts,
           "checks": len(rows), "evidence_on_disk": ev_count, "run_id": run_id}
    if unsupported:
        out["unsupported_claims"] = unsupported
        out["warning"] = "These checks carry a verdict but no evidence file on disk: %s" % ", ".join(unsupported)
    print(json.dumps(out))
    return 0


if __name__ == "__main__":
    sys.exit(main())
