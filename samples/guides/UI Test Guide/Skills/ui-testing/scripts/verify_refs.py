#!/usr/bin/env python3
"""verify_refs.py - prove the ui-testing references match reality.

CLIENT (src/client/src) - routes, controls, visible text:
  ROUTER  every references/*.md is routed by SKILL.md and every routed name
          exists. References load only by exact name via skills_read, so an
          unrouted file is unreachable knowledge.
  CITE    every cited file resolves (exact path, unique path suffix, unique
          filename). An ambiguous bare name is reported so the row cites a path.
  LINE    every cited line number is inside the file it points at.
  GONE    a verbatim visible-text claim appears nowhere in the client. Claims:
            - **"Label"** and “Label”                on any line
            - every bold label in a table row's FIRST cell (the Control column,
              which carries the control's own on-screen name)
            - data-tour-id / data-testid / aria-label / placeholder values,
              and `GET|POST /route` endpoints
          A row that quotes an inline ${...} template and says "renders as" is
          composed at run time and is exempt (counted, not checked).
  MOVED   --strict only: claim exists in the client but not in any file cited
          on that line, i.e. the row's pointer drifted.

TESTER - the tool names and BLOCKED codes this skill tells the judge to expect.
The implementation is NOT in this repo (it ships in the deployed assistant
package), so these checks run only when --tester points at it; otherwise the
result says "absent" instead of silently passing.
  TOOL  a backticked snake_case identifier the skill names that is neither a
        tester tool, a declared parameter, nor a known environment tool.
  CODE  a BLOCKED code in the skill's BLOCKED-codes table that the tester
        never emits.

Usage: python3 verify_refs.py --skill . --client <repo>/src/client/src
              [--tester <dir-or-file>]... [--strict]
Exit 0 clean, 1 findings. Stdlib only.
"""
import argparse
import json
import os
import re
import sys

CITE = re.compile(r"`?([A-Za-z0-9_./-]+\.(?:tsx|ts))`?:(\d+)(?:-\d+)?")
BARE = re.compile(r"`:(\d+)(?:-\d+)?`")
FILE_ANY = re.compile(r"([A-Za-z0-9_./-]+\.(?:tsx|ts))")
ROUTED = re.compile(r"`(?:references/)?([a-z0-9-]+\.md)`")

VALUE_PATTERNS = [                      # values, not attribute syntax
    re.compile(r'data-tour-id\s*=\s*"?([a-z0-9._-]{4,})"?'),
    re.compile(r'data-testid\s*=\s*"?([a-z0-9._-]{4,})"?'),
    re.compile(r'aria-label\s*=\s*"?([A-Z][^"\]]{3,40})"?'),
    re.compile(r'placeholder\s*=\s*"?([^"\]]{4,60})"?'),
    re.compile(r'\b(?:GET|POST)\s(/[a-z0-9/_{}:-]+)'),
]
QUOTED_TYPO = re.compile("\u201c([^\u201d]{4,60})\u201d")
QUOTED_BOLD = re.compile(r'\*\*"([^"]{3,60})"\*\*')
BOLD = re.compile(r'\*\*([^*`|]{3,45})\*\*')
TEMPLATE_ON_LINE = re.compile(r'`[^`]*\$\{[^`]*`')
SNAKE = re.compile(r"`([a-z][a-z0-9]*(?:_[a-z0-9]+)+)`")
ELLIPSES = ("\u2026", "...")
ENV_TOOLS = {"skills_read", "skills_list", "run_python", "run_bash", "file_path"}
# Only these files describe on-screen controls, so only their first table column
# asserts visible text. routes/conventions/screens/report-contract name routes,
# mechanisms and verdicts (PASS, BLOCKED...) that never appear in the client.
CATALOGUE = {"auth.md", "navigation.md", "settings.md",
             "project.md", "notebook.md", "guides.md"}


def read(path):
    try:
        with open(path, encoding="utf-8") as fh:
            return fh.read()
    except OSError:
        return None


def present(lit, text):
    if not text:
        return False
    if lit in text:
        return True
    for a, b in ((ELLIPSES[0], ELLIPSES[1]), (ELLIPSES[1], ELLIPSES[0])):
        if a in lit and lit.replace(a, b) in text:
            return True
    return False


def first_cell(line):
    if not line.startswith("|"):
        return ""
    cells = [c.strip() for c in line.strip("|").split("|")]
    if len(cells) < 2 or set(cells[0]) <= set("-: "):
        return ""
    return cells[0]


def attribute_claims(line):
    return [m.group(1) for pat in VALUE_PATTERNS for m in pat.finditer(line)]


