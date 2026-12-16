"""Shared runtime for the UI Test Guide browser tools.

Every tool call is a separate Python process, so nothing may live in module
globals. All state is on disk under UITEST_ROOT (the notebook Output dir when
run as a sandbox tool); the browser is a detached Chromium reached over CDP.
"""

import json
import os
import shutil
import socket
import subprocess
import sys
import time
import urllib.request
from pathlib import Path

def _writable_dir(path):
    try:
        if not path.is_dir():
            return False
        probe = path / ".uitest-write-probe"
        probe.write_text("x")
        probe.unlink()
        return True
    except Exception:
        return False


def _resolve_root():
    """Where state and evidence live: the notebook Output directory.

    Sandbox tool Python runs with CWD = the notebook root, and this module sits
    at <notebook>/Resources/ or <notebook>/Resources/crew-<assistant>/, so the
    module path names the notebook root exactly. Only existing, writable
    directories are considered, so evidence is never written into a folder we
    invent. UITEST_ROOT overrides everything.
    """
    env = os.environ.get("UITEST_ROOT", "").strip()
    if env:
        return Path(env).resolve()

    here = Path(__file__).resolve()
    mod_dir = here.parent
    # <notebook>/Resources/crew-X/file.py  or  <notebook>/Resources/file.py
    notebook = None
    if mod_dir.parent.name == "Resources":
        notebook = mod_dir.parent.parent
    elif mod_dir.name == "Resources":
        notebook = mod_dir.parent
    if notebook is not None:
        for candidate in (notebook / "Output", notebook):
            if _writable_dir(candidate):
                return candidate

    if mod_dir.name == "Output" and _writable_dir(mod_dir):
        return mod_dir

    cwd = Path.cwd()
    for candidate in (cwd, cwd / "Output"):
        if _writable_dir(candidate):
            return candidate
    return cwd


ROOT = _resolve_root()
RUNS_ROOT = ROOT / "runs"
CURRENT_RUN_FILE = RUNS_ROOT / "current.json"


def session_file():
    return SESSION_FILE


def steps_file():
    return STEPS_FILE


def stamp_run_start():
    """Stamp the run start time into the run's steps file (current process
    state)."""
    data = _read_json(STEPS_FILE, {}) or {}
    if not data.get("started"):
        data["started"] = time.strftime("%Y-%m-%dT%H:%M:%SZ", time.gmtime())
        _write_json(STEPS_FILE, data)


def evidence_rel(name):
    """Notebook-relative path of an evidence file in the active run."""
    if RUN_ID:
        return "runs/%s/evidence/%s" % (RUN_ID, name)
    return "evidence/%s" % name

DEFAULT_URL_ENV = "GA_UI_URL"
USER_ENV = "GA_TEST_USER"
PASS_ENV = "GA_TEST_USER_PWD"


# ---------------------------------------------------------------- state files
def _write_json(path, payload):
    # Atomic replace, but the temp name is unique per process: a fixed
    # ".tmp" suffix collides when two tool calls run in parallel (the
    # reported steps.json.tmp write race), and the loser's os.replace then
    # fails or renames the other writer's file. A pid+counter suffix keeps
    # every writer on its own temp file; os.replace stays atomic per target.
    path.parent.mkdir(parents=True, exist_ok=True)
    tmp = path.with_suffix(path.suffix + ".%d.tmp" % os.getpid())
    try:
        with open(tmp, "w", encoding="utf-8") as fh:
            json.dump(payload, fh, indent=2, sort_keys=False)
        os.replace(tmp, path)
    finally:
        try:
            if tmp.exists():
                tmp.unlink()
        except Exception:
            pass


def _read_json(path, default=None):
    try:
        with open(path, "r", encoding="utf-8") as fh:
            return json.load(fh)
    except Exception:
        # A concurrent writer may have the file mid-replace; retry briefly
        # before giving up, so a parallel tool call does not read a default
        # (e.g. an empty session record -> NO_SESSION).
        for _ in range(5):
            time.sleep(0.05)
            try:
                with open(path, "r", encoding="utf-8") as fh:
                    return json.load(fh)
            except Exception:
                continue
        return default


