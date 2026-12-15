"""Session, navigation and waiting tools."""

import os
import time

from .uit_runtime import (Browser, SESSION_FILE,
                      _log_step, _port_open, _read_json,
                      end_run, stamp_run_start, start_run, steps_file,
                      blocked, capture, error, ok, start_daemon, stable_base_url,
                      stop_daemon, credentials, RUN_ID)


def _stamp_run_start():
    """Stamp the run start into the CURRENT process's state file."""
    stamp_run_start()


def _finish(tool, args, result):
    _log_step(tool, args, result)
    return result


def session_start(viewport_width=1280, viewport_height=900, start_url=None):
    """Launch (or reuse) the test browser and optionally open a URL."""
    vp = {"width": int(viewport_width or 1280), "height": int(viewport_height or 900)}
    # The run a fresh browser belongs to must be current BEFORE start_daemon()
    # writes that browser's session record. start_daemon() persists the record
    # into the state dir that is current at call time, and the attach that
    # follows (Browser) re-reads that same dir. If the run pointer moves in
    # between the two, the attach reads an EMPTY session file and reports
    # NO_SESSION (browser-unreachable) even though the daemon is alive in the
    # run it just left. So: pre-check reuse (a live browser under the current
    # pointer is attached in place, no run change); any fresh launch begins
    # its run first, so record and attach share one run.
    pre = _read_json(SESSION_FILE, {}) or {}
    if bool(pre.get("port")) and _port_open(int(pre["port"])):
        # Browser already running under the current run pointer: attach in
        # place, keep that run.
        run_id = RUN_ID
    else:
        # Any fresh launch: begin the run FIRST so the daemon's session
        # record and the attach that follows share one run.
        run_id = start_run()
    sess, failure = start_daemon(vp)
    if failure:
        return _finish("session_start", {}, failure)
    if sess.get("reused"):
        _stamp_run_start()
    else:
        # Race: the pre-check saw a live browser that died before
        # start_daemon ran, so it launched fresh into the current run.
        # run_id (the pre-checked current run) is still where the record
        # was written.
        stamp_run_start()
    url = start_url
    if not url and sess.get("port"):
        base, missing = stable_base_url()
        url = base if not missing else None
    try:
        with Browser() as br:
            try:
                br.page.set_viewport_size(vp)
            except Exception:
                pass
            if url:
                resp = br.page.goto(url, wait_until="domcontentloaded", timeout=30000)
                br.page.wait_for_timeout(400)
                return _finish("session_start", {"start_url": url}, ok(
                    pid=sess["pid"], cdp_port=sess["port"], reused=sess.get("reused"),
                    run_id=run_id,
                    url=br.page.url,
                    http_status=(resp.status if resp else None),
                    title=br.page.title(),
                    note="Browser is up. Call snapshot() to see the page."))
            return _finish("session_start", {}, ok(
                pid=sess["pid"], cdp_port=sess["port"], reused=sess.get("reused"),
                run_id=run_id,
                url=br.page.url, note="Browser is up; no start_url given."))
    except RuntimeError as exc:
        return _finish("session_start", {}, blocked("browser-unreachable", str(exc)))
    except Exception as exc:
        return _finish("session_start", {}, error(exc))


def session_status():
    """Report whether the browser is alive and what it is showing."""
    sess = _read_json(SESSION_FILE, {}) or {}
    port = sess.get("port")
    alive = bool(port) and _port_open(int(port))
    if not alive:
        return _finish("session_status", {}, ok(alive=False, detail="No live browser.",
                                                session=sess))
    try:
        with Browser() as br:
            return _finish("session_status", {}, ok(
                alive=True, pid=sess.get("pid"), cdp_port=port, run_id=RUN_ID,
                url=br.page.url, title=br.page.title(),
                open_pages=len(br.context.pages)))
    except Exception as exc:
        return _finish("session_status", {}, error(exc))


