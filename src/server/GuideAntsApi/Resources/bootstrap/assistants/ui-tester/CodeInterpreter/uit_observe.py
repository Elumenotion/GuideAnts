"""Observation tools: snapshot, text, attributes, console errors."""

import json

from .uit_runtime import (CONSOLE_FILE, Browser, _log_step, blocked, capture,
                       describe, error, finalize_descriptor, implicit_role, ok,
                       resolve, resolve_by, save_ref)

INTERACTIVE = (
    "a[href], button, input:not([type='hidden']), textarea, select, summary, "
    "[role='button'], [role='link'], [role='textbox'], [role='combobox'], "
    "[role='checkbox'], [role='radio'], [role='tab'], [role='menuitem'], "
    "[role='switch'], [role='searchbox'], [role='option'], [role='slider'], "
    "[contenteditable='true'], [data-testid]"
)

STRUCTURAL = ("h1, h2, h3, h4, nav, header, aside, main, form, table, "
              "[role='dialog'], [role='alert'], [role='status'], "
              "[role='navigation'], [role='tooltip']")


def _finish(tool, args, result):
    _log_step(tool, args, result)
    return result


def _target_ref(page, loc, index):
    """Build a re-locatable descriptor for a locator, plus a short label."""
    info = describe(loc, page)
    tag = info.get("tag") or "element"
    role = info.get("role") or implicit_role(tag, info.get("type"))
    name = info.get("name")
    testid = info.get("testid")
    tourid = info.get("tourid")
    if testid:
        desc = {"kind": "testid", "value": testid}
    elif info.get("tourid"):
        # data-tour-id is the app's own stable, per-element handle; it
        # survives React re-renders, unlike a positional CSS + nth pin.
        desc = {"kind": "tourid", "value": info["tourid"]}
    elif info.get("placeholder"):
        # Placeholder BEFORE role+name on purpose: the "name" a snapshot
        # reports falls back to the placeholder when the element has no real
        # accessible name (uit_runtime._accessible_name), but Playwright
        # get_by_role(name=...) matches only the true accessible name.
        # Typing "Enter notebook title" (a placeholder, not an accessible
        # name) into role=textbox matched 0 elements and every such ref
        # BLOCKED at action time while the snapshot kept listing it.
        # get_by_placeholder resolves exactly what the snapshot displays.
        desc = {"kind": "placeholder", "value": info["placeholder"]}
    elif role and name:
        desc = {"kind": "role", "value": role, "name": name, "exact": False}
    elif name and tag in ("a", "button"):
        desc = {"kind": "text", "value": name}
    else:
        try:
            handle = loc.element_handle()
            css = page.evaluate(
                """e => {
                    if (e.id) return '#' + CSS.escape(e.id);
                    const t = e.tagName.toLowerCase();
                    const p = e.parentElement;
                    if (!p) return t;
                    const sib = Array.from(p.children).filter(c => c.tagName === e.tagName);
                    return t + (sib.length > 1 ? ':nth-of-type(' + (sib.indexOf(e)+1) + ')' : '');
                }""", handle)
            desc = {"kind": "css", "value": css}
        except Exception:
            return None, info
    return finalize_descriptor(page, loc, desc), info


def snapshot(interactive_only=True, include=None, max_elements=120,
             screenshot=True, scroll_to_top=True):
    """List the page's actionable targets with refs, plus text landmarks."""
    sel = (STRUCTURAL + ", " + INTERACTIVE) if not interactive_only else INTERACTIVE
    if include:
        sel = include
    try:
        with Browser() as br:
            page = br.page
            if scroll_to_top:
                try:
                    page.evaluate("() => window.scrollTo(0, 0)")
                except Exception:
                    pass
            root = page.locator(sel)
            total = root.count()
            targets, cap = [], int(max_elements or 120)
            used = 0
            for i in range(min(total, 900)):
                loc = root.nth(i)
                try:
                    if not loc.is_visible():
                        continue
                except Exception:
                    continue
                desc, info = _target_ref(page, loc, used)
                if desc is None:
                    continue
                used += 1
                ref = used
                save_ref(ref, desc)
                line = {"ref": ref, "tag": info.get("tag")}
                role = info.get("role") or implicit_role(
                    info.get("tag"), info.get("type"))
                if role:
                    line["role"] = role
                for key in ("name", "testid", "type", "href", "value", "disabled"):
                    if key in info:
                        line[key] = info[key]
                box = info.get("box")
                if box:
                    line["y"] = box["y"]
                    line["offscreen"] = box["y"] < 0 or box["y"] > 900
                targets.append(line)
                if used >= cap:
                    break
            out = {"url": page.url, "title": page.title(),
                   "target_count": len(targets),
                   "truncated": used >= cap or total > 900,
                   "targets": targets}
            heads = page.locator("h1, h2, h3")
            hl = []
            for i in range(min(heads.count(), 15)):
                try:
                    txt = " ".join(heads.nth(i).inner_text(timeout=1200).split())
                    if txt:
                        hl.append(txt[:90])
                except Exception:
                    continue
            if hl:
                out["headings"] = hl
            try:
                out["body_excerpt"] = " ".join(
                    page.locator("body").inner_text(timeout=4000).split())[:800]
            except Exception:
                pass
            if screenshot:
                out["evidence"] = [capture(page, "snapshot", "snapshot")]
            return _finish("snapshot", {"include": include}, ok(**out))
    except Exception as exc:
        return _finish("snapshot", {}, error(exc))