def _active_run_id():
    """The run this process belongs to: the explicit override wins, then the
    run pointer written when the browser was launched. None means the legacy
    flat layout (state directly under the notebook Output)."""
    env = os.environ.get("UITEST_RUN_ID", "").strip()
    if env:
        return env
    data = _read_json(CURRENT_RUN_FILE, {}) or {}
    return (data.get("run_id") or "").strip() or None


RUN_ID = _active_run_id()


def run_dir():
    """The active run directory, or None for the legacy flat layout."""
    return RUNS_ROOT / RUN_ID if RUN_ID else None


def _state_paths():
    """(state, evidence) for the active run."""
    rd = run_dir()
    if rd is None:
        return ROOT / ".uitest", ROOT / "evidence"
    return rd / ".uitest", rd / "evidence"


def start_run():
    """Create a fresh run directory, make it current, and rebind this process
    to it. Returns the run id."""
    stamp = time.strftime("%Y%m%d-%H%M%S", time.gmtime())
    run_id = "run-%s" % stamp
    if (RUNS_ROOT / run_id).exists():
        run_id = "%s-%d" % (run_id, int(time.time() * 1000) % 100000)
    rd = RUNS_ROOT / run_id
    (rd / ".uitest").mkdir(parents=True, exist_ok=True)
    (rd / "evidence").mkdir(parents=True, exist_ok=True)
    _write_json(CURRENT_RUN_FILE, {
        "run_id": run_id,
        "started": time.strftime("%Y-%m-%dT%H:%M:%SZ", time.gmtime())})
    _rebind_run()
    # If the daemon wrote its session record into the flat legacy state dir
    # (possible when start_run() ran before the daemon launched, or a dead
    # flat record was left over), move it into this run's state dir so every
    # later tool call - which re-resolves the run from current.json - can see
    # the browser.
    flat = ROOT / ".uitest" / "session.json"
    if flat.exists():
        rec = _read_json(flat, None)
        if rec is not None:
            _write_json(SESSION_FILE, rec)
        try:
            flat.unlink()
        except Exception:
            pass
    return run_id


def end_run():
    """Clear the current-run pointer. The run directory stays on disk for
    audit; a later session_start begins a new run."""
    try:
        if CURRENT_RUN_FILE.exists():
            CURRENT_RUN_FILE.unlink()
    except Exception:
        pass


def _rebind_run():
    """Point this process's state paths at the current run."""
    global RUN_ID, STATE, EVIDENCE_DIR, SESSION_FILE, REFS_FILE, STEPS_FILE
    global CONSOLE_FILE, PROFILE_DIR, CHROME_LOG
    RUN_ID = _active_run_id()
    STATE, EVIDENCE_DIR = _state_paths()
    SESSION_FILE = STATE / "session.json"
    REFS_FILE = STATE / "refs.json"
    STEPS_FILE = STATE / "steps.json"
    CONSOLE_FILE = STATE / "console.jsonl"
    PROFILE_DIR = STATE / "profile"
    CHROME_LOG = STATE / "chrome.log"


STATE, EVIDENCE_DIR = _state_paths()
SESSION_FILE = STATE / "session.json"
REFS_FILE = STATE / "refs.json"
STEPS_FILE = STATE / "steps.json"
CONSOLE_FILE = STATE / "console.jsonl"
PROFILE_DIR = STATE / "profile"
CHROME_LOG = STATE / "chrome.log"


def session_file():
    return SESSION_FILE


def steps_file():
    return STEPS_FILE


def stamp_run_start():
    """Stamp the run start time into the run's steps file (current process
    state)."""
    data = _read_json(STEPS_FILE, {}) or {}
    if not data.get("started"):
        data["started"] = time.strftime("%Y-%m-%dT%H:%M:%SZ", time.gmtime())
        _write_json(STEPS_FILE, data)


def evidence_rel(name):
    """Notebook-relative path of an evidence file in the active run."""
    if RUN_ID:
        return "runs/%s/evidence/%s" % (RUN_ID, name)
    return "evidence/%s" % name


def _append_jsonl(path, record):
    path.parent.mkdir(parents=True, exist_ok=True)
    with open(path, "a", encoding="utf-8") as fh:
        fh.write(json.dumps(record, default=str) + "\n")


