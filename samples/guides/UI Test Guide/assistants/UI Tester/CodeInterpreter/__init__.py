"""UI Test Guide browser tools - Playwright primitives for UI-only testing.

Each tool call is an independent Python process. The browser is a detached
Chromium reached over CDP; page state, refs and evidence persist on disk under
Output/runs/<run-id>/ (created by session_start). Targets are addressed by the
ref numbers returned by snapshot().
"""

from .uit_session import (login, navigate, session_start, session_status,
                          session_stop, wait_for)
from .uit_observe import (get_attribute, get_console_errors, get_text,
                          list_options, snapshot)
from .uit_action import (click, hover, press_key, right_click, scroll,
                         select_option, type_text)
from .uit_evidence import screenshot
from .uit_files import write_file

__all__ = [
    # session / navigation
    "session_start", "session_status", "session_stop", "login", "navigate",
    "wait_for",
    # observation
    "snapshot", "get_text", "get_attribute", "list_options",
    "get_console_errors",
    # interaction
    "click", "type_text", "press_key", "right_click", "select_option",
    "hover", "scroll",
    # evidence
    "screenshot",
    # run files (one-way: the guide reads with its own tools)
    "write_file",
]
