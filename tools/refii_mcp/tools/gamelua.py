"""Game Lua that answers with a value.

`debug-gamelua:` runs a chunk in the GAME VM on the guest's tick thread and answers one bit (ran,
or not). The value comes back through the game's own log instead: the chunk is wrapped so that
`Refii.log` writes the answer as numbered pieces `[<marker> #i] <piece>|` and then
`[<marker>] ok|error <pieces>`, and the guest log is read from a cursor taken before the post until
that closing line appears. Pieces, because Fable 2's Refii.log copies at most 255 bytes
(mod_lua_natives.cpp NativeLog, `char text[256]`); the `|` keeps a piece's trailing spaces. The marker
is unique per call, so two calls in flight cannot read each other's answer.
"""
import itertools
import json
import os
import re
import secrets
import time

from .. import logcursor
from ..channel import ask
from ..registry import tool
from .logs import guest_cursor_now

_serial = itertools.count(1)

# Bytes of answer per log line: the marker and its tag (~45 bytes) plus this stay under 255.
PIECE = 180

# Only base functions every Lua 5.1 VM has (type, tostring, pairs, select, pcall) and string.sub /
# string.len, which the shipped scripts of both titles call. F3's Havok Script needs two loop
# variables in a pairs loop, which every loop here has.
_TEXT = (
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
    "local function __refii_out(r) local o = '' "
    "for i = 2, r.n do if i > 2 then o = o .. '\\t' end o = o .. __refii_s(r[i], 0) end "
    "return o end "
)

# JSON of the FIRST returned value: tables are arrays when their keys are exactly 1..n.
_JSON = (
    "local function __refii_q(s) local o = '\"' "
    "for i = 1, string.len(s) do local c = string.sub(s, i, i) "
    "if c == '\"' or c == '\\\\' then o = o .. '\\\\' .. c "
    "elseif c == '\\n' then o = o .. '\\\\n' elseif c == '\\r' then o = o .. '\\\\r' "
    "elseif c == '\\t' then o = o .. '\\\\t' else o = o .. c end end "
    "return o .. '\"' end "
    "local function __refii_j(v, d) local t = type(v) "
    "if v == nil then return 'null' end "
    "if t == 'boolean' then return tostring(v) end "
    "if t == 'number' then if v ~= v or v == 1/0 or v == -1/0 then return 'null' end return tostring(v) end "
    "if t == 'table' and d < 6 then "
    "local n, m = 0, 0 for k, x in pairs(v) do n = n + 1 end "
    "while v[m + 1] ~= nil do m = m + 1 end "
    "if m == n then local o = '[' for i = 1, m do if i > 1 then o = o .. ',' end "
    "o = o .. __refii_j(v[i], d + 1) end return o .. ']' end "
    "local o, c = '{', 0 for k, x in pairs(v) do c = c + 1 if c > 1 then o = o .. ',' end "
    "o = o .. __refii_q(tostring(k)) .. ':' .. __refii_j(x, d + 1) end return o .. '}' end "
    "return __refii_q(tostring(v)) end "
    "local function __refii_out(r) if not r[1] then return tostring(r[2]) end "
    "return __refii_j(r[2], 0) end "
)