def _steps():
    return _read_json(STEPS_FILE, {"counter": 0, "log": []}) or {"counter": 0, "log": []}


def _log_step(tool, args, result):
    """Append one tool-call record. Evidence numbering uses data['counter']
    (bumped only by capture); 'call' is the tool-call ordinal."""
    data = _steps()
    data.setdefault("counter", 0)
    data.setdefault("log", [])
    data["log"].append({
        "call": len(data.get("log", [])) + 1,
        "tool": tool,
        "args": {k: v for k, v in args.items() if v is not None},
        "status": (result or {}).get("status"),
        "code": (result or {}).get("code"),
        "evidence": (result or {}).get("evidence"),
        "at": time.strftime("%Y-%m-%dT%H:%M:%SZ", time.gmtime()),
    })
    _write_json(STEPS_FILE, data)


# ------------------------------------------------------------------- results
def ok(**fields):
    out = {"status": "OK"}
    out.update(fields)
    return out


def blocked(code, message, **fields):
    out = {"status": "BLOCKED", "code": code, "message": message}
    out.update(fields)
    return out


def error(message, **fields):
    out = {"status": "ERROR", "code": "tool-error", "message": str(message)}
    out.update(fields)
    return out


# --------------------------------------------------------------------- ports
def _free_port():
    with socket.socket(socket.AF_INET, socket.SOCK_STREAM) as s:
        s.bind(("127.0.0.1", 0))
        return s.getsockname()[1]


def _http_json(url, timeout=3):
    with urllib.request.urlopen(url, timeout=timeout) as resp:
        return json.loads(resp.read().decode("utf-8", "replace"))


def _port_open(port):
    try:
        _http_json("http://127.0.0.1:%d/json/version" % port)
        return True
    except Exception:
        return False


def _chromium_path():
    from playwright.sync_api import sync_playwright
    pw = sync_playwright().start()
    try:
        return pw.chromium.executable_path
    finally:
        pw.stop()


# ------------------------------------------------------------------- daemon
def start_daemon(viewport=None):
    """Launch (or reuse) the detached Chromium that every tool drives."""
    STATE.mkdir(parents=True, exist_ok=True)
    sess = _read_json(SESSION_FILE, {}) or {}
    port = sess.get("port")
    if port and _port_open(int(port)):
        sess["reused"] = True
        return sess, None

    if PROFILE_DIR.exists():
        shutil.rmtree(PROFILE_DIR, ignore_errors=True)
    PROFILE_DIR.mkdir(parents=True, exist_ok=True)

    exe = _chromium_path()
    port = _free_port()
    args = [
        exe,
        "--headless=new",
        "--no-sandbox",
        "--disable-gpu",
        "--disable-dev-shm-usage",
        "--disable-extensions",
        "--no-first-run",
        "--no-default-browser-check",
        "--disable-background-networking",
        "--remote-debugging-port=%d" % port,
        "--user-data-dir=%s" % str(PROFILE_DIR),
        "--window-size=%d,%d" % ((viewport or {}).get("width", 1280),
                                 (viewport or {}).get("height", 900)),
        "about:blank",
    ]
    logfh = open(CHROME_LOG, "ab", buffering=0)
    proc = subprocess.Popen(
        args,
        stdin=subprocess.DEVNULL,
        stdout=logfh,
        stderr=logfh,
        start_new_session=True,
        close_fds=True,
    )
    logfh.close()

    waited = 0.0
    while waited < 25.0:
        if _port_open(port):
            break
        if proc.poll() is not None:
            tail = ""
            try:
                tail = CHROME_LOG.read_text(errors="replace")[-500:]
            except Exception:
                pass
            return None, blocked(
                "browser-failed-to-start",
                "Chromium exited before its CDP port opened. Check .uitest/chrome.log",
                chromium_log_tail=tail)
        time.sleep(0.25)
        waited += 0.25
    else:
        return None, blocked("browser-failed-to-start",
                             "Chromium did not open its CDP port within 25s")

    sess = {
        "pid": proc.pid,
        "port": port,
        "started": time.strftime("%Y-%m-%dT%H:%M:%SZ", time.gmtime()),
        "reused": False,
    }
    _write_json(SESSION_FILE, sess)
    return sess, None


