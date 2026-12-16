"""Interaction tools. Every call re-resolves its target from the snapshot ref
set and refuses to guess: not-found and ambiguous are BLOCKED, never retried
by an alternative means."""

from .uit_runtime import (Browser, _log_step, capture, error, ok, resolve,
                          resolve_by)

RESULT_KINDS = ("OK", "BLOCKED", "ERROR")


def _finish(tool, args, result):
    _log_step(tool, args, result)
    return result


def _target(page, ref, role, name, text, testid, label):
    if ref is not None:
        return resolve(page, ref)
    return resolve_by(page, role=role, name=name, text=text, testid=testid,
                      label=label)


def _settle(page, ms=350):
    try:
        page.wait_for_load_state("networkidle", timeout=6000)
    except Exception:
        pass
    try:
        page.wait_for_timeout(int(ms))
    except Exception:
        pass


def click(ref=None, role=None, name=None, text=None, testid=None, label=None,
          nth=None, double=False, expect_new_tab=False, label_shot="click",
          settle_ms=600, ctrl=False, shift=False, meta=False):
    """Click one target. Fails BLOCKED rather than picking a similar element.

    ctrl/shift/meta add modifier keys to the click, which the GuideAnts
    trees use for multi-selection (useMultiSelect.handleClick branches on
    ctrlKey/metaKey for multi-select and shiftKey for range-select)."""
    try:
        with Browser() as br:
            page = br.page
            before = page.url
            pending = None
            if expect_new_tab:
                try:
                    pending = br.context.expect_page(timeout=8000)
                except Exception:
                    pending = None
            loc = _target(page, ref, role, name, text, testid, label)
            if isinstance(loc, dict):
                ev = [capture(page, "blocked-" + label_shot, "click")]
                loc["evidence"] = ev
                return _finish("click", {"ref": ref}, loc)
            try:
                loc.scroll_into_view_if_needed(timeout=6000)
                if any((ctrl, shift, meta)):
                    # Playwright wants modifier NAMES as strings; the dict
                    # form ({"key": ...}) is rejected by the driver with
                    # "modifiers[0]: expected one of (Alt|Control|...)".
                    mods = [m for m, on in (("Control", ctrl), ("Shift", shift),
                                            ("Meta", meta)) if on]
                    if double:
                        loc.dblclick(timeout=8000, modifiers=mods)
                    else:
                        loc.click(timeout=8000, modifiers=mods)
                elif double:
                    loc.dblclick(timeout=8000)
                else:
                    loc.click(timeout=8000)
            except Exception as exc:
                _settle(page, 200)
                why = str(exc).split("\n")[0][:240]
                return _finish("click", {"ref": ref}, _click_failure(
                    page, why, label_shot, before))
            _settle(page, settle_ms)
            adopted = br.adopt_new_page() if expect_new_tab else False
            if pending is not None and not adopted:
                try:
                    adopted = pending.value is not None
                except Exception:
                    adopted = False
            ev = [capture(br.page, label_shot, "click")]
            extra = {}
            if adopted:
                extra["new_tab_adopted"] = True
            if br.page.url != before:
                extra["navigated_to"] = br.page.url
            return _finish("click", {"ref": ref}, ok(
                url=br.page.url, title=br.page.title(), evidence=ev, **extra))
    except Exception as exc:
        return _finish("click", {}, error(exc))


def right_click(ref=None, role=None, name=None, text=None, testid=None, label=None,
                nth=None, label_shot="rightclick", settle_ms=600,
                ctrl=False, shift=False, meta=False):
    """Right-click one target to open its context menu. Fails BLOCKED rather
    than picking a similar element. The GuideAnts sidebars open client-rendered
    context menus on the native contextmenu event, which Playwright's
    click(button="right") dispatches for real."""
    try:
        with Browser() as br:
            page = br.page
            before = page.url
            loc = _target(page, ref, role, name, text, testid, label)
            if isinstance(loc, dict):
                ev = [capture(page, "blocked-" + label_shot, "right_click")]
                loc["evidence"] = ev
                return _finish("right_click", {"ref": ref}, loc)
            try:
                loc.scroll_into_view_if_needed(timeout=6000)
                mods = [m for m, on in (("Control", ctrl), ("Shift", shift),
                                        ("Meta", meta)) if on]
                if mods:
                    loc.click(button="right", timeout=8000, modifiers=mods)
                else:
                    loc.click(button="right", timeout=8000)
            except Exception as exc:
                _settle(page, 200)
                why = str(exc).split("\n")[0][:240]
                from .uit_runtime import blocked
                low = why.lower()
                if "intercepts pointer events" in low or "overlay" in low:
                    code, msg = ("element-covered",
                                 "Another element is on top of the target: %s" % why)
                elif "element is not visible" in low or "not visible" in low:
                    code, msg = ("element-hidden",
                                 "The target exists but is not visible: %s" % why)
                elif "outside of the viewport" in low:
                    code, msg = ("element-offscreen",
                                 "The target could not be scrolled into view: %s" % why)
                elif "timeout" in low:
                    code, msg = ("right-click-timed-out",
                                 "Right-click did not complete: %s" % why)
                else:
                    code, msg = ("right-click-failed",
                                 "Right-click failed: %s" % why)
                return _finish("right_click", {"ref": ref}, blocked(
                    code, msg, page_url=page.url,
                    url_changed=(page.url != before),
                    evidence=[capture(page, "failed-" + label_shot, "right_click")]))
            _settle(page, settle_ms)
            return _finish("right_click", {"ref": ref}, ok(
                url=page.url, navigated=(page.url != before),
                evidence=[capture(page, label_shot, "right_click")]))
    except Exception as exc:
        return _finish("right_click", {}, error(exc))


