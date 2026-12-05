"""The running game's own log, without leaving the channel."""
import time

from .. import logcursor
from ..channel import ask, endpoint
from ..registry import tool

SINCE_DESCRIPTION = (
    "A cursor from an earlier reply (every reply carries `cursor`): return only the lines "
    "written after it, plus the new cursor. Read from the files directly, so it also works "
    "after the run has exited. `lines` then caps the reply (default 200, the last ones).")


@tool(
    "refii_log",
    "The tail of the RUNNING game's own log, optionally filtered to lines containing `match` "
    "(case-insensitive). Asks a question of the live run instead of hunting for the right file "
    "afterwards — and it is the running game's log, not a months-old segment from a previous "
    "install. Every reply carries `cursor`; pass it back as `since` for only the new lines.",
    {
        "lines": {"type": "integer", "description": "How many lines (default 40)."},
        "match": {"type": "string", "description": "Only lines containing this."},
        "since": {"type": "string", "description": SINCE_DESCRIPTION},
    },
)
def log(args):
    if args.get("since"):
        return logcursor.read_since(args["since"], "file", match=args.get("match", ""),
                                    limit=args.get("lines", 200))
    reply = ask(
        {"op": "log", "lines": args.get("lines", 40), "match": args.get("match", "")},
        timeout=15.0,
    )
    if reply.get("path"):
        reply["cursor"] = logcursor.cursor_at_end(reply["path"])
    return reply


def _family(which):
    return "launcher" if which == "launcher" else "guest"


@tool(
    "refii_guestlog",
    "The tail of the EMBEDDED guest's own segmented logs (refii_*.log beside the game "
    "binary — the ones the usual location does not hold) or the launcher's log. "
    "Segment-aware, newest file first. Every reply carries `cursor`; pass it back as `since` "
    "for only the lines written after it (rotation-safe).",
    {
        "which": {"type": "string", "enum": ["guest", "launcher"],
                  "description": "Which log family (default guest)."},
        "lines": {"type": "integer", "description": "How many lines (default 40)."},
        "match": {"type": "string", "description": "Only lines containing this."},
        "since": {"type": "string", "description": SINCE_DESCRIPTION},
    },
)
def guestlog(args):
    which = args.get("which", "guest")
    if args.get("since"):
        return logcursor.read_since(args["since"], _family(which), match=args.get("match", ""),
                                    limit=args.get("lines", 200))
    reply = ask(
        {"op": "guestlog", "which": which,
         "lines": args.get("lines", 40), "match": args.get("match", "")},
        timeout=15.0,
    )
    if reply.get("dir"):
        newest = logcursor.newest(_family(which), reply["dir"])
        reply["cursor"] = logcursor.cursor_at_end(newest) if newest else None
    return reply


def guest_cursor_now():
    """(cursor at the end of the running game's newest guest log, error)."""
    reply = ask({"op": "guestlog", "which": "guest", "lines": 1, "match": ""}, timeout=15.0)
    if not reply.get("ok") or not reply.get("dir"):
        return None, reply.get("error") or "the game named no guest log folder"
    newest = logcursor.newest("guest", reply["dir"])
    if newest is None:
        return None, f"no guest log in {reply['dir']}"
    return logcursor.cursor_at_end(newest), None


def wait_guest(match, since=None, timeout=120.0, poll=0.25):
    """Block until a NEW guest-log line contains `match` (case-insensitive), or time out.

    From `since` when given (take it BEFORE the action whose line you wait for, so a line written
    in between is not missed), else from the end of the log now.
    """
    if not match:
        return {"ok": False, "error": "a guest-log wait needs `match`"}
    cursor = since
    if not cursor:
        cursor, error = guest_cursor_now()
        if cursor is None:
            return {"ok": False, "error": error}
    started = time.monotonic()
    deadline = started + timeout
    checked = started
    while True:
        read = logcursor.read_since(cursor, "guest", limit=1000)
        if not read.get("ok"):
            return read
        cursor = read["cursor"]
        needle = match.lower()
        hits = [line for line in read["lines"] if needle in line.lower()]
        if hits:
            return {"ok": True, "line": hits[0], "matches": hits[:20],
                    "elapsed": round(time.monotonic() - started, 3), "cursor": cursor}
        now = time.monotonic()
        if now >= deadline:
            return {"ok": False, "timedOut": True, "error": f"no new guest-log line contains "
                    f"{match!r} within {timeout:g} s", "cursor": cursor}
        if now - checked >= 2.0:
            checked = now
            info, error = endpoint()
            if info is None:
                return {"ok": False, "error": f"the run ended while waiting: {error}",
                        "cursor": cursor}
        time.sleep(poll)
