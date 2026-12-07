"""refii_target: what the hero's A acts on, and choosing it the way the shipped quests do.

A picks the hero targeting component's current target (F2 CAbilityActionPlayerInteract vtable +68,
F3 +84) — exactly Targeting.GetTarget. Choosing: Targeting.SetTarget + SetForceSoftTargetLock(true)
(qc170, qo540), undone with SetForceSoftTargetLock(false).
"""
from ..registry import tool
from .play import bearing, context, run
from .world import world_body

READ = (
    "local t = try(Targeting.GetTarget, h) if t == nil then return {pos = v(h:GetPosition())} end "
    "return {pos = v(h:GetPosition()), target = {id = try(Refii.handle, t), "
    "name = try(function() return t:GetName() end), "
    "tpos = try(function() return v(t:GetPosition()) end), "
    "alive = try(function() return t:IsAlive() end), hp = try(Health.Get, t), "
    "within = try(Targeted.IsHeroWithinInteractionDistance, t), "
    "locked = try(Targeted.IsTargetLockedByHero, t)}}"
)


def shape(value):
    target = value.get("target")
    if not target:
        return {"ok": True, "target": None}
    target["pos"] = target.pop("tpos", None)
    target.update(bearing(value.get("pos"), None, target.get("pos")))
    return {"ok": True, "target": target}


def find_by_name(title, player, name, radius):
    """(Refii handle, entry, error): the nearest creature or object whose name contains `name`."""
    reply = run(title, player, world_body(title, radius, 64), timeout=20.0)
    if not reply.get("ok"):
        return None, None, reply.get("error")
    world = reply.get("value") or {}
    needle = name.lower()
    found = []
    for item in (world.get("near") or []) + (world.get("objects") or []):
        label = str(item.get("name") or "")
        if needle in label.lower() and item.get("id"):
            item.update(bearing(world.get("pos"), None, item.get("pos")))
            exact = label.lower() == needle
            found.append((not exact, item.get("distance", 1e9), item))
    if not found:
        return None, None, f"nothing named like {name!r} within {radius:g} m"
    found.sort(key=lambda entry: (entry[0], entry[1]))
    return found[0][2]["id"], found[0][2], None


@tool(
    "refii_target",
    "The hero's current target — what A acts on (Targeting.GetTarget: name, Refii handle, pos, "
    "distance, alive, hp, within interaction distance, locked). do='set' makes `entity` (a Refii "
    "handle) or the nearest thing whose name contains `name` the hero's target and holds it with "
    "the forced soft lock, as the shipped quests do; do='clear' drops the forced lock. Prefer "
    "walking up and facing a thing; force only when the pick is ambiguous (a stall and its "
    "sale sign).",
    {
        "do": {"type": "string", "enum": ["get", "set", "clear"]},
        "entity": {"type": "integer", "description": "set: a Refii handle (refii_world ids)."},
        "name": {"type": "string", "description": "set: part of the entity's name."},
        "radius": {"type": "number", "description": "set by name: search radius (default 25)."},
        "player": {"type": "integer", "description": "1 (default) or 2."},
    },
)
def target(args):
    title, player, error = context(args)
    if error:
        return {"ok": False, "error": error}
    verb = str(args.get("do") or "get")
    if verb == "get":
        reply = run(title, player, READ)
        return shape(reply["value"] or {}) if reply.get("ok") else reply
    if verb == "clear":
        reply = run(title, player, "Targeting.SetForceSoftTargetLock(h, false) " + READ)
        return shape(reply["value"] or {}) if reply.get("ok") else reply
    if verb != "set":
        return {"ok": False, "error": "do is get, set or clear"}

    picked = None
    if args.get("entity") is not None:
        handle = int(args["entity"])
    elif args.get("name"):
        handle, picked, error = find_by_name(title, player, str(args["name"]),
                                             float(args.get("radius", 25)))
        if handle is None:
            return {"ok": False, "error": error}
    else:
        return {"ok": False, "error": "set needs entity or name"}
    reply = run(title, player,
                f"local e = Refii.entity({int(handle)}) if e == nil then error('no such entity') end "
                "Targeting.SetTarget(h, e) Targeting.SetForceSoftTargetLock(h, true) " + READ)
    if not reply.get("ok"):
        return reply
    out = shape(reply["value"] or {})
    out["forced"] = True
    if picked:
        out["picked"] = picked.get("name")
    return out