def stop_daemon():
    sess = _read_json(SESSION_FILE, {}) or {}
    port = sess.get("port")
    stopped = False
    if port:
        try:
            urllib.request.urlopen(
                "http://127.0.0.1:%d/json/shutdown" % int(port), timeout=3).read()
            stopped = True
        except Exception:
            pid = sess.get("pid")
            if pid:
                try:
                    os.killpg(os.getpgid(int(pid)), 15)
                    stopped = True
                except Exception:
                    stopped = False
    _write_json(SESSION_FILE, {})
    _write_json(REFS_FILE, {})
    return stopped


# ---------------------------------------------------------------- connection
class Browser:
    """One CDP connection scoped to a single tool call."""

    def __init__(self):
        self.pw = None
        self.browser = None
        self.context = None
        self.page = None
        self.events = []

    def __enter__(self):
        from playwright.sync_api import sync_playwright
        sess = _read_json(SESSION_FILE, {}) or {}
        port = sess.get("port")
        if not port:
            raise RuntimeError("NO_SESSION")
        self.pw = sync_playwright().start()
        try:
            self.browser = self.pw.chromium.connect_over_cdp(
                "http://127.0.0.1:%d" % int(port), timeout=15000)
        except Exception as exc:
            self.pw.stop()
            raise RuntimeError("CDP_CONNECT_FAILED: %s" % exc)
        if not self.browser.contexts:
            self.context = self.browser.new_context(
                viewport={"width": 1280, "height": 900})
        else:
            self.context = self.browser.contexts[0]
        pages = self.context.pages
        pinned = _read_json(STATE / "page.json", {}) or {}
        want = pinned.get("url")
        self.page = None
        if want:
            for pg in pages:
                try:
                    if pg.url == want:
                        self.page = pg
                        break
                except Exception:
                    continue
        if self.page is None:
            self.page = pages[-1] if pages else self.context.new_page()
        self._attach(self.page)
        return self

    def _attach(self, page):
        page.on("console", lambda msg: self._evt("console", {
            "level": msg.type, "text": msg.text[:400]}))
        page.on("pageerror", lambda err: self._evt("pageerror", {
            "text": str(err)[:400]}))
        page.on("requestfailed", lambda rq: self._evt("requestfailed", {
            "url": (rq.url or "")[:200], "failure": (rq.failure or "")[:200]}))

    def _evt(self, kind, payload):
        rec = {"kind": kind, "page": (self.page.url if self.page else "")[:200],
               "at": time.strftime("%H:%M:%S", time.gmtime())}
        rec.update(payload)
        self.events.append(rec)
        _append_jsonl(CONSOLE_FILE, rec)

    def adopt_new_page(self):
        """Adopt a page opened by a popup/target; returns True if switched."""
        pinned = _read_json(STATE / "page.json", {}) or {}
        pages = self.context.pages
        if len(pages) > 1 and pinned.get("adopted") != len(pages):
            newest = pages[-1]
            if newest is not self.page:
                try:
                    newest.wait_for_load_state("domcontentloaded", timeout=10000)
                except Exception:
                    pass
                self.page = newest
                self._attach(newest)
                _write_json(STATE / "page.json",
                            {"url": newest.url, "adopted": len(pages)})
                return True
        return False

    def remember(self):
        try:
            _write_json(STATE / "page.json", {"url": self.page.url})
        except Exception:
            pass

    def __exit__(self, *exc):
        try:
            self.remember()
        finally:
            try:
                if self.browser:
                    self.browser.close()
            except Exception:
                pass
            try:
                self.pw.stop()
            except Exception:
                pass
        return False


# ------------------------------------------------------------------ evidence
def _safe(text, limit=48):
    keep = "".join(c if (c.isalnum() or c in "-_") else "_" for c in str(text or ""))
    return keep[:limit].strip("_") or "shot"


