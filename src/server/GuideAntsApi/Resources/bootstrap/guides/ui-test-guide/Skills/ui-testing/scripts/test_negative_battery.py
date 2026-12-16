#!/usr/bin/env python3
"""test_negative_battery.py - prove the checkers can fail.

A checker that never fails proves nothing. This script mutates a SCRATCH
copy of the skill (and, where needed, a scratch client) so that each known
failure mode exists, runs the real checker against it, and asserts the
corresponding finding fires. The real skill and client are never modified.

verify_refs.py negatives (the ad-hoc battery, codified):
  T1 GONE   a verbatim label that appears nowhere in the client
  T2 MOVED   --strict: a label that exists, but not in the file cited
  T3 CITE   a control name that resolves to no client file
  T4 LINE   a citation past the end of the file it points at
  T5 ROUTER a reference file SKILL.md never routes (unreachable)
  T6 TOOL    --tester: a tool name the tester does not expose
  T7 CODE    --tester: a BLOCKED code the tester never emits

check_completeness.py negatives:
  T8  ROUTES uncovered  (client route missing from routes.md)
  T9  ROUTES phantom    (routes.md route missing from the client)
  T10 PAGES unmapped    (a pages/*.tsx never named in any reference)
  T11 GATE-NO-CITE      (differential A/C/R row with no resolvable cite)
  T12 UNMAPPED          (table row citing a declared-unmapped file)
  T13 UNMAPPED stale    (a declared-unmapped client file deleted)
  T14 GATE-TOKEN review (row cites a file with no gate logic anywhere)
  T17 tour-id MOVED (a data-tour-id that exists in the client but not in
      the file the row cites - the standing drift check, --strict)

Usage: python3 test_negative_battery.py --skill . --client <repo>/src/client/src
       [--tester <dir with uit_*.py + spec>]
Exit 0 when every negative fires, 1 otherwise. Stdlib only.
"""
import argparse
import json
import os
import re
import shutil
import subprocess
import sys
import tempfile

HERE = os.path.dirname(os.path.abspath(__file__))
VERIFY = os.path.join(HERE, "verify_refs.py")
COMPLETE = os.path.join(HERE, "check_completeness.py")


def copytree(src, dst):
    shutil.rmtree(dst, ignore_errors=True)
    os.makedirs(dst)
    for root, dirs, files in os.walk(src):
        rel = os.path.relpath(root, src)
        d2 = os.path.join(dst, rel) if rel != "." else dst
        os.makedirs(d2, exist_ok=True)
        for f in files:
            s = os.path.join(root, f)
            t2 = os.path.join(d2, f)
            if os.path.islink(s):
                os.symlink(os.readlink(s), t2)
            else:
                shutil.copy2(s, t2)


def run_script(script, args):
    p = subprocess.run([sys.executable, script] + args,
                       capture_output=True, text=True, timeout=600)
    return p.stdout + p.stderr


def fresh_skill(base, name):
    d = os.path.join(base, name, "skill")
    copytree(SKILL, d)
    shutil.rmtree(os.path.join(d, "scripts", "__pycache__"),
                  ignore_errors=True)
    return d


