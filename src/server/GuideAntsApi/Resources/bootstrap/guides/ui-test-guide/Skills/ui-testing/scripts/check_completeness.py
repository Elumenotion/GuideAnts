#!/usr/bin/env python3
"""check_completeness.py - does the ui-testing catalogue span the client?

Static, no app needed. Five checks, each a diff against the client source.
The client's tour system (data-tour-id) is deliberately NOT an oracle here:
it is aged, partial and possibly wrong. Tour-ids are a locator hint only;
claim-side accuracy of cited tour-ids is verify_refs.py's job (GONE/MOVED).

  ROUTES    every client route (components/AppContent.tsx) is documented in
            references/routes.md, and every route routes.md documents exists
            in the client. :param segments compare literally; the * catch-all
            is dropped; a leading slash is optional.
  PAGES     every top-level pages/<Name>.tsx is named in some reference
            (plain or inside a `{A,B}.tsx` brace group).
  GATE-NO-CITE (hard)
            a catalogue row whose A/C/R cells make a DIFFERENTIAL role claim
            (a role excluded or absent, a role-only gate, a rendered-but-inert
            note) resolves to no file at all - not in its own row, and no
            file:line is named on any line above it (bare :N cites inherit
            the last file named on or above the row, same rule
            verify_refs.py applies).
  GATE-TOKEN (review, not fatal)
            such a row resolves to a file that contains no role-gate token
            (canEdit, isOwner, requireAdmin, adminOnly, {false &&, ...) ANY-
            WHERE. The citation pins the control (verify_refs.py checks the
            line exists); this check asks whether the file that renders the
            control has any gate logic at all. No gate logic in the file and
            a differential claim = open the source and check by hand.
  UNMAPPED  two directions, no half-coverage:
            a) (hard) a table row in an area file cites a line inside a file
               screens.md declares unmapped (per-provider Settings forms,
               the guide editor tab CONTENT files, the publish dialog
               per-tab field files). Shell-level files (editor shell,
               EditorTabs, the unsaved dialog, dialog tab headers) stay
               mappable.
            b) (hard) a declared-unmapped file no longer exists in the
               client (stale declaration).

Usage: python3 check_completeness.py --skill . --client <repo>/src/client/src
Exit 0 when no hard findings (review items are printed, not fatal);
exit 1 on any hard finding. Stdlib only.
"""
import argparse
import json
import os
import re
import sys

ROUTE_CLIENT = re.compile(r'<Route\b[^>]*?path="([^"]+)"', re.S)
DOC_PATH = re.compile(r'`(/[a-zA-Z0-9/_:-]*[a-zA-Z0-9-]|/)`')
BRACE_TSX = re.compile(r'`[A-Za-z0-9_./-]*\{([A-Za-z0-9_,]+)\}\.tsx`')
# file:line, optional range and comma lists: `F.tsx:933,999`
CITE = re.compile(r"`?([A-Za-z0-9_./-]+\.(?:tsx|ts))`?:(\d+(?:-\d+)?(?:,\d+(?:-\d+)*)*)`?")
# bare :line (optionally comma list) - inherits its file from the last
# file named on or above the row
BARE = re.compile(r"`:(\d+(?:-\d+)?(?:,\d+(?:-\d+)*)*)`")
# any `name.tsx` mention (no line) - for context tracking
NAME_TSX = re.compile(r"`([A-Za-z0-9_./-]+\.tsx)`")

GATE_TOKENS = [
    "canEdit", "isOwner", "isUserOwner", "isCurrentUserOwner",
    "isCurrentUser", "requireAdmin", "requireEditor",
    "canCreateContent", "mustChangePassword", "Role.", "Role.Admin",
    ".role", "role ===", "role !==", "isAdmin", "adminOnly", "hasRole",
    "{false &&", "isGuide", "isPending",
]

# screens.md's declared-unmapped areas, as concrete client files.
UNMAPPED_DIRS = [
    "pages/settings/components/catalog/providers/",
    "components/guides/configTabs/",
]
UNMAPPED_FILES = [
    # guide editor tab CONTENT (Configuration parameters, Tools, Skills,
    # Crew, Environment, Authentication)
    "components/guides/editor/ConfigurationTab.tsx",
    "components/guides/editor/ConfigParams.tsx",
    "components/guides/editor/ToolsTab.tsx",
    "components/guides/editor/CrewTab.tsx",
    "components/guides/editor/AuthConfig.tsx",
    "components/guides/editor/EnvironmentConfig.tsx",
    "components/guides/editor/skills/",
]