def quoted_claims(line):
    return [m.group(1) for rx in (QUOTED_BOLD, QUOTED_TYPO) for m in rx.finditer(line)]


def is_composed(line):
    return "renders as" in line and bool(TEMPLATE_ON_LINE.search(line))


def index_client(client_src):
    idx = {}
    for root, dirs, files in os.walk(client_src):
        dirs[:] = [d for d in dirs if d not in ("node_modules", "__tests__", "dist")]
        for f in files:
            if f.endswith((".tsx", ".ts")):
                idx.setdefault(f, []).append(os.path.join(root, f))
    return idx


def resolve(raw, idx, last_dir, client_src):
    if "/" in raw:
        exact = os.path.normpath(os.path.join(client_src, raw))
        if os.path.isfile(exact):
            return exact
        needle = raw.replace("/", os.sep)
        hits = [p for paths in idx.values() for p in paths if p.endswith(needle)]
    else:
        hits = idx.get(raw, [])
    if len(hits) == 1:
        return hits[0]
    if last_dir:
        near = [h for h in hits if os.path.dirname(h) == last_dir]
        if len(near) == 1:
            return near[0]
    return None


def check_router(skill_dir, findings):
    body = read(os.path.join(skill_dir, "SKILL.md"))
    if body is None:
        findings.append("ROUTER: SKILL.md not found")
        return
    named = {m.group(1) for m in ROUTED.finditer(body)}
    refs = os.path.join(skill_dir, "references")
    on_disk = {f for f in os.listdir(refs) if f.endswith(".md")}
    for miss in sorted(named - on_disk):
        findings.append("ROUTER: SKILL.md routes references/%s which does not exist" % miss)
    for unr in sorted(on_disk - named):
        findings.append("ROUTER: references/%s exists but SKILL.md never names it (unreachable)" % unr)


def check_client(skill_dir, client_src, strict, findings):
    refs_dir = os.path.join(skill_dir, "references")
    idx = index_client(client_src)
    cache = {}
    stats = {"cites": 0, "files": set(), "claims": 0, "composed": 0}
    pending = []          # (ref, lineno, claims, cited_paths or None)

    def load(path):
        if path not in cache:
            cache[path] = read(path) if path else None
            if path:
                stats["files"].add(path)
        return cache[path]

    for ref in sorted(f for f in os.listdir(refs_dir) if f.endswith(".md")):
        text = read(os.path.join(refs_dir, ref)) or ""
        last_file = last_dir = None
        for i, line in enumerate(text.split("\n"), start=1):
            named = [(m.start(), m.group(1)) for m in FILE_ANY.finditer(line)]
            cites = list(CITE.finditer(line))
            targets = [(m.group(1), int(m.group(2))) for m in cites]
            for m in BARE.finditer(line):
                prior = [r for pos, r in named if pos <= m.start()]
                owner = prior[-1] if prior else last_file
                if owner:
                    targets.append((owner, int(m.group(1))))

            line_paths = []
            for raw, ln in targets:
                path = resolve(raw, idx, last_dir, client_src)
                if load(path) is None:
                    cand = ", ".join(sorted(os.path.relpath(h, client_src)
                                            for h in idx.get(os.path.basename(raw), [])))
                    findings.append("CITE: %s:%d cannot resolve %s%s"
                                    % (ref, i, raw, (" (candidates: %s)" % cand) if cand else ""))
                    continue
                stats["cites"] += 1
                n = cache[path].count("\n") + 1
                if ln > n:
                    findings.append("LINE: %s:%d cites %s:%d but the file has %d lines"
                                    % (ref, i, raw, ln, n))
                line_paths.append((raw, path))

            if named:
                raw = named[-1][1]
                p = resolve(raw, idx, last_dir, client_src)
                last_file = os.path.basename(raw)
                if p:
                    last_dir = os.path.dirname(p)

            if targets and is_composed(line):
                stats["composed"] += 1
                continue
            claims = attribute_claims(line) + quoted_claims(line)
            # A table row's FIRST cell (the Control column) asserts the control's
            # own on-screen name, on citing rows as well as plain ones.
            if ref in CATALOGUE:
                cell = first_cell(line)
                if cell:
                    claims += [m.group(1).strip(" .:") for m in BOLD.finditer(cell)]
            if claims:
                pending.append((ref, i, claims, line_paths or None))

    corpus = []
    for paths in idx.values():
        for path in paths:
            corpus.append((path, cache[path] if path in cache else read(path)))

    seen = set()
    for ref, i, claims, line_paths in pending:
        for lit in claims:
            if len(lit) <= 3 or (ref, i, lit) in seen:
                continue
            seen.add((ref, i, lit))
            stats["claims"] += 1
            if line_paths and any(present(lit, cache[p]) for _r, p in line_paths):
                continue
            if not line_paths and any(present(lit, t) for _p, t in corpus):
                continue
            elsewhere = [p for p, t in corpus if present(lit, t)]
            if not elsewhere:
                findings.append("GONE: %s:%d claims %r verbatim; it appears nowhere in the client"
                                % (ref, i, lit))
            elif strict and line_paths:
                best = min(elsewhere, key=lambda p: len(p.split(os.sep)))
                findings.append("MOVED: %s:%d claims %r - not in any file cited there, but in %s"
                                % (ref, i, lit, os.path.relpath(best, client_src)))
    return stats