def login(landing_url=None, identifier=None):
    """Sign in through the UI. Credentials come from the notebook environment."""
    user, pwd, missing = credentials(identifier)
    if missing:
        return _finish("login", {}, missing)
    base, missing = stable_base_url()
    if missing:
        return _finish("login", {}, missing)
    target = (landing_url or base) + "/login"
    t0 = time.time()
    try:
        with Browser() as br:
            page = br.page
            page.goto(target, wait_until="domcontentloaded", timeout=30000)
            page.wait_for_timeout(600)
            before = capture(page, "login-form", "login")
            email_sel = ("input[type='email'], input[name='email'], "
                         "input[id*='email' i], input[autocomplete='username']")
            pass_sel = ("input[type='password'], input[name='password']")
            if page.locator(email_sel).count() == 0:
                if page.url.rstrip("/") != target.rstrip("/"):
                    return _finish("login", {"landing_url": landing_url}, ok(
                        already_signed_in=True, url=page.url,
                        evidence=[before],
                        note="No login form; the session is already authenticated."))
                return _finish("login", {}, blocked(
                    "login-form-missing",
                    "No email field on %s" % page.url, evidence=[before]))
            page.fill(email_sel, user)
            page.fill(pass_sel, pwd)
            shot = capture(page, "login-filled", "login")
            btn = page.locator(
                "button[type='submit'], input[type='submit']")
            if btn.count() == 0:
                btn = page.get_by_role("button", name="sign in")
            btn.first.click(timeout=10000)
            try:
                page.wait_for_load_state("networkidle", timeout=20000)
            except Exception:
                pass
            page.wait_for_timeout(800)
            after = capture(page, "after-login", "login")
            still_form = page.locator(pass_sel).count() > 0
            if still_form:
                denial = ""
                try:
                    denial = page.locator(
                        "[role='alert'], .error, .text-red-*, [class*='error']"
                    ).first.inner_text(timeout=2000)[:200]
                except Exception:
                    pass
                return _finish("login", {}, blocked(
                    "login-rejected",
                    "Credentials were rejected by the app (%s)" % (denial or "no reason shown"),
                    evidence=[before, shot, after]))
            return _finish("login", {}, ok(
                signed_in=True, url=page.url, title=page.title(),
                elapsed_ms=int((time.time() - t0) * 1000),
                evidence=[before, shot, after]))
    except Exception as exc:
        return _finish("login", {}, error(exc))


def navigate(url, wait_for=None, expect_change=True):
    """Go to a URL (relative paths resolve against the configured base URL)."""
    if not url:
        return _finish("navigate", {}, blocked("no-url", "url is required"))
    if not url.startswith("http"):
        base, missing = stable_base_url()
        if missing:
            return _finish("navigate", {}, missing)
        url = base + ("/" if not url.startswith("/") else "") + url
    try:
        with Browser() as br:
            page = br.page
            old = page.url
            resp = page.goto(url, wait_until="domcontentloaded", timeout=30000)
            try:
                page.wait_for_load_state("networkidle", timeout=10000)
            except Exception:
                pass
            page.wait_for_timeout(400)
            if wait_for:
                try:
                    page.wait_for_selector(wait_for, timeout=10000)
                except Exception:
                    return _finish("navigate", {"url": url}, blocked(
                        "wait-selector-missing",
                        "Loaded %s but selector %r never appeared" % (url, wait_for),
                        evidence=[capture(page, "wait-missing", "navigate")]))
            redirected = page.url != url
            if (expect_change and url != old and page.url == old
                    and not redirected):
                return _finish("navigate", {"url": url}, blocked(
                    "navigation-did-not-happen",
                    "Still on %s after navigating to %s" % (old, url),
                    evidence=[capture(page, "no-nav", "navigate")]))
            return _finish("navigate", {"url": url}, ok(
                url=page.url, requested=url, redirected=redirected,
                http_status=(resp.status if resp else None), title=page.title(),
                evidence=[capture(page, "navigated", "navigate")]))
    except Exception as exc:
        return _finish("navigate", {}, error(exc))


def wait_for(condition, value=None, timeout_ms=10000):
    """Wait for selector | url_contains | text | network_idle."""
    condition = (condition or "").strip()
    if condition not in ("selector", "url_contains", "text", "network_idle"):
        return _finish("wait_for", {}, blocked(
            "bad-condition",
            "condition must be selector | url_contains | text | network_idle"))
    try:
        with Browser() as br:
            page = br.page
            ms = int(timeout_ms or 10000)
            if condition == "network_idle":
                try:
                    page.wait_for_load_state("networkidle", timeout=ms)
                except Exception:
                    return _finish("wait_for", {}, blocked(
                        "never-idle", "Page did not reach network idle in %dms" % ms,
                        evidence=[capture(page, "busy", "wait_for")]))
                return _finish("wait_for", {}, ok(url=page.url))
            if not value:
                return _finish("wait_for", {}, blocked("no-value", "value is required"))
            try:
                if condition == "selector":
                    page.wait_for_selector(value, timeout=ms)
                elif condition == "url_contains":
                    page.wait_for_url("*%s*" % value, timeout=ms)
                else:
                    page.get_by_text(value).first.wait_for(state="visible", timeout=ms)
            except Exception:
                return _finish("wait_for", {"value": value}, blocked(
                    "wait-timed-out",
                    "%s %r did not occur within %dms" % (condition, value, ms),
                    evidence=[capture(page, "timeout", "wait_for")]))
            return _finish("wait_for", {"value": value}, ok(
                url=page.url, title=page.title(),
                evidence=[capture(page, "wait-met", "wait_for")]))
    except Exception as exc:
        return _finish("wait_for", {}, error(exc))


def session_stop():
    """Close the browser and end the run. Call at the end of a run."""
    stopped = stop_daemon()
    end_run()
    return _finish("session_stop", {}, ok(stopped=stopped, run_id=RUN_ID))
