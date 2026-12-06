"""refii_combat: one fighting action per call, held for as long as the game's own state says.

Holds go through the channel's `hold` op, a LEASE on the player's pad (ModInputPresses.Lease): down
for LEASE seconds past its last renewal, renewed every RENEW seconds while the hold is meant to be
held, and let go at once when a person uses that player's own pad or keyboard. A strike is
Refii.tap. The holds end on the guest's own reads, not a guessed sleep: Combat.IsChargingFlourishAttack for a
flourish, SpellManager.GetCurrentChargingSlotIdx for a spell charge, Block.IsBlocking sampled while X
is held. The F2 contract (research/playctl/act/SHEET.md 3a): X tap = strike, X held = block then a
flourish after FlourishChargeTime (F2 0.35 s, F3 0.8 s), Y held = aim and its release fires, B held =
charge and its release casts, LT = target lock. F2 (research/playctl/open_f2): with the flourish
unlocked, X pushes melee build mode 16, which counts the hold against FlourishChargeTime; without it,
X sends the block request at once. Where a standing hold turns into block with the flourish unlocked
is still open.
"""
import time

from ..channel import ask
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
LEASE = 3.0        # seconds a hold stays down past its last renewal
RENEW = 1.0        # seconds between renewals while a hold is meant to be held
LOCK_HOLD = 10.0   # seconds `lock` keeps LT down unless called again (at most MAX_LEASE)
MAX_LEASE = 60.0   # the game's ceiling on one lease (ModInputPresses.MaxLeaseMs)


def press(title, player, button, held, lease=LEASE):
    """Lease `button` on `player`'s pad for `lease` seconds, or let it go (held False)."""
    return ask({"op": "hold", "player": int(player), "button": button,
                "held": 1 if held else 0, "ms": int(min(lease, MAX_LEASE) * 1000)})


def snapshot(title, player):
    reply = run(title, player, SNAPSHOT)
    return reply.get("value") if reply.get("ok") else {"error": reply.get("error")}


def hold(title, player, button, until, args, clock=time.monotonic, sleep=time.sleep):
    """Hold `button` until the guest's state says so (or the time runs out); ALWAYS let go."""
    samples = []
    started = clock()
    down = press(title, player, button, True)
    if not down.get("ok"):
        press(title, player, button, False)
        return {"ok": False, "error": f"the hold op refused {button}: {down.get('error')}"}
    renewed = clock()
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
            if clock() - renewed >= RENEW:
                press(title, player, button, True)
                renewed = clock()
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
    "One fighting action for a player, through that player's own buttons (the channel's leased `hold` "
    "op / Refii.tap), with the outcome read from the game: before/after snapshots of the hero's "
    "target (name, id, hp, alive, last hit by this hero), blocking, flourish charging, spell "
    "charge level and the running action's name. action: strike (X tap), flourish (X held until "
    "Combat.IsChargingFlourishAttack, else a timed hold), block (X held `hold` s, default 1, "
    "IsBlocking sampled), aim (Y held `hold` s, default 0.6, released = fire), cast (B held until "
    "SpellManager.GetCurrentChargingSlotIdx reaches `level`, default 1, released = cast), "
    "lock / unlock (LT held for `hold` s, default 10, at most 60 — call lock again to keep it — / "
    "let go), release (let go of every button this tool can hold). Every hold is a lease renewed "
    "while it is meant to be held and let go when the call ends, error or not; a person using that "
    "player's own pad or keyboard lets any of them go at once. Pick the spell first with "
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
        lease = min(float(args.get("hold") or LOCK_HOLD), MAX_LEASE)
        reply = press(title, player, LOCK_BUTTON, action == "lock", lease=lease)
        return {"ok": bool(reply.get("ok")), "action": action, "held": reply.get("held"),
                "leaseMs": reply.get("leaseMs"),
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