def fresh_client(base, name):
    d = os.path.join(base, name, "client")
    copytree(CLIENT, d)
    t = open(os.path.join(d, "components", "AppContent.tsx")).read()
    assert len(re.findall(r'<Route\b[^>]*?path="([^"]+)"', t)) == 37, \
        "scratch client incomplete"
    return d


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--skill", default=".")
    ap.add_argument("--client", required=True)
    ap.add_argument("--tester", default="")
    ap.add_argument("--work", default="")
    a = ap.parse_args()
    global SKILL, CLIENT
    SKILL = os.path.abspath(a.skill)
    CLIENT = os.path.abspath(a.client)
    tester = os.path.abspath(a.tester) if a.tester else ""
    base = a.work or tempfile.mkdtemp(prefix="uit-neg-")

    results = []

    def check(name, needle, out):
        ok = needle in out
        results.append((name, ok))
        print(("PASS  " if ok else "FAIL  ") + name, flush=True)
        if not ok:
            print("      expected: %r" % needle[:110])
            print("      got:      %s"
                  % " | ".join(out.splitlines()[:5]))

    def vr(skill, *extra):
        return run_script(VERIFY,
                          ["--skill", skill, "--client", CLIENT] + list(extra))

    # ---- verify_refs.py negatives -------------------------------
    sk = fresh_skill(base, "t1")
    p = os.path.join(sk, "references", "navigation.md")
    s = open(p).read()
    s += "\n| **Totally Fake Control Label** | `x` | all | `pages/Home.tsx:1` |\n"
    open(p, "w").write(s)
    check("T1 GONE (fake label)",
          "claims 'Totally Fake Control Label' verbatim", vr(sk))

    sk = fresh_skill(base, "t2")
    p = os.path.join(sk, "references", "navigation.md")
    s = open(p).read()
    # 'Sign in with your GuideAnts account.' exists in exactly one client
    # file (Login.tsx), so citing Home.tsx for it is a clean MOVED, not
    # an ambiguity (Home.tsx matches several files -> CITE, not MOVED).
    s += ("\n| **Sign in with your GuideAnts account.** | `x` | all | "
          "`pages/Home.tsx:1` |\n")
    open(p, "w").write(s)
    out = vr(sk, "--strict")
    check("T2 MOVED (label in wrong file, --strict)",
          "claims 'Sign in with your GuideAnts account' - not in any "
          "file cited there", out)  # note: first_cell strips trailing .

    sk = fresh_skill(base, "t3")
    p = os.path.join(sk, "references", "navigation.md")
    s = open(p).read()
    s += "\n| **Fake cite control** | `x` | all | `pages/NopeDoesNotExist.tsx:1` |\n"
    open(p, "w").write(s)
    check("T3 CITE (unresolvable file)",
          "cannot resolve pages/NopeDoesNotExist.tsx", vr(sk))

    sk = fresh_skill(base, "t4")
    p = os.path.join(sk, "references", "navigation.md")
    s = open(p).read()
    s += "\n| **Past EOF control** | `x` | all | `pages/Home.tsx:99999` |\n"
    open(p, "w").write(s)
    check("T4 LINE (past EOF)",
          "cites pages/Home.tsx:99999 but the file has", vr(sk))

    sk = fresh_skill(base, "t5")
    open(os.path.join(sk, "references", "stray-unrouted.md"), "w").write(
        "# stray\n\nUnreachable knowledge.\n")
    check("T5 ROUTER (unrouted reference)",
          "references/stray-unrouted.md exists but SKILL.md never names it",
          vr(sk))

    if tester:
        sk = fresh_skill(base, "t6")
        p = os.path.join(sk, "references", "conventions.md")
        s = open(p).read()
        s = s.replace("There is no drag, no file-chooser",
                      "There is `totally_fake_tool_xyz`, no drag, no file-chooser")
        open(p, "w").write(s)
        out = vr(sk, "--tester", tester)
        check("T6 TOOL (tester does not expose it)",
              "'totally_fake_tool_xyz' is named by the skill", out)

        sk = fresh_skill(base, "t7")
        p = os.path.join(sk, "references", "conventions.md")
        s = open(p).read()
        # The CODE check only reads rows inside the section whose heading
        # contains "BLOCKED codes" - the row must go INSIDE that table,
        # not after the next heading (where it would not be scanned).
        anchor = "| **yours** \u2014 use a run-relative path |"
        assert anchor in s, "codes table anchor moved"
        s = s.replace(anchor,
                      anchor + ("\n| `totally-fake-code-xyz` | invented "
                                 "| **yours** |"))
        open(p, "w").write(s)
        out = vr(sk, "--tester", tester)
        # NOTE: real BLOCKED codes are hyphenated (wait-timed-out); the
        # CODE scanner matches [a-z0-9-] tokens. A hyphenated fake code
        # is the faithful negative - an underscore one would be caught by
        # the TOOL scanner instead, masking this path.
        check("T7 CODE (tester never emits it)",
              "BLOCKED code 'totally-fake-code-xyz'", out)
    else:
        print("SKIP  T6/T7 (--tester not given; contract negatives need it)")

    # ---- check_completeness.py negatives ------------------------
    sk = fresh_skill(base, "t8")
    p = os.path.join(sk, "references", "routes.md")
    s = open(p).read().replace("`/usage`", "`/usage-dash`")
    open(p, "w").write(s)
    out = run_script(COMPLETE, ["--skill", sk, "--client", CLIENT])
    check("T8 ROUTES uncovered",
          "client route /usage is not documented in routes.md", out)

    sk = fresh_skill(base, "t9")
    p = os.path.join(sk, "references", "routes.md")
    s = open(p).read()
    s += "\n| `/definitely/not/a/route` | phantom | `x` |\n"
    open(p, "w").write(s)
    out = run_script(COMPLETE, ["--skill", sk, "--client", CLIENT])
    check("T9 ROUTES phantom",
          "routes.md documents /definitely/not/a/route but the client", out)

    sk = fresh_skill(base, "t10")
    cl = fresh_client(base, "t10")
    os.rename(os.path.join(cl, "pages", "Usage.tsx"),
              os.path.join(cl, "pages", "UsageX.tsx"))
    out = run_script(COMPLETE, ["--skill", sk, "--client", cl])
    check("T10 PAGES unmapped",
          "pages/UsageX.tsx is never named in any reference", out)

    sk = fresh_skill(base, "t11")
    p = os.path.join(sk, "references", "navigation.md")
    s = open(p).read()
    s = re.sub(r"`[A-Za-z0-9_./-]+\.tsx`?[:\d,-]*`?", "X", s)
    s = re.sub(r"`:[\d,-]+`", "X", s)
    open(p, "w").write(s)
    out = run_script(COMPLETE, ["--skill", sk, "--client", CLIENT])
    check("T11 GATE-NO-CITE",
          "GATE-NO-CITE: navigation.md", out)

    sk = fresh_skill(base, "t12")
    p = os.path.join(sk, "references", "settings.md")
    s = open(p).read()
    s += ("\n| **Fake provider field** | `x` | A | "
          "`pages/settings/components/catalog/providers/AnthropicForm.tsx:10` |\n")
    open(p, "w").write(s)
    out = run_script(COMPLETE, ["--skill", sk, "--client", CLIENT])
    check("T12 UNMAPPED (cite into declared-unmapped)",
          "cites pages/settings/components/catalog/providers/"
          "AnthropicForm.tsx:10 in a table row", out)

    sk = fresh_skill(base, "t13")
    cl = fresh_client(base, "t13")
    os.remove(os.path.join(cl, "components", "guides", "editor",
                           "ConfigurationTab.tsx"))
    out = run_script(COMPLETE, ["--skill", sk, "--client", cl])
    check("T13 UNMAPPED stale file",
          "declared-unmapped area "
          "components/guides/editor/ConfigurationTab.tsx no longer exists",
          out)

    sk = fresh_skill(base, "t14")
    p = os.path.join(sk, "references", "navigation.md")
    s = open(p).read()
    m = re.search(r"^\| Usage \|.*$", s, re.M)
    assert m, "Usage row not found"
    new_row = m.group(0).replace("`Home.tsx:469-476`",
                                 "`pages/NotFound.tsx:5`")
    assert new_row != m.group(0)
    open(p, "w").write(s.replace(m.group(0), new_row))
    out = run_script(COMPLETE, ["--skill", sk, "--client", CLIENT])
    check("T14 GATE-TOKEN review",
          "GATE-TOKEN: navigation.md", out)

    # ---- the standing tour-id drift check (Phase 2.1) -----------
    # The drift class caught by hand before: a data-tour-id that exists
    # in the client, but not in the file the row cites.
    sk = fresh_skill(base, "t17")
    p = os.path.join(sk, "references", "navigation.md")
    s = open(p).read()
    # home.tabs.conversations exists in exactly one client file
    # (components/home/TabbedContentArea.tsx), so citing Home.tsx for it
    # is a clean MOVED under --strict - the exact drift class the Home
    # tabs row had by hand before this check existed.
    s += ("\n| Tab fake | `[data-tour-id=home.tabs.conversations]` | all | "
          "`pages/Home.tsx:1` |\n")
    open(p, "w").write(s)
    out = vr(sk, "--strict")
    check("T17 tour-id MOVED (id in client, not in cited file)",
          "claims 'home.tabs.conversations' - not in any file cited there",
          out)

    # ---- control: the REAL skill must be clean ------------------
    out = run_script(COMPLETE, ["--skill", SKILL, "--client", CLIENT])
    check("T15 completeness baseline clean", '"ok": true', out)
    out = vr(SKILL, "--strict")
    check("T16 verify_refs baseline clean", '"findings": 0', out)

    failed = [n for n, ok in results if not ok]
    print("---")
    print("NEGATIVE BATTERY: %d/%d pass" % (len(results) - len(failed),
                                            len(results)))
    if failed:
        print("FAILED:", failed)
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