_RUN = (
    "local function __refii_pack(...) return {n = select('#', ...), ...} end "
    "local __refii_r = __refii_pack(pcall(function() {body}{sep}end)) "
    "local __refii_o = __refii_out(__refii_r) "
    "local __refii_len, __refii_at, __refii_n = string.len(__refii_o), 1, 0 "
    "while __refii_at <= __refii_len do __refii_n = __refii_n + 1 "
    "Refii.log('[{marker} #' .. __refii_n .. '] ' .. "
    "string.sub(__refii_o, __refii_at, __refii_at + " + str(PIECE - 1) + ") .. '|') "
    "__refii_at = __refii_at + " + str(PIECE) + " end "
    "Refii.log('[{marker}] ' .. (__refii_r[1] and 'ok' or 'error') .. ' ' .. __refii_n)"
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


def build_chunk(body, marker, as_json=False):
    """The wrapped chunk posted as debug-gamelua. A multi-line body keeps its own lines."""
    sep = "\n" if "\n" in body else " "
    wrapper = (_JSON if as_json else _TEXT) + _RUN
    # The body goes in last, so text in it that looks like a placeholder is left alone.
    return wrapper.replace("{sep}", sep).replace("{marker}", marker).replace("{body}", body)


def _count(text):
    # F3's numbers are float32 and may print as "3.0".
    return int(float(text))


def parse_result(lines, marker, as_json=False):
    """The reply once the closing `[marker] ok|error N` line is in `lines`, else None.

    `lines` must hold every line since the post: the pieces come before the closing line.
    """
    piece_tag = re.compile(r"\[" + re.escape(marker) + r" #([0-9.]+)\] (.*)$")
    close_tag = re.compile(r"\[" + re.escape(marker) + r"\] (ok|error) ([0-9.]+)\s*$")
    pieces = {}
    for line in lines:
        hit = piece_tag.search(line)
        if hit:
            pieces[_count(hit.group(1))] = hit.group(2)[:-1] if hit.group(2).endswith("|") \
                else hit.group(2)
            continue
        hit = close_tag.search(line)
        if not hit:
            continue
        count = _count(hit.group(2))
        missing = [i for i in range(1, count + 1) if i not in pieces]
        if missing:
            return {"ok": False, "line": line,
                    "error": f"the answer's pieces {missing} of {count} are not in the log"}
        text = "".join(pieces[i] for i in range(1, count + 1))
        if hit.group(1) == "error":
            return {"ok": False, "error": f"the chunk raised: {text}", "line": line}
        if as_json:
            try:
                value = json.loads(text, strict=False) if text else None
            except ValueError as failure:
                return {"ok": False, "error": f"the answer is not JSON ({failure})",
                        "text": text}
            return {"ok": True, "value": value}
        values = text.split("\t") if text else []
        return {"ok": True, "values": values,
                "value": values[0] if len(values) == 1 else (values or None)}
    return None


def run_lua(body, timeout=10.0, as_json=False):
    """Run `body` in the game VM and return its parsed answer (see parse_result)."""
    cursor, error = guest_cursor_now()
    if cursor is None:
        return {"ok": False, "error": error}
    marker = new_marker()
    posted = ask({"op": "lua", "chunk": "@game " + build_chunk(body, marker, as_json)})
    if not posted.get("ok"):
        return posted
    before = posted.get("seqBefore", 0)

    seen = []
    deadline = time.monotonic() + timeout
    failed_at = None
    failed_note = None
    next_result_check = 0.0
    while True:
        read = logcursor.read_since(cursor, "guest", match=marker, limit=5000)
        if not read.get("ok"):
            return read
        cursor = read["cursor"]
        seen.extend(read["lines"])
        result = parse_result(seen, marker, as_json)
        if result is not None:
            result["marker"] = marker
            return result
        now = time.monotonic()
        # The tick pump's bit: 0 means the chunk did not compile, raised outside the pcall
        # (no Refii.log in this VM), or there is no game VM. Give the log a moment first.
        if failed_at is None and now >= next_result_check:
            next_result_check = now + 0.5
            done = ask({"op": "call-result"})
            if done.get("ok") and done.get("seq", 0) > before and str(done.get("r3")) == "0":
                failed_at, failed_note = now, done.get("note")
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


def running_title():
    """'Fable2' or 'Fable3': the title `ping` names, else the folder of its guest log; None without a run."""
    pong = ask({"op": "ping"})
    if pong.get("title") in ("Fable2", "Fable3"):
        return pong["title"]
    reply = ask({"op": "guestlog", "which": "guest", "lines": 1, "match": ""}, timeout=15.0)
    folder = os.path.basename(str(reply.get("dir") or "").rstrip("/\\"))
    return folder if folder in ("Fable2", "Fable3") else None


@tool(
    "refii_eval",
    "Run Lua in the GAME VM (shipped scripts' natives, the Refii API: Refii.health(1), "
    "Refii.position(Refii.player_hero(1)), QuestTracker.GetPrimaryQuestName(...)) and RETURN "
    "its value. Give `expr` (an expression, wrapped as `return <expr>`) or `chunk` (statements "
    "that `return` the value; no trailing `--` comment). Posted as debug-gamelua on the guest's "
    "tick thread, wrapped in pcall; the values come back through Refii.log as guest-log lines "
    "carrying a marker unique to this call, split into pieces so a long answer is not cut. "
    "Values are tostring'd (strings quoted, tables one level deep); several returns come back "
    "as `values`. json=true returns the FIRST value as JSON (nested tables, arrays for 1..n "
    "keys) in `value`. The chunk HAS its side effects. A chunk that blocks waiting for the "
    "player (a question box) never answers: run those with refii_action. Needs the world up "
    "(the game VM). Fable 3 numbers are float32: values above 2^24 come back rounded.",
    {
        "expr": {"type": "string", "description": "An expression to evaluate."},
        "chunk": {"type": "string", "description": "Statements; `return` the value(s)."},
        "json": {"type": "boolean", "description": "Return the first value as JSON (default false)."},
        "timeout": {"type": "number", "description": "Seconds to wait (default 10, max 60)."},
    },
)
def evaluate(args):
    body, error = body_from(args)
    if body is None:
        return {"ok": False, "error": error}
    timeout = max(1.0, min(float(args.get("timeout", 10)), 60.0))
    return run_lua(body, timeout, bool(args.get("json")))
