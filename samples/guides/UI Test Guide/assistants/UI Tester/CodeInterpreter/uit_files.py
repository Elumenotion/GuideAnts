"""Run-file tools: write plain-text files inside the active run's directory.
The tester's only file tool is write_file - it cannot read any file in the
run directory, not the guide's and not its own; the guide inspects what the
tester wrote with its own tools. The scope is enforced: nothing outside
Output/runs/<run-id>/ can be written, so the tool can never be used to reach
the product, credentials, or another run."""

import os

from .uit_runtime import (ROOT, RUN_ID, _log_step, blocked, error, ok,
                          run_dir)

_MAX_BYTES = 1 * 1024 * 1024  # 1 MB cap per read/write


def _run_dir_or_error():
    rd = run_dir()
    if rd is None:
        return None, blocked(
            "no-run",
            "No active run: call session_start first; file tools only work "
            "inside a run.")
    return rd, None


def _finish(tool, args, result):
    _log_step(tool, args, result)
    return result


def _resolve(path, rd):
    """Resolve a run-relative path and prove it stays inside the run dir."""
    if path is None or not str(path).strip():
        return None, blocked("no-path", "path is required")
    raw = str(path).strip()
    if os.path.isabs(raw) or ".." in raw.replace("\\", "/").split("/"):
        return None, blocked("bad-path", "path must be relative to the run "
                                         "directory and must not escape it")
    target = (rd / raw).resolve()
    try:
        target.relative_to(rd.resolve())
    except ValueError:
        return None, blocked("bad-path", "path escapes the run directory")
    return target, None




def write_file(path, content, append=False):
    """Write (or append) a text file inside the active run's directory.
    Use it for the observation log; it cannot reach anywhere else in the
    notebook."""
    rd, err = _run_dir_or_error()
    if err:
        return _finish("write_file", {"path": path}, err)
    target, err = _resolve(path, rd)
    if err:
        return _finish("write_file", {"path": path}, err)
    text = "" if content is None else str(content)
    if len(text.encode("utf-8")) > _MAX_BYTES:
        return _finish("write_file", {"path": path}, blocked(
            "file-too-large", "content exceeds the 1 MB write cap"))
    try:
        target.parent.mkdir(parents=True, exist_ok=True)
        mode = "a" if append else "w"
        with open(target, mode, encoding="utf-8") as fh:
            fh.write(text)
            if append and text and not text.endswith("\n"):
                fh.write("\n")
        return _finish("write_file", {"path": path}, ok(
            path=path, appended=bool(append), length=len(text),
            size_on_disk=target.stat().st_size))
    except Exception as exc:
        return _finish("write_file", {"path": path}, error(exc))
