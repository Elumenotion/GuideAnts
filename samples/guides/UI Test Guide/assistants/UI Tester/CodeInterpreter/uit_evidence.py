"""Explicit evidence capture."""

from .uit_runtime import Browser, _log_step, capture, error, ok


def screenshot(label="view", full_page=False, ref=None):
    """Persist a numbered PNG under evidence/ and return its notebook path."""
    try:
        with Browser() as br:
            path = capture(br.page, label or "view", "screenshot",
                           full_page=bool(full_page), ref=ref)
            if isinstance(path, str) and path.startswith("ERROR"):
                from .uit_runtime import blocked
                r = blocked("screenshot-failed", path, page_url=br.page.url)
                _log_step("screenshot", {"label": label}, r)
                return r
            r = ok(evidence=[path], url=br.page.url, full_page=bool(full_page))
            _log_step("screenshot", {"label": label}, r)
            return r
    except Exception as exc:
        r = error(exc)
        _log_step("screenshot", {}, r)
        return r
