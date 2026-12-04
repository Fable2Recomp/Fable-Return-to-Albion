"""Game Lua that answers with a value.

`debug-gamelua:` runs a chunk in the GAME VM on the guest's tick thread and answers one bit (ran,
or not). The value comes back through the game's own log instead: the chunk is wrapped so that
`Refii.log` writes `[<marker>] ok|error <values>`, and the guest log is read from a cursor taken
before the post until that marker appears. The marker is unique per call, so two calls in flight
cannot read each other's answer.
"""
import itertools
import os
import secrets
import time

from .. import logcursor
from ..channel import ask
from ..registry import tool
from .logs import guest_cursor_now

_serial = itertools.count(1)

# Only base functions every Lua 5.1 VM has: type, tostring, pairs, select, pcall. No string or
# table library, in case the game VM does not open them.
_WRAPPER = (
    "local function __refii_s(v, d) "
    "local t = type(v) "
    "if t == 'string' then return '\"' .. v .. '\"' end "
    "if t == 'table' and d < 2 then "
    "local o, n = '{', 0 "
    "for k, x in pairs(v) do n = n + 1 "
    "if n > 32 then o = o .. ' ...' break end "
    "if n > 1 then o = o .. ', ' end "
    "o = o .. tostring(k) .. '=' .. __refii_s(x, d + 1) end "
    "return o .. '}' end "
    "return tostring(v) end "
    "local function __refii_pack(...) return {n = select('#', ...), ...} end "
    "local __refii_r = __refii_pack(pcall(function() {body}{sep}end)) "
    "local __refii_o = '' "
    "for __refii_i = 2, __refii_r.n do "
    "if __refii_i > 2 then __refii_o = __refii_o .. '\\t' end "
    "__refii_o = __refii_o .. __refii_s(__refii_r[__refii_i], 0) end "
    "Refii.log('[{marker}] ' .. (__refii_r[1] and 'ok' or 'error') .. ' ' .. __refii_o)"
)


def new_marker():
    return f"refii-eval-{os.getpid()}-{next(_serial)}-{secrets.token_hex(3)}"


def body_from(args):
    """(Lua body, error): `expr` becomes `return <expr>`; `chunk` is used as written."""
    expr = str(args.get("expr") or "").strip()
    chunk = str(args.get("chunk") or "").strip()
    if bool(expr) == bool(chunk):
        return None, "give exactly one of `expr` (an expression) or `chunk` (statements; " \
                     "`return` the value)"
    return (f"return {expr}" if expr else chunk), None


def build_chunk(body, marker):
    """The wrapped chunk posted as debug-gamelua. A multi-line body keeps its own lines."""
    sep = "\n" if "\n" in body else " "
    # The body goes in last, so text in it that looks like a placeholder is left alone.
    return _WRAPPER.replace("{sep}", sep).replace("{marker}", marker).replace("{body}", body)


def parse_result(lines, marker):
    """The reply for the first line carrying `[marker]`, or None when none does yet."""
    tag = f"[{marker}] "
    for line in lines:
        at = line.find(tag)
        if at < 0:
            continue
        rest = line[at + len(tag):]
        status, _, values_text = rest.partition(" ")
        values = values_text.split("\t") if values_text else []
        if status == "ok":
            return {"ok": True, "values": values,
                    "value": values[0] if len(values) == 1 else (values or None), "line": line}
        return {"ok": False, "error": f"the chunk raised: {values_text}", "line": line}
    return None


@tool(
    "refii_eval",
    "Run Lua in the GAME VM (shipped scripts' natives, the Refii API: Refii.health(1), "
    "Refii.position(Refii.player_hero(1)), QuestTracker.GetPrimaryQuestName(...)) and RETURN "
    "its value. Give `expr` (an expression, wrapped as `return <expr>`) or `chunk` (statements "
    "that `return` the value; no trailing `--` comment). Posted as debug-gamelua on the guest's "
    "tick thread, wrapped in pcall; the values come back through Refii.log as a line of the "
    "guest log carrying a marker unique to this call. Values are tostring'd (strings quoted, "
    "tables one level deep); several returns come back as `values`. The chunk HAS its side "
    "effects. A chunk that blocks waiting for the player (a question box) never answers: run "
    "those with refii_action. Needs the world up (the game VM).",
    {
        "expr": {"type": "string", "description": "An expression to evaluate."},
        "chunk": {"type": "string", "description": "Statements; `return` the value(s)."},
        "timeout": {"type": "number", "description": "Seconds to wait (default 10, max 60)."},
    },
)
def evaluate(args):
    body, error = body_from(args)
    if body is None:
        return {"ok": False, "error": error}
    timeout = max(1.0, min(float(args.get("timeout", 10)), 60.0))

    cursor, error = guest_cursor_now()
    if cursor is None:
        return {"ok": False, "error": error}
    marker = new_marker()
    posted = ask({"op": "lua", "chunk": "@game " + build_chunk(body, marker)})
    if not posted.get("ok"):
        return posted
    before = posted.get("seqBefore", 0)

    deadline = time.monotonic() + timeout
    failed_at = None
    failed_note = None
    next_result_check = 0.0
    while True:
        read = logcursor.read_since(cursor, "guest", limit=5000)
        if not read.get("ok"):
            return read
        cursor = read["cursor"]
        result = parse_result(read["lines"], marker)
        if result is not None:
            result["marker"] = marker
            return result
        now = time.monotonic()
        # The tick pump's bit: 0 means the chunk did not compile, raised outside the pcall
        # (no Refii.log in this VM), or there is no game VM. Give the log a moment first.
        if failed_at is None and now >= next_result_check:
            next_result_check = now + 0.5
            seen = ask({"op": "call-result"})
            if seen.get("ok") and seen.get("seq", 0) > before and str(seen.get("r3")) == "0":
                failed_at, failed_note = now, seen.get("note")
        if failed_at is not None and now - failed_at > 1.5:
            return {"ok": False, "marker": marker,
                    "error": f"the chunk did not run to its answer ({failed_note}): a syntax "
                             "error, no game VM yet, or no Refii.log in it"}
        if now >= deadline:
            return {"ok": False, "marker": marker, "timedOut": True,
                    "error": f"no answer within {timeout:g} s — the tick pump is not draining "
                             "(front end down, guest parked) or the chunk blocked",
                    "queued": posted.get("queued")}
        time.sleep(0.2)