def load_tester(paths):
    files = []
    for p in paths:
        if os.path.isdir(p):
            for root, dirs, fns in os.walk(p):
                dirs[:] = [d for d in dirs if d not in ("node_modules", "__pycache__")]
                files += [os.path.join(root, f) for f in fns
                          if f.startswith("uit_") or f.endswith(".json") or f == "instructions.md"]
        elif os.path.isfile(p):
            files.append(p)
    blob = "\n".join(t for t in (read(f) for f in files) if t)
    if not blob:
        return None
    tools = {m.group(1) for m in re.finditer(r"def ([a-z][a-z0-9_]+)\s*\(", blob)}
    tools |= {m.group(1) for m in re.finditer(r'"operationId"\s*:\s*"([a-z_]+)"', blob)}
    params = {m.group(1) for m in re.finditer(r'"([a-z][a-z0-9_]+)"\s*:\s*S\(', blob)}
    codes = {m.group(1) for m in re.finditer(r'blocked\(\s*"([a-z][a-z0-9-]{3,})"', blob)}
    codes |= {m.group(1) for m in re.finditer(r'(?:BLOCKED|ERROR)\s*/\s*([A-Za-z][a-z0-9-]{3,})', blob)}
    return {"tools": tools, "params": params, "codes": codes, "files": len(files), "blob": blob}


def check_tester(skill_dir, contract, findings):
    text = read(os.path.join(skill_dir, "SKILL.md")) or ""
    refs = os.path.join(skill_dir, "references")
    for f in sorted(os.listdir(refs)):
        if f.endswith(".md"):
            text += "\n" + (read(os.path.join(refs, f)) or "")
    stats = {"tools": 0, "codes": 0}
    known = contract["tools"] | contract["params"] | ENV_TOOLS
    for tok in sorted(set(SNAKE.findall(text)) - ENV_TOOLS):
        stats["tools"] += 1
        if tok not in known and tok not in contract["blob"]:
            findings.append("TOOL: %r is named by the skill but is neither a tester tool nor a "
                            "declared parameter" % tok)
    in_section = False
    for line in text.split("\n"):
        if line.startswith("#"):
            in_section = "BLOCKED codes" in line
            continue
        if not in_section or not line.startswith("|"):
            continue
        for cell in line.strip("|").split("|")[:1]:
            for code in re.findall(r"`([a-z][a-z0-9-]{3,})`", cell):
                stats["codes"] += 1
                if code not in contract["codes"] and code not in contract["blob"]:
                    findings.append("CODE: BLOCKED code %r is documented but the tester never "
                                    "emits it" % code)
    return stats


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--skill", default=".")
    ap.add_argument("--client", required=True)
    ap.add_argument("--tester", action="append", default=[])
    ap.add_argument("--strict", action="store_true")
    a = ap.parse_args()
    if not os.path.isdir(a.client):
        print(json.dumps({"ok": False, "error": "client src not found: %s" % a.client}))
        return 1
    findings = []
    check_router(a.skill, findings)
    stats = check_client(a.skill, a.client, a.strict, findings)
    out = {"ok": True,
           "citations_checked": stats["cites"],
           "source_files_touched": len(stats["files"]),
           "verbatim_claims_checked": stats["claims"],
           "composed_rows_exempt": stats["composed"],
           "tester_contract": "absent"}
    if a.tester:
        contract = load_tester(a.tester)
        if contract is None:
            findings.append("TESTER: --tester given but no readable implementation files found")
            out["tester_contract"] = "not-found"
        else:
            t = check_tester(a.skill, contract, findings)
            out["tester_contract"] = "checked"
            out["tester_files"] = contract["files"]
            out["tester_tools_checked"] = t["tools"]
            out["tester_codes_checked"] = t["codes"]
    out["ok"] = not findings
    out["findings"] = len(findings)
    print(json.dumps(out, indent=2))
    for f in findings:
        print("- " + f)
    return 0 if not findings else 1


if __name__ == "__main__":
    sys.exit(main())
