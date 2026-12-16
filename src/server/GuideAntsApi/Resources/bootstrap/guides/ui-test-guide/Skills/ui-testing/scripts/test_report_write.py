#!/usr/bin/env python3
"""test_report_write.py - fixture-contract test for report_write.py.

Builds a throwaway notebook-Output layout with the live run-scoped shape
(runs/<run-id>/evidence/ + runs/<run-id>/.uitest/steps.json + a checks.json)
in a temp dir, runs the REAL report_write.py with that dir as CWD, and
asserts the observable contract:

  - the JSON on stdout: ok, outcome rollup, per-verdict counts, checks,
    evidence_on_disk, unsupported_claims
  - a check that cites a file not on disk is flagged MISSING EVIDENCE in
    the report AND lands in unsupported_claims (it cannot carry a verdict)
  - a check that cites a file on disk is verified (not unsupported)
  - the tool-call log from .uitest/steps.json is rendered, one row per call
  - the report file is written into the CWD and cites only evidence that
    exists (no fabricated screenshot)

Usage: python3 test_report_write.py
Exit 0 on pass, 1 otherwise. Stdlib only (report_write.py is stdlib-only).
"""
import importlib.util
import json
import os
import shutil
import subprocess
import sys
import tempfile

HERE = os.path.dirname(os.path.abspath(__file__))
REPORT = os.path.join(HERE, "report_write.py")


def png(name, size=16):
    """A tiny valid-looking PNG (report_write only stats it, but keep it
    a real PNG so the fixture is honest)."""
    import struct, zlib
    def chunk(typ, data):
        c = struct.pack(">I", len(data)) + typ + data
        return c + struct.pack(">I", zlib.crc32(typ + data) & 0xffffffff)
    sig = b"\x89PNG\r\n\x1a\n"
    ihdr = chunk(b"IHDR", struct.pack(">IIBBBBB", size, size, 8, 2, 0, 0, 0))
    raw = b"".join(b"\x00" + b"\xff\x00\x00" * size for _ in range(size))
    idat = chunk(b"IDAT", zlib.compress(raw))
    iend = chunk(b"IEND", b"")
    return sig + ihdr + idat + iend


