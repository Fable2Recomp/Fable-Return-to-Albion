"""refii_walk: the game's own scripted hero walk, as its interactive cutscenes do it.

ai/interactivecutscenegroupmind.lua (both titles): Player.StartScriptControlMode(hero) ->
Navigation.MoveToPosition(hero, {position, speed, radius}) -> each tick, done when not
Navigation.IsPathfinding and not NavigatorControl.IsFacingTurningDirection ->
Navigation.ResetNavigationConstraints + Player.StopScriptControlMode. A release also calls
Navigation.StopMoving: a timed-out walk otherwise keeps pathfinding after the script mode ends, and the
navigator holds the hero against the pad. Player input is off while the
script mode is up (F2 mode 24, F3 mode 28; research/playctl/act/SHEET.md 1a), so the release is
never skipped: every path out of a wait releases.
"""
import math
import time

from ..channel import handshake_path
from ..registry import tool
from .play import context, run

SPEEDS = {"walk": "NAV_SPEED_WALK", "run": "NAV_SPEED_RUN", "sprint": "NAV_SPEED_SPRINT"}

# (handshake, player) -> the target a started walk heads for, until it is released.
_held = {}


def start_body(args, radius, speed):
    """The chunk that takes control and asks for the path, or (None, error)."""
    if args.get("trail"):
        where = ("local b = GetBreadcrumbEntity() if b == nil then error('no golden trail') end "
                 "local pos = Breadcrumber.GetTargetPosition(b, false)")
    elif args.get("entity") is not None:
        where = (f"local e = Refii.entity({int(args['entity'])}) "
                 "if e == nil then error('no such entity') end local pos = e:GetPosition()")
    elif all(args.get(axis) is not None for axis in ("x", "y", "z")):
        where = f"local pos = CVector3({float(args['x'])}, {float(args['y'])}, {float(args['z'])})"
    else:
        return None, "give x, y, z (guest axes), entity (a Refii handle) or trail=true"
    return (
        f"{where} "
        "Player.StartScriptControlMode(h) "
        f"local ok = Navigation.MoveToPosition(h, {{position = pos, speed = ENavigationSpeed.{speed}, "
        f"radius = {float(radius)}}}) "
        "if not ok then try(Navigation.StopMoving, h) try(Navigation.ResetNavigationConstraints, h) Player.StopScriptControlMode(h) end "
        "return {ok = ok, target = v(pos), from = v(h:GetPosition())}"
    ), None


POLL = ("return {path = Navigation.IsPathfinding(h), failed = try(Navigation.HasFailed, h), "
        "turning = try(NavigatorControl.IsFacingTurningDirection, h), pos = v(h:GetPosition())}")

RELEASE = ("try(Navigation.StopMoving, h) try(Navigation.ResetNavigationConstraints, h) Player.StopScriptControlMode(h) "
           "return {pos = v(h:GetPosition())}")


def _distance(a, b):
    if not a or not b:
        return None
    return round(math.dist(a[:3], b[:3]), 2)


def release(title, player):
    reply = run(title, player, RELEASE)
    if reply.get("ok"):
        _held.pop((handshake_path(), player), None)
    return reply


def wait_for(title, player, target, radius, timeout, clock=time.monotonic, sleep=time.sleep):
    """Poll the walk until it ends, then ALWAYS release. Returns the outcome."""
    started = clock()
    seen_path = False
    last = {}
    reason = "timeout"
    try:
        while clock() - started < timeout:
            poll = run(title, player, POLL)
            if not poll.get("ok"):
                reason = "error: " + str(poll.get("error"))
                break
            last = poll.get("value") or {}
            if last.get("failed"):
                reason = "failed"
                break
            if last.get("path"):
                seen_path = True
            # The path request is answered a tick or more after MoveToPosition: until the walk
            # has been seen pathfinding (or two seconds pass), "not pathfinding" is not arrival.
            elif (seen_path or clock() - started > 2.0) and not last.get("turning"):
                reason = "stopped"
                break
            sleep(0.5)
    finally:
        freed = release(title, player)
    pos = ((freed.get("value") or {}).get("pos")) or last.get("pos")
    distance = _distance(pos, target)
    return {
        "ok": reason == "stopped" and distance is not None and distance <= radius + 1.0,
        "reason": reason,
        "arrived": distance is not None and distance <= radius + 1.0,
        "distance": distance,
        "pos": pos,
        "target": target,
        "elapsed": round(clock() - started, 2),
        "released": bool(freed.get("ok")),
        **({} if freed.get("ok") else {"releaseError": freed.get("error")}),
    }