# A/C/R cells that claim UNIFORM visibility - no gate expected.
UNIFORM = {
    "", "\u2713", "all", "all / a/c", "a, c, r",
    "shown to readers too", "rendered to all",
}

# Area files whose TABLE ROWS are the control catalogues.
CATALOGUE = {"auth.md", "navigation.md", "settings.md",
             "project.md", "notebook.md", "guides.md"}


def read(path):
    try:
        with open(path, encoding="utf-8") as fh:
            return fh.read()
    except OSError:
        return None


def norm_path(p):
    p = "/" + p.lstrip("/")
    if p != "/" and p.endswith("/"):
        p = p.rstrip("/")
    return p


def ref_text(skill_dir, name):
    if name == "SKILL.md":
        return read(os.path.join(skill_dir, name)) or ""
    if name.startswith("references/"):
        name = name[len("references/"):]
    return read(os.path.join(skill_dir, "references", name)) or ""


def all_ref_texts(skill_dir):
    out = [("SKILL.md", read(os.path.join(skill_dir, "SKILL.md")) or "")]
    refs = os.path.join(skill_dir, "references")
    if os.path.isdir(refs):
        for f in sorted(os.listdir(refs)):
            if f.endswith(".md"):
                out.append(("references/" + f,
                            read(os.path.join(refs, f)) or ""))
    return out


# ------------------------------------------------------------ client index
def build_index(client_src):
    """basename -> [paths] and relpath -> path, built ONCE."""
    by_base, by_rel = {}, {}
    for root, dirs, files in os.walk(client_src):
        dirs[:] = [d for d in dirs
                   if d not in ("node_modules", "__tests__", "dist")]
        for f in files:
            if not f.endswith((".tsx", ".ts")):
                continue
            p = os.path.join(root, f)
            by_base.setdefault(f, []).append(p)
            by_rel[os.path.relpath(p, client_src).replace(os.sep, "/")] = p
    return by_base, by_rel


def find_file(idx, raw):
    """Resolve a cited file name -> (path or None, ambiguous:bool).
    Bare-name ambiguity takes hits[0] of the deterministic walk, the
    same rule verify_refs.py resolve() applies."""
    by_base, by_rel = idx
    if "/" in raw:
        p = by_rel.get(raw)
        if p:
            return p, False
        hits = [x for x in by_base.get(os.path.basename(raw), [])
                if x.replace(os.sep, "/").endswith(raw)]
        if len(hits) == 1:
            return hits[0], False
        if len(hits) > 1:
            return hits[0], True
        return None, False
    hits = by_base.get(raw, [])
    if len(hits) == 1:
        return hits[0], False
    if len(hits) > 1:
        return hits[0], True
    return None, False


def is_unmapped(idx, client_src, raw):
    p, _amb = find_file(idx, raw)
    if not p:
        return False
    rel = os.path.relpath(p, client_src).replace(os.sep, "/")
    for d in UNMAPPED_DIRS:
        if rel.startswith(d):
            return True
    for f in UNMAPPED_FILES:
        if f.endswith("/"):
            if rel.startswith(f):
                return True
        elif rel == f:
            return True
    return False


# ---------------------------------------------------------------- routes
def client_routes(client_src):
    text = read(os.path.join(client_src, "components", "AppContent.tsx"))
    if text is None:
        return None
    out = set()
    for p in ROUTE_CLIENT.findall(text):
        if p.strip() == "*":
            continue
        out.add(norm_path(p))
    return out


def doc_routes(skill_dir):
    """routes.md is the route map; its backticked /paths count."""
    text = ref_text(skill_dir, "references/routes.md")
    return {norm_path(p) for p in DOC_PATH.findall(text)}


# ---------------------------------------------------------------- pages
def client_pages(client_src):
    d = os.path.join(client_src, "pages")
    if not os.path.isdir(d):
        return None
    return sorted(f[:-4] for f in os.listdir(d) if f.endswith(".tsx"))