def main():
    work = tempfile.mkdtemp(prefix="uit-rw-")
    try:
        # --- fixture layout (this dir is the notebook Output / CWD) ---
        # The live tester, in an active run, returns paths like
        # runs/<run-id>/evidence/NNN_*.png - build that layout so the
        # test exercises the real shape the judge will cite.
        runid = "run-20261125-214012"
        ev = os.path.join(work, "runs", runid, "evidence")
        st = os.path.join(work, "runs", runid, ".uitest")
        os.makedirs(ev)
        os.makedirs(st)
        open(os.path.join(ev, "001_ok.png"), "wb").write(png("001"))
        open(os.path.join(ev, "002_ok.png"), "wb").write(png("002"))

        steps = {
            "started": "2026-11-25T21:40:12Z",
            "log": [
                {"tool": "session_start", "status": "OK", "code": None,
                 "evidence": []},
                {"tool": "navigate", "status": "OK", "code": None,
                 "evidence": ["runs/%s/evidence/002_ok.png" % runid]},
                {"tool": "screenshot", "status": "OK", "code": None,
                 "evidence": ["runs/%s/evidence/001_ok.png" % runid]},
            ],
        }
        open(os.path.join(st, "steps.json"), "w").write(json.dumps(steps))
        # Pin the active run so find_state_dir resolves deterministically.
        open(os.path.join(work, "runs", "current.json"), "w").write(json.dumps({"run_id": runid}))

        P1 = "runs/%s/evidence/001_ok.png" % runid
        P2 = "runs/%s/evidence/002_ok.png" % runid
        checks = [
            {"name": "Login renders the form", "verdict": "PASS",
             "expected": "email + password + Sign In",
             "observed": "all three present",
             "steps": ["login"], "evidence": [P1], "notes": None},
            {"name": "Save persists the name", "verdict": "FAIL",
             "expected": "name kept", "observed": "name reset",
             "steps": ["type", "click Save"],
             "evidence": ["runs/%s/evidence/009_missing.png" % runid],
             "notes": "cites a missing file"},
            {"name": "Reader composer absent", "verdict": "BLOCKED",
             "expected": "no composer for Reader",
             "observed": "could not sign in as Reader",
             "steps": ["login as reader"], "evidence": [P2], "notes": None},
            {"name": "Publish dialog", "verdict": "NOT-RUN",
             "expected": "reaches publish", "observed": "behind the block",
             "steps": [], "evidence": [], "notes": "skipped"},
        ]
        checks_path = os.path.join(work, "checks.json")
        open(checks_path, "w").write(json.dumps(checks))

        # --- run the real writer with CWD = the fixture dir ---
        p = subprocess.run(
            [sys.executable, REPORT, "--goal", "three-check smoke goal",
             "--checks", checks_path, "--filename", "ui-test-report-test.md"],
            cwd=work, capture_output=True, text=True, timeout=120)
        out = p.stdout
        print(p.stdout, file=sys.stderr)
        if p.returncode != 0:
            print("FAIL  report_write.py exited %d\n%s"
                  % (p.returncode, p.stderr), flush=True)
            return 1
        try:
            j = json.loads(out)
        except Exception:
            print("FAIL  report_write.py did not print JSON:\n%s" % out,
                  flush=True)
            return 1

        results = []
        def check(name, cond):
            results.append((name, bool(cond)))
            print(("PASS  " if cond else "FAIL  ") + name, flush=True)
            if not cond:
                print("      json: %s" % json.dumps(j)[:300])

        check("R1 ok:true", j.get("ok") is True)
        check("R2 outcome is FAIL (a FAIL check)", j.get("outcome") == "FAIL")
        check("R3 counts PASS=1", j.get("counts", {}).get("PASS") == 1)
        check("R4 counts FAIL=1", j.get("counts", {}).get("FAIL") == 1)
        check("R5 counts BLOCKED=1",
              j.get("counts", {}).get("BLOCKED") == 1)
        check("R6 counts NOT-RUN=1", j.get("counts", {}).get("NOT-RUN") == 1)
        check("R7 checks=4", j.get("checks") == 4)
        check("R8 evidence_on_disk=2 (counted from the active run's evidence dir)",
              j.get("evidence_on_disk") == 2)
        check("R9 the FAIL check is unsupported (cited a missing file)",
              "Save persists the name" in
              (j.get("unsupported_claims") or []))
        check("R10 a verified check is NOT unsupported",
              "Login renders the form" not in
              (j.get("unsupported_claims") or []))

        # --- the report file ---
        rp = os.path.join(work, "ui-test-report-test.md")
        check("R11 report file written in CWD", os.path.isfile(rp))
        if os.path.isfile(rp):
            body = open(rp, encoding="utf-8").read()
            check("R12 report flags MISSING EVIDENCE",
                  "MISSING EVIDENCE (cited but not on disk):** "
                  "runs/%s/evidence/009_missing.png" % runid in body)
            check("R13 report renders the tool-call log (3 rows)",
                  body.count("| `screenshot` |") >= 1
                  and "navigate" in body and "session_start" in body)
            check("R14 report cites only on-disk evidence for PASS",
                  "![check 1](runs/%s/evidence/001_ok.png)" % runid in body)
            check("R15 report does NOT embed the missing file as an image",
                  "![check 2](runs/%s/evidence/009_missing.png)" % runid
                  not in body)
        else:
            check("R12-R15 (no report to inspect)", False)

        failed = [n for n, c in results if not c]
        print("---")
        print("report_write CONTRACT: %d/%d pass"
              % (len(results) - len(failed), len(results)))
        if failed:
            print("FAILED:", failed)
            return 1
        return 0
    finally:
        shutil.rmtree(work, ignore_errors=True)


if __name__ == "__main__":
    sys.exit(main())