def _click_failure(page, why, label_shot, before):
    low = why.lower()
    if "intercepts pointer events" in low or "overlay" in low:
        code, msg = ("element-covered",
                     "Another element is on top of the target: %s" % why)
    elif "element is not visible" in low or "not visible" in low:
        code, msg = ("element-hidden",
                     "The target exists but is not visible: %s" % why)
    elif "outside of the viewport" in low:
        code, msg = ("element-offscreen",
                     "The target could not be scrolled into view: %s" % why)
    elif "timeout" in low:
        code, msg = ("click-timed-out", "Click did not complete: %s" % why)
    else:
        code, msg = ("click-failed", "Click failed: %s" % why)
    from .uit_runtime import blocked
    return blocked(code, msg, page_url=page.url, url_changed=(page.url != before),
                   evidence=[capture(page, "failed-" + label_shot, "click")])


def type_text(ref=None, role=None, name=None, text=None, testid=None, label=None,
              value="", clear_first=True, press_enter=False, delay_ms=0,
              label_shot="type", nth=None):
    """Type into a field. The field must already exist and be usable."""
    try:
        with Browser() as br:
            page = br.page
            loc = _target(page, ref, role, name, text, testid, label)
            if isinstance(loc, dict):
                loc["evidence"] = [capture(page, "blocked-" + label_shot, "type_text")]
                return _finish("type_text", {"ref": ref}, loc)
            try:
                loc.scroll_into_view_if_needed(timeout=6000)
                if clear_first:
                    loc.fill("", timeout=6000)
                loc.type(str(value or ""), delay=int(delay_ms or 0), timeout=15000)
                if press_enter:
                    loc.press("Enter", timeout=5000)
            except Exception as exc:
                why = str(exc).split("\n")[0][:240]
                from .uit_runtime import blocked
                return _finish("type_text", {"ref": ref}, blocked(
                    "type-failed",
                    "Could not type into the target: %s" % why,
                    page_url=page.url,
                    evidence=[capture(page, "failed-" + label_shot, "type_text")]))
            _settle(page, 300)
            shown = _readback_value(page, loc)
            return _finish("type_text", {"ref": ref}, ok(
                url=page.url, field_value=(shown or "")[:200],
                evidence=[capture(page, label_shot, "type_text")]))
    except Exception as exc:
        return _finish("type_text", {}, error(exc))


def _readback_value(page, loc):
    """Text currently in the field, whether a native control or a rich
    (contenteditable) editor. input_value() raises on non-input elements,
    so rich editors fall back to their rendered text; None when unreadable.
    """
    try:
        tag = loc.evaluate("e => e.tagName.toLowerCase()")
    except Exception:
        tag = None
    try:
        if tag in ("input", "textarea", "select"):
            return loc.input_value(timeout=3000)
        return loc.inner_text(timeout=3000)
    except Exception:
        return None


def press_key(key, ref=None, label_shot="keypress"):
    """Press a key on the target (or the page when no ref is given)."""
    try:
        with Browser() as br:
            page = br.page
            before = page.url
            if not key:
                from .uit_runtime import blocked
                return _finish("press_key", {}, blocked(
                    "no-key", "key is required (e.g. Enter, Escape, Tab)"))
            if ref is not None:
                loc = resolve(page, ref)
                if isinstance(loc, dict):
                    loc["evidence"] = [capture(page, "blocked-key", "press_key")]
                    return _finish("press_key", {"ref": ref}, loc)
                loc.press(str(key), timeout=8000)
            else:
                page.keyboard.press(str(key))
            _settle(page, 500)
            return _finish("press_key", {"key": key}, ok(
                url=page.url, navigated=(page.url != before),
                evidence=[capture(page, label_shot, "press_key")]))
    except Exception as exc:
        return _finish("press_key", {}, error(exc))