def capture(page, label, tool, full_page=False, ref=None):
    """Persist a numbered screenshot; returns notebook-relative path."""
    EVIDENCE_DIR.mkdir(parents=True, exist_ok=True)
    data = _steps()
    seq = int(data.get("counter", 0)) + 1
    data["counter"] = seq
    _write_json(STEPS_FILE, data)
    name = "%03d_%s_%s.png" % (seq, _safe(tool), _safe(label))
    path = EVIDENCE_DIR / name
    try:
        if ref:
            loc = resolve(page, ref)
            if isinstance(loc, dict):
                target = page
            else:
                target = loc
            target.screenshot(path=str(path), timeout=15000)
        else:
            page.screenshot(path=str(path), full_page=bool(full_page), timeout=15000)
        return evidence_rel(name)
    except Exception as exc:
        try:
            page.screenshot(path=str(path), timeout=15000)
            return evidence_rel(name)
        except Exception as exc2:
            return "ERROR screenshot failed: %s / %s" % (exc, exc2)


# ------------------------------------------------------------------ targets
def _norm(text):
    return " ".join(str(text or "").split()).strip().lower()


def save_ref(ref, descriptor):
    refs = _read_json(REFS_FILE, {}) or {}
    refs[str(ref)] = descriptor
    _write_json(REFS_FILE, refs)


def all_refs():
    return _read_json(REFS_FILE, {}) or {}


def _locator_from(page, desc):
    kind = desc.get("kind")
    if kind == "testid":
        return page.get_by_test_id(desc["value"])
    if kind == "tourid":
        return page.locator('[data-tour-id="%s"]' % desc["value"].replace('"', '\"'))
    if kind == "placeholder":
        return page.get_by_placeholder(desc["value"])
    if kind == "label":
        return page.get_by_label(desc["value"])
    if kind == "role":
        kwargs = {}
        if desc.get("name"):
            kwargs["name"] = desc["name"]
        if desc.get("exact"):
            kwargs["exact"] = True
        return page.get_by_role(desc["value"], **kwargs)
    if kind == "text":
        return page.get_by_text(desc["value"], exact=False)
    if kind == "title":
        return page.locator('[title="%s"]' % desc["value"])
    if kind == "css":
        return page.locator(desc["value"])
    return None


def resolve(page, ref, nth=None):
    """Ref number or descriptor -> Locator, or a BLOCKED dict."""
    refs = all_refs()
    key = str(ref)
    if key not in refs:
        return blocked("stale-ref",
                       "ref %s is not in the snapshot target set. Call snapshot() "
                       "again and use a ref it returned." % ref)
    desc = refs[key]
    loc = _locator_from(page, desc)
    if loc is None:
        return blocked("bad-ref", "Could not build a locator for ref %s" % ref)
    count = loc.count()
    if count == 0:
        return blocked("target-not-found",
                       "ref %s (%s=%s) matched 0 elements on this page"
                       % (ref, desc.get("kind"), desc.get("value")),
                       page_url=page.url, target=desc)
    pick = nth if nth is not None else desc.get("nth")
    if count > 1 and pick is None:
        samples = []
        for i in range(min(count, 5)):
            try:
                samples.append(loc.nth(i).inner_text(timeout=1500)[:60])
            except Exception:
                samples.append("<unreadable>")
        return blocked("ambiguous-ref",
                       "ref %s matched %d elements. Pass nth= to choose one."
                       % (ref, count),
                       matches=count, samples=samples, target=desc)
    if count > 1:
        return loc.nth(int(pick))
    return loc


def resolve_by(page, role=None, name=None, text=None, testid=None, label=None):
    """Direct target construction (ref-free) with the same strictness."""
    if testid:
        desc = {"kind": "testid", "value": testid}
    elif label:
        desc = {"kind": "label", "value": label}
    elif role:
        desc = {"kind": "role", "value": role}
        if name:
            desc["name"] = name
    elif text:
        desc = {"kind": "text", "value": text}
    else:
        return blocked("no-target", "Provide ref, or one of role/text/testid/label")
    loc = _locator_from(page, desc)
    count = loc.count()
    if count == 0:
        return blocked("target-not-found",
                       "No element matched role=%s name=%s text=%s testid=%s"
                       % (role, name, text, testid), page_url=page.url)
    if count > 1:
        return blocked("ambiguous-target",
                       "%d elements matched; take a snapshot and use a ref" % count,
                       matches=count)
    return loc