def mentioned_pages(skill_dir):
    names = set()
    for _name, text in all_ref_texts(skill_dir):
        for m in re.finditer(r'\b([A-Z][A-Za-z0-9_]*)\.tsx\b', text):
            names.add(m.group(1))
        for members in BRACE_TSX.findall(text):
            for mem in members.split(","):
                names.add(mem.strip())
    return names


# ---------------------------------------------------------------- gates
def cells_of(line):
    return [c.strip() for c in line.strip().strip("|").split("|")]


def is_separator(line):
    return line.startswith("|") and set(
        line.replace("|", "").replace(" ", "")) <= set("-:")


def differential(cells, role_cols):
    for j in role_cols:
        if j < len(cells):
            v = re.sub(r"[*`]+", "", cells[j]).strip().lower()
            if v and v not in UNIFORM:
                return True
    return False


def file_context(text):
    """lineno -> the last file named (with or without a line number) on
    or above that line. Bare :N cites inherit this, same rule
    verify_refs.py applies."""
    ctx, cur = {}, None
    for i, line in enumerate(text.split("\n"), 1):
        for m in CITE.finditer(line):
            cur = m.group(1)
        for m in NAME_TSX.finditer(line):
            cur = m.group(1)
        ctx[i] = cur
    return ctx


def gate_check(skill_dir, idx, client_src, findings, reviews):
    refs = os.path.join(skill_dir, "references")
    stats = {"role_tables": 0, "role_rows": 0, "differential": 0,
             "no_citation": 0, "cited": 0, "file_has_no_gate": 0}
    for ref in sorted(f for f in os.listdir(refs) if f.endswith(".md")):
        text = read(os.path.join(refs, ref)) or ""
        lines = text.split("\n")
        ctx = file_context(text)
        i = 0
        while i < len(lines):
            line = lines[i]
            if not line.startswith("|"):
                i += 1
                continue
            hdr = [re.sub(r"[*`]", "", c).strip() for c in cells_of(line)]
            ac = [j for j, c in enumerate(hdr) if c in ("A", "C", "R")]
            vto = [j for j, c in enumerate(hdr)
                   if "Visible to" in c or c == "Roles"]
            # A role table is the A,C,R triple, or a Visible-to/Roles
            # column. A lone "A" cell elsewhere (a Key column, initials)
            # is not a role claim.
            is_role_tbl = vto or (len(ac) == 3 and len(vto) == 0)
            if not is_role_tbl:
                i += 1
                continue
            stats["role_tables"] += 1
            i += 1
            while i < len(lines) and lines[i].startswith("|"):
                row = lines[i]
                i += 1  # advance before any continue: no spin
                if is_separator(row):
                    continue
                cells = cells_of(row)
                stats["role_rows"] += 1
                if not differential(cells, ac or vto):
                    continue
                stats["differential"] += 1
                raw, spec = None, None
                for c in cells:
                    m = CITE.search(c)
                    if m:
                        raw, spec = m.group(1), m.group(2)
                        break
                if raw is None:
                    m = BARE.search(" | ".join(cells))
                    if m:
                        spec = m.group(1)
                        raw = ctx.get(i)
                control = re.sub(r"\*+", "", cells[0]).strip()[:60]
                if raw is None:
                    # No cite in the row itself: the table's gate may be
                    # cited once in the lead-in above it (the Settings
                    # tabs table). The row then stands on the context
                    # file - check the whole file, not a line window.
                    raw = ctx.get(i)
                    spec = None
                if raw is None:
                    stats["no_citation"] += 1
                    findings.append(
                        "GATE-NO-CITE: %s:%d row %r makes a differential "
                        "A/C/R claim but resolves to no file - not in "
                        "its row, and no file is named on or above the "
                        "row" % (ref, i, control))
                    continue
                p, _amb = find_file(idx, raw)
                stats["cited"] += 1
                if p is None:
                    continue  # verify_refs CITE reports bad paths
                ftext = read(p) or ""
                if not any(t in ftext for t in GATE_TOKENS):
                    stats["file_has_no_gate"] += 1
                    reviews.append(
                        "GATE-TOKEN: %s:%d row %r cites %s:%s but the "
                        "file contains no role-gate token at all - "
                        "verify the A/C/R split by hand (the gate may "
                        "live elsewhere, e.g. on the route)"
                        % (ref, i, control, raw, spec))
    return stats