def select_option(ref, value=None, label_text=None, label_shot="select"):
    """Choose an option in a native select or an ARIA listbox."""
    try:
        with Browser() as br:
            page = br.page
            loc = resolve(page, ref)
            if isinstance(loc, dict):
                loc["evidence"] = [capture(page, "blocked-select", "select_option")]
                return _finish("select_option", {"ref": ref}, loc)
            from .uit_runtime import blocked
            if value is None and label_text is None:
                return _finish("select_option", {}, blocked(
                    "no-option", "Provide value or label_text"))
            tag = None
            try:
                tag = loc.evaluate("e => e.tagName.toLowerCase()")
            except Exception:
                pass
            try:
                if tag == "select":
                    if label_text is not None:
                        loc.select_option(label=str(label_text), timeout=8000)
                    else:
                        loc.select_option(value=str(value), timeout=8000)
                else:
                    loc.click(timeout=6000)
                    page.wait_for_timeout(350)
                    want = str(label_text if label_text is not None else value)
                    opt = page.get_by_role("option", name=want)
                    if opt.count() == 0:
                        opt = page.get_by_text(want, exact=False)
                    if opt.count() == 0:
                        return _finish("select_option", {"ref": ref}, blocked(
                            "option-not-found",
                            "Option %r is not offered by this control" % want,
                            evidence=[capture(page, "option-missing", "select_option")]))
                    opt.first.click(timeout=6000)
            except Exception as exc:
                return _finish("select_option", {"ref": ref}, blocked(
                    "select-failed",
                    "Could not choose the option: %s" % str(exc).split("\n")[0][:200],
                    evidence=[capture(page, "failed-select", "select_option")]))
            _settle(page, 300)
            return _finish("select_option", {"ref": ref}, ok(
                url=page.url, evidence=[capture(page, label_shot, "select_option")]))
    except Exception as exc:
        return _finish("select_option", {}, error(exc))


def hover(ref, label_shot="hover"):
    """Hover a target (to reveal menus/tooltips)."""
    try:
        with Browser() as br:
            page = br.page
            loc = resolve(page, ref)
            if isinstance(loc, dict):
                loc["evidence"] = [capture(page, "blocked-hover", "hover")]
                return _finish("hover", {"ref": ref}, loc)
            try:
                loc.hover(timeout=8000)
            except Exception as exc:
                from .uit_runtime import blocked
                return _finish("hover", {"ref": ref}, blocked(
                    "hover-failed",
                    "Could not hover the target: %s" % str(exc).split("\n")[0][:200],
                    evidence=[capture(page, "failed-hover", "hover")]))
            page.wait_for_timeout(400)
            return _finish("hover", {"ref": ref}, ok(
                url=page.url, evidence=[capture(page, label_shot, "hover")]))
    except Exception as exc:
        return _finish("hover", {}, error(exc))


def scroll(direction="down", pixels=600, ref=None, label_shot="scroll"):
    """Scroll the page, or bring a target into view."""
    try:
        with Browser() as br:
            page = br.page
            if ref is not None:
                loc = resolve(page, ref)
                if isinstance(loc, dict):
                    loc["evidence"] = [capture(page, "blocked-scroll", "scroll")]
                    return _finish("scroll", {"ref": ref}, loc)
                try:
                    loc.scroll_into_view_if_needed(timeout=6000)
                except Exception as exc:
                    from .uit_runtime import blocked
                    return _finish("scroll", {"ref": ref}, blocked(
                        "scroll-into-view-failed",
                        "Target could not be scrolled into view: %s"
                        % str(exc).split("\n")[0][:200],
                        evidence=[capture(page, "failed-scroll", "scroll")]))
                return _finish("scroll", {"ref": ref}, ok(
                    evidence=[capture(page, label_shot, "scroll")]))
            delta = int(pixels or 600)
            if direction == "up":
                delta = -delta
            elif direction == "top":
                delta = -100000
            elif direction == "bottom":
                delta = 100000
            page.evaluate("d => window.scrollBy(0, d)", delta)
            page.wait_for_timeout(300)
            pos = page.evaluate("() => Math.round(window.scrollY)")
            return _finish("scroll", {"direction": direction}, ok(
                scroll_y=pos, evidence=[capture(page, label_shot, "scroll")]))
    except Exception as exc:
        return _finish("scroll", {}, error(exc))
