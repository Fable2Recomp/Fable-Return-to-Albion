"""Assertions against the live game — the primitive UI contract tests are made of."""
import time

from ..channel import ask
from ..registry import tool


def _dig(source, path):
    node = source
    for part in str(path).split("."):
        if isinstance(node, dict) and part in node:
            node = node[part]
        elif isinstance(node, list) and part.isdigit() and int(part) < len(node):
            node = node[int(part)]
        else:
            return None, False
    return node, True


@tool(
    "refii_expect",
    "Assert states through the channel and report pass/fail per check — the regression "
    "primitive. `checks` is a list of {op, path, equals?, contains?}: op is a channel op "
    "(state, frontend, rows, elements, hud ...), path is dotted into its reply "
    "(e.g. 'screen', 'rows.0.label'), and the value must equal `equals` or contain "
    "`contains`. Extra op arguments ride in `args`. ok=false when any check fails. "
    "until=true polls the checks (fresh replies each round, every `interval` seconds) until "
    "they ALL pass or `timeout` runs out; the reply then carries `rounds`, `elapsed` and, on "
    "a timeout, the last values seen.",
    {
        "checks": {
            "type": "array",
            "items": {"type": "object"},
            "description": "The assertions.",
        },
        "until": {"type": "boolean",
                  "description": "Poll until every check passes (default false: check once)."},
        "timeout": {"type": "number",
                    "description": "With until: seconds before giving up (default 30, max 570)."},
        "interval": {"type": "number",
                     "description": "With until: seconds between rounds (default 0.5, min 0.1)."},
    },
    ["checks"],
)
def expect(args):
    checks = args.get("checks", [])
    if not args.get("until"):
        return run_checks(checks, ask)
    timeout = max(0.1, min(float(args.get("timeout", 30)), 570.0))
    interval = max(0.1, float(args.get("interval", 0.5)))
    return poll_checks(checks, ask, timeout, interval)


def poll_checks(checks, asker, timeout, interval, clock=time.monotonic, sleep=time.sleep):
    """run_checks every `interval` until all pass or `timeout` seconds have gone."""
    started = clock()
    rounds = 0
    while True:
        rounds += 1
        result = run_checks(checks, asker)
        elapsed = clock() - started
        if result["passed"] or elapsed >= timeout:
            result["rounds"] = rounds
            result["elapsed"] = round(elapsed, 3)
            if not result["passed"]:
                result["timedOut"] = True
            return result
        sleep(min(interval, max(0.0, timeout - elapsed)))


def run_checks(checks, asker):
    """One round: each distinct op asked once, every check judged against its reply."""
    results = []
    passed = True
    replies = {}
    for check in checks:
        op = str(check.get("op", "state"))
        key = op + repr(sorted((check.get("args") or {}).items()))
        if key not in replies:
            replies[key] = asker({"op": op, **(check.get("args") or {})}, timeout=15.0)
        reply = replies[key]
        outcome = {"op": op, "path": check.get("path")}
        if not reply.get("ok"):
            outcome["failed"] = f"op error: {reply.get('error')}"
            passed = False
            results.append(outcome)
            continue
        value, found = _dig(reply, check.get("path", ""))
        outcome["value"] = value
        if not found:
            outcome["failed"] = "path not present"
            passed = False
        elif "equals" in check and str(value) != str(check["equals"]):
            outcome["failed"] = f"wanted {check['equals']!r}"
            passed = False
        elif "contains" in check and str(check["contains"]).lower() not in str(value).lower():
            outcome["failed"] = f"wanted it to contain {check['contains']!r}"
            passed = False
        results.append(outcome)
    return {"ok": passed, "passed": passed, "checks": results}