# ---------------------------------------------------------------- unmapped
def unmapped_check(skill_dir, idx, client_src, findings):
    stats = {"files_checked": 0, "citations_into_unmapped": 0}
    for f in UNMAPPED_FILES:
        if f.endswith("/"):
            ok = os.path.isdir(os.path.join(client_src, f))
        else:
            ok = os.path.isfile(os.path.join(client_src, f))
        if not ok:
            findings.append(
                "UNMAPPED: screens.md's declared-unmapped area %s no "
                "longer exists in the client (stale declaration)"
                % f.rstrip("/"))
        else:
            stats["files_checked"] += 1
    for d in UNMAPPED_DIRS:
        dp = os.path.join(client_src, d)
        if not (os.path.isdir(dp)
                and any(f.endswith(".tsx") for f in os.listdir(dp))):
            findings.append(
                "UNMAPPED: screens.md declares %s unmapped but the "
                "client has no such files (stale declaration)"
                % d.rstrip("/"))
        else:
            stats["files_checked"] += 1
    for ref, text in all_ref_texts(skill_dir):
        if os.path.basename(ref) not in CATALOGUE:
            continue
        for i, line in enumerate(text.split("\n"), 1):
            if not line.startswith("|") or is_separator(line):
                continue  # prose mentions are not mapping rows
            for m in CITE.finditer(line):
                if is_unmapped(idx, client_src, m.group(1)):
                    stats["citations_into_unmapped"] += 1
                    findings.append(
                        "UNMAPPED: %s:%d cites %s:%s in a table row - "
                        "screens.md declares that file unmapped "
                        "(half-coverage: narrow the declaration or "
                        "drop the row)"
                        % (ref, i, m.group(1), m.group(2)))
    return stats


# ---------------------------------------------------------------- main
def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--skill", default=".")
    ap.add_argument("--client", required=True)
    a = ap.parse_args()
    if not os.path.isdir(a.client):
        print(json.dumps({"ok": False,
                          "error": "client src not found: %s" % a.client}))
        return 1
    skill_dir = os.path.abspath(a.skill)
    client_src = os.path.abspath(a.client)
    findings, reviews = [], []
    idx = build_index(client_src)

    rc = client_routes(client_src)
    if rc is None:
        findings.append(
            "ROUTES: components/AppContent.tsx not found under --client")
        route_stats = {"client_routes": 0, "documented_routes": 0}
    else:
        rd = doc_routes(skill_dir)
        uncovered, phantom = sorted(rc - rd), sorted(rd - rc)
        for p in uncovered:
            findings.append(
                "ROUTES: client route %s is not documented in routes.md" % p)
        for p in phantom:
            findings.append(
                "ROUTES: routes.md documents %s but the client has no "
                "such route" % p)
        route_stats = {"client_routes": len(rc),
                       "documented_routes": len(rd),
                       "uncovered": uncovered, "phantom": phantom}

    cp = client_pages(client_src)
    if cp is None:
        findings.append("PAGES: pages/ not found under --client")
        page_stats = {"client_pages": 0, "unmapped": []}
    else:
        ment = mentioned_pages(skill_dir)
        unmapped = [n for n in cp if n not in ment]
        for n in unmapped:
            findings.append(
                "PAGES: pages/%s.tsx is never named in any reference" % n)
        page_stats = {"client_pages": len(cp), "unmapped": unmapped}

    gate_stats = gate_check(skill_dir, idx, client_src, findings, reviews)
    unmapped_stats = unmapped_check(skill_dir, idx, client_src, findings)

    out = {"ok": not findings,
           "routes": route_stats,
           "pages": page_stats,
           "role_gates": gate_stats,
           "unmapped": unmapped_stats,
           "hard_findings": len(findings),
           "review_items": len(reviews)}
    print(json.dumps(out, indent=2))
    for f in findings:
        print("HARD - " + f)
    for r in reviews:
        print("REVIEW - " + r)
    return 0 if not findings else 1


if __name__ == "__main__":
    sys.exit(main())