@tool(
    "refii_walk",
    "Walk a player's hero on the game's own pathfinder, the way its interactive cutscenes do: "
    "Player.StartScriptControlMode, Navigation.MoveToPosition, wait while Navigation."
    "IsPathfinding, then Navigation.ResetNavigationConstraints + Player.StopScriptControlMode. "
    "The pad does nothing while the walk holds the hero; control is ALWAYS given back when the "
    "walk ends, fails, times out or errors. do='to' (default) takes x/y/z (guest axes, z up), "
    "entity (a Refii handle from refii_world) or trail=true (the golden trail's end) and, unless "
    "wait=false, waits and releases; do='wait' waits on a walk started with wait=false; "
    "do='release' gives control back now; do='status' lists walks still holding a hero. "
    "Player two's hero is not proven under script control yet.",
    {
        "do": {"type": "string", "enum": ["to", "wait", "release", "status"]},
        "x": {"type": "number"}, "y": {"type": "number"}, "z": {"type": "number"},
        "entity": {"type": "integer", "description": "Walk to this entity (a Refii handle)."},
        "trail": {"type": "boolean", "description": "Walk to the golden trail's end."},
        "speed": {"type": "string", "enum": list(SPEEDS), "description": "Default run."},
        "radius": {"type": "number", "description": "Arrival radius in metres (default 1.5)."},
        "wait": {"type": "boolean", "description": "to: wait for the walk and release (default true)."},
        "timeout": {"type": "number", "description": "Seconds to wait (default 60, max 300)."},
        "player": {"type": "integer", "description": "1 (default) or 2."},
    },
)
def walk(args):
    verb = str(args.get("do") or "to")
    if verb == "status":
        here = handshake_path()
        return {"ok": True, "held": [{"player": player, "target": target}
                                     for (path, player), target in _held.items() if path == here]}
    title, player, error = context(args)
    if error:
        return {"ok": False, "error": error}
    radius = max(0.2, float(args.get("radius", 1.5)))
    timeout = max(1.0, min(float(args.get("timeout", 60)), 300.0))
    key = (handshake_path(), player)

    if verb == "release":
        return release(title, player)
    if verb == "wait":
        if key not in _held:
            return {"ok": False, "error": f"no walk started here for player {player}"}
        return wait_for(title, player, _held[key], radius, timeout)
    if verb != "to":
        return {"ok": False, "error": "do is to, wait, release or status"}

    speed = SPEEDS.get(str(args.get("speed") or "run").lower())
    if speed is None:
        return {"ok": False, "error": f"speed is one of {', '.join(SPEEDS)}"}
    body, error = start_body(args, radius, speed)
    if body is None:
        return {"ok": False, "error": error}
    started = run(title, player, body)
    if not started.get("ok"):
        # The chunk may have raised after taking control: give it back.
        started["release"] = release(title, player).get("ok")
        return started
    value = started.get("value") or {}
    if not value.get("ok"):
        return {"ok": False, "error": "Navigation.MoveToPosition refused the walk (control given back)",
                **value}
    _held[key] = value.get("target")
    if args.get("wait", True) is False:
        return {"ok": True, "started": True, **value}
    outcome = wait_for(title, player, value.get("target"), radius, timeout)
    outcome["from"] = value.get("from")
    return outcome
