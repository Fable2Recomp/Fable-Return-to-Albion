"""refii_combat: one fighting action per call, held for as long as the game's own state says.

The buttons go through Refii.press / Refii.tap (per-player holds that persist across calls); the
holds end on the guest's own reads, not a guessed sleep: Combat.IsChargingFlourishAttack for a
flourish, SpellManager.GetCurrentChargingSlotIdx for a spell charge, Block.IsBlocking sampled while X
is held. The F2 contract (research/playctl/act/SHEET.md 3a): X tap = strike, X held = block then a
flourish after FlourishChargeTime (F2 0.35 s, F3 0.8 s), Y held = aim and its release fires, B held =
charge and its release casts, LT = target lock. F2 (research/playctl/open_f2): with the flourish
unlocked, X pushes melee build mode 16, which counts the hold against FlourishChargeTime; without it,
X sends the block request at once. Where a standing hold turns into block with the flourish unlocked
is still open.
"""
import time

from ..registry import tool
from .play import context, run

SNAPSHOT = (
    "local t = try(Targeting.GetTarget, h) "
    "local o = {blocking = try(Block.IsBlocking, h), flourish = try(Combat.IsChargingFlourishAttack, h), "
    "charge = try(SpellManager.GetCurrentChargingSlotIdx, h), "
    "action = try(function() return Refii.action_name(Refii.current_action(h)) end)} "
    "if t ~= nil then local hid = try(Refii.handle, h) "
    "o.target = {id = try(Refii.handle, t), name = try(function() return t:GetName() end), "
    "hp = try(Health.Get, t), alive = try(function() return t:IsAlive() end), "
    "hitByMe = try(function() return Refii.handle(Combat.GetLastEntityThatHitMe(t)) == hid end)} end "
    "return o"
)

# action -> (button, what ends the hold)
ACTIONS = {
    "strike": ("X", None),
    "flourish": ("X", "flourish"),
    "block": ("X", "time"),
    "aim": ("Y", "time"),
    "cast": ("B", "charge"),
}
LOCK_BUTTON = "LT"
ALL_BUTTONS = ("X", "Y", "B", "A", "LT", "RT")
FLOURISH_FALLBACK = {"Fable2": 0.45, "Fable3": 0.9}


def press(title, player, button, held):
    return run(title, player, f"return Refii.press(P, '{button}', {'true' if held else 'false'})")


def snapshot(title, player):
    reply = run(title, player, SNAPSHOT)
    return reply.get("value") if reply.get("ok") else {"error": reply.get("error")}


def hold(title, player, button, until, args, clock=time.monotonic, sleep=time.sleep):
    """Hold `button` until the guest's state says so (or the time runs out); ALWAYS let go."""
    samples = []
    started = clock()
    down = press(title, player, button, True)
    if not down.get("ok") or down.get("value") is False:
        press(title, player, button, False)
        return {"ok": False, "error": f"Refii.press refused {button}: {down.get('error') or down.get('value')}"}
    reason = "time"
    try:
        if until == "flourish":
            limit = float(args.get("hold") or 3.0)
        elif until == "charge":
            limit = float(args.get("hold") or 8.0)
        else:
            limit = float(args.get("hold") or (1.0 if until == "time" and button == "X" else 0.6))
        level = int(args.get("level") or 1)
        while clock() - started < limit:
            state = snapshot(title, player) or {}
            state["t"] = round(clock() - started, 2)
            samples.append(state)
            if until == "flourish" and state.get("flourish"):
                reason = "flourish charging"
                break
            if until == "flourish" and state.get("flourish") is None and \
                    clock() - started >= FLOURISH_FALLBACK.get(title, 0.9):
                reason = "timed (no IsChargingFlourishAttack read)"
                break
            if until == "charge" and isinstance(state.get("charge"), (int, float)) and \
                    state["charge"] >= level:
                reason = f"charge {state['charge']}"
                break
            sleep(0.1)
    finally:
        up = press(title, player, button, False)
    return {"ok": True, "held": round(clock() - started, 2), "endedBy": reason,
            "released": bool(up.get("ok")), "samples": samples}


@tool(
    "refii_combat",
    "One fighting action for a player, through that player's own buttons (Refii.press / "
    "Refii.tap), with the outcome read from the game: before/after snapshots of the hero's "
    "target (name, id, hp, alive, last hit by this hero), blocking, flourish charging, spell "
    "charge level and the running action's name. action: strike (X tap), flourish (X held until "
    "Combat.IsChargingFlourishAttack, else a timed hold), block (X held `hold` s, default 1, "
    "IsBlocking sampled), aim (Y held `hold` s, default 0.6, released = fire), cast (B held until "
    "SpellManager.GetCurrentChargingSlotIdx reaches `level`, default 1, released = cast), "
    "lock / unlock (LT held / let go), release (let go of every button this tool can hold). "
    "Every hold is let go when the call ends, error or not. Pick the spell first with "
    "refii_action SpellAssign:<slot>:<spell> on Fable 2.",
    {
        "action": {"type": "string",
                   "enum": list(ACTIONS) + ["lock", "unlock", "release"]},
        "hold": {"type": "number", "description": "Seconds to hold (see each action)."},
        "level": {"type": "integer", "description": "cast: the charge level to release at."},
        "settle": {"type": "number", "description": "Seconds before the after snapshot (default 0.6)."},
        "player": {"type": "integer", "description": "1 (default) or 2."},
    },
    ["action"],
)
def combat(args):
    title, player, error = context(args)
    if error:
        return {"ok": False, "error": error}
    action = str(args.get("action"))
    if action in ("lock", "unlock"):
        reply = press(title, player, LOCK_BUTTON, action == "lock")
        return {"ok": bool(reply.get("ok")), "action": action, "pressed": reply.get("value"),
                "after": snapshot(title, player), **({} if reply.get("ok") else {"error": reply.get("error")})}
    if action == "release":
        for button in ALL_BUTTONS:
            press(title, player, button, False)
        return {"ok": True, "released": list(ALL_BUTTONS)}
    if action not in ACTIONS:
        return {"ok": False, "error": f"action is one of {', '.join(list(ACTIONS) + ['lock', 'unlock', 'release'])}"}

    before = snapshot(title, player)
    button, until = ACTIONS[action]
    if until is None:
        reply = run(title, player, f"return Refii.tap(P, '{button}', 2)")
        result = {"ok": bool(reply.get("ok")) and reply.get("value") is not False,
                  "tapped": button, **({} if reply.get("ok") else {"error": reply.get("error")})}
    else:
        result = hold(title, player, button, until, args)
    time.sleep(max(0.0, min(float(args.get("settle", 0.6)), 5.0)))
    result.update({"action": action, "before": before, "after": snapshot(title, player)})
    return result