def get_text(ref=None, role=None, name=None, text=None, testid=None, label=None,
             all_matches=False):
    """Read visible text from one target (or all matches of a selector-ish target)."""
    try:
        with Browser() as br:
            page = br.page
            if ref is not None:
                loc = resolve(page, ref)
            else:
                loc = resolve_by(page, role=role, name=name, text=text,
                                 testid=testid, label=label)
            if isinstance(loc, dict):
                return _finish("get_text", {"ref": ref}, loc)
            if all_matches:
                vals = []
                for i in range(min(loc.count(), 60)):
                    try:
                        vals.append(" ".join(loc.nth(i).inner_text(
                            timeout=2500).split())[:400])
                    except Exception:
                        vals.append("<unreadable>")
                return _finish("get_text", {"ref": ref}, ok(
                    values=vals, count=len(vals),
                    evidence=[capture(page, "text-all", "get_text")]))
            value = " ".join(loc.inner_text(timeout=8000).split())
            return _finish("get_text", {"ref": ref}, ok(
                text=value[:4000], length=len(value),
                evidence=[capture(page, "text", "get_text")]))
    except Exception as exc:
        return _finish("get_text", {}, error(exc))


def get_attribute(attribute, ref=None, role=None, text=None, testid=None,
                  label=None):
    """Read one attribute plus common DOM properties of a target."""
    try:
        with Browser() as br:
            page = br.page
            if ref is not None:
                loc = resolve(page, ref)
            else:
                loc = resolve_by(page, role=role, name=name, text=text,
                                 testid=testid, label=label)
            if isinstance(loc, dict):
                return _finish("get_attribute", {"ref": ref}, loc)
            attrs = {}
            if attribute:
                attrs[attribute] = loc.get_attribute(attribute, timeout=5000)
            props = {}
            try:
                props = loc.evaluate(
                    """e => ({value: e.value, checked: e.checked,
                              disabled: e.disabled, required: e.required,
                              readOnly: e.readOnly,
                              placeholder: e.placeholder,
                              ariaInvalid: e.getAttribute('aria-invalid'),
                              className: (e.className||'').toString().slice(0,160)})""")
            except Exception:
                pass
            return _finish("get_attribute", {"ref": ref}, ok(
                attributes=attrs, properties=props,
                evidence=[capture(page, "attr", "get_attribute")]))
    except Exception as exc:
        return _finish("get_attribute", {}, error(exc))


def list_options(ref):
    """Enumerate a select/listbox's options (for dropdown assertions)."""
    try:
        with Browser() as br:
            page = br.page
            loc = resolve(page, ref)
            if isinstance(loc, dict):
                return _finish("list_options", {"ref": ref}, loc)
            opts = []
            tag = loc.evaluate("e => e.tagName.toLowerCase()")
            if tag == "select":
                opts = loc.evaluate(
                    """e => Array.from(e.options).slice(0, 80).map(o =>
                          ({text: (o.text||'').trim().slice(0,80),
                            value: o.value, selected: o.selected}))""")
            else:
                loc.click(timeout=5000)
                page.wait_for_timeout(400)
                items = page.locator("[role='option'], [role='menuitem']")
                for i in range(min(items.count(), 80)):
                    try:
                        opts.append({"text": " ".join(items.nth(i).inner_text(
                            timeout=1500).split())[:80]})
                    except Exception:
                        continue
            return _finish("list_options", {"ref": ref}, ok(
                options=opts, count=len(opts),
                evidence=[capture(page, "options", "list_options")]))
    except Exception as exc:
        return _finish("list_options", {}, error(exc))


def get_console_errors(clear=False, level=None):
    """Return recorded console errors, page errors and failed requests."""
    recs = []
    try:
        with open(CONSOLE_FILE, "r", encoding="utf-8") as fh:
            for line in fh:
                try:
                    recs.append(json.loads(line))
                except Exception:
                    continue
    except FileNotFoundError:
        pass
    keep = [r for r in recs
            if r.get("kind") in ("pageerror", "requestfailed")
            or (r.get("kind") == "console"
                and r.get("level") in ((level,) if level else ("error",)))]
    if clear:
        open(CONSOLE_FILE, "w").close()
    return _finish("get_console_errors", {}, ok(
        total_recorded=len(recs), error_count=len(keep), errors=keep[-40:]))