IMPLICIT_ROLE = {
    "a": "link", "button": "button", "select": "combobox", "summary": "button",
    "textarea": "textbox", "nav": "navigation", "form": "form", "table": "table",
    "dialog": "dialog", "main": "main", "article": "article",
}


def implicit_role(tag, type_attr=None):
    if tag == "input":
        return {"checkbox": "checkbox", "radio": "radio", "search": "searchbox",
                "range": "slider", "file": "button"}.get(
                    (type_attr or "text").lower(), "textbox")
    return IMPLICIT_ROLE.get(tag)


def _same(page, a, b):
    try:
        return bool(page.evaluate("(pair) => pair[0] === pair[1]", [a, b]))
    except Exception:
        return False


def finalize_descriptor(page, loc, desc, max_scan=24):
    """Pin a descriptor to THIS element when it is not unique.

    A snapshot lists two same-named buttons as separate refs. Without an index
    both refs would resolve to the same ambiguous descriptor and every click
    would falsely BLOCK. Recording nth makes re-resolution deterministic.
    """
    try:
        base = _locator_from(page, desc)
        if base is None:
            return desc
        count = base.count()
        if count <= 1:
            return desc
        handle = loc.element_handle()
        for i in range(min(count, max_scan)):
            try:
                other = base.nth(i).element_handle()
            except Exception:
                continue
            if _same(page, handle, other):
                desc = dict(desc)
                desc["nth"] = i
                return desc
        desc = dict(desc)
        desc["nth"] = 0
        return desc
    except Exception:
        return desc


def describe(loc, page):
    out = {}
    for prop, fn in (
        ("role", lambda: loc.get_attribute("role")),
        ("tag", lambda: loc.evaluate("e => e.tagName.toLowerCase()")),
        ("name", lambda: _accessible_name(loc)),
        ("testid", lambda: loc.get_attribute("data-testid")),
        ("tourid", lambda: loc.get_attribute("data-tour-id")),
        ("type", lambda: loc.get_attribute("type")),
        ("href", lambda: (loc.get_attribute("href") or "")[:160]),
        ("value", lambda: (loc.input_value() or "")[:80] if _is_input(loc) else None),
        ("disabled", lambda: loc.is_disabled()),
        ("visible", lambda: loc.is_visible()),
        ("placeholder", lambda: loc.get_attribute("placeholder")),
        ("box", lambda: _box(loc)),
    ):
        try:
            val = fn()
            if val not in (None, "", False):
                out[prop] = val
        except Exception:
            continue
    return out


def _is_input(loc):
    try:
        return loc.evaluate(
            "e => ['INPUT','TEXTAREA','SELECT'].includes(e.tagName)") is True
    except Exception:
        return False


def _accessible_name(loc):
    try:
        aria = loc.get_attribute("aria-label")
        if aria:
            return " ".join(aria.split())[:80]
        txt = " ".join((loc.inner_text(timeout=1200) or "").split())
        if txt:
            return txt[:80]
    except Exception:
        pass
    try:
        ph = loc.get_attribute("placeholder")
        if ph:
            return " ".join(ph.split())[:80]
    except Exception:
        pass
    return None


def _box(loc):
    b = loc.bounding_box()
    if not b:
        return None
    return {"x": int(b["x"]), "y": int(b["y"]),
            "w": int(b["width"]), "h": int(b["height"])}


def stable_base_url():
    url = os.environ.get(DEFAULT_URL_ENV, "").strip()
    if not url:
        return None, blocked(
            "no-base-url",
            "The notebook environment variable %s is not set. Ask the operator to "
            "set it on the guide environment (e.g. http://guideants-webapi-ui:8080)."
            % DEFAULT_URL_ENV)
    return url.rstrip("/"), None


def credentials(identifier=None):
    user = (identifier or os.environ.get(USER_ENV, "")).strip()
    pwd = os.environ.get(PASS_ENV, "")
    if not user or not pwd:
        return None, None, blocked(
            "no-credentials",
            "Missing %s / %s in the notebook environment." % (USER_ENV, PASS_ENV))
    return user, pwd, None
