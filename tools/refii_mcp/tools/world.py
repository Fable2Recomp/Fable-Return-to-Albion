"""refii_world: where a player's hero is, what is around it, and where the story points."""
from ..channel import ask
from ..registry import tool
from .play import bearing, context, run

# The object classes asked for by EC type, with the open-state read the shipped scripts use.
OBJECTS = (
    ("door", "Door", "Door.IsOpen"),
    ("chest", "Chest", "Chest.IsOpen"),
    ("sign", "BuildingSaleSign", None),
    ("exit", "LevelExit", None),
    ("shop", "Shopkeeper", None),
)


def world_body(title, radius, limit, objects=True):
    """The chunk after the prelude: one table with the hero, the story and the nearby things."""
    f3 = title == "Fable3"
    lines = [
        "local out = {player = P} local hid = try(Refii.handle, h) out.id = hid",
        "local hp = h:GetPosition() out.pos = v(hp)",
        "out.facing = try(function() return v(Physics.GetFacingVector(h)) end)",
        "out.hp = try(Health.Get, h) out.hpmax = try(Health.GetMax, h) out.gold = try(Money.Get, h)",
        "out.combat = try(function() return CombatRegister:IsInCombat(h, 10) end)",
        "out.ui = try(GUI.IsUIActive) out.cutscene = try(Refii.in_cutscene, P)",
        "out.quest = try(QuestTracker.GetPrimaryQuestName, h)",
    ]
    if f3:
        lines += [
            "if out.quest ~= nil and out.quest ~= '' then "
            "out.objective = try(QuestTracker.GetActiveObjectiveTag, h, out.quest) end",
            "out.level = try(function() local w, l = GetLevelLoaded() "
            "return {tostring(w), tostring(l)} end)",
        ]
    lines += [
        "local function about(e) return {id = try(Refii.handle, e), "
        "name = try(function() return e:GetName() end), "
        "pos = try(function() return v(e:GetPosition()) end)} end",
        "local t = try(Targeting.GetTarget, h)",
        "if t ~= nil then out.target = about(t) "
        "out.target.within = try(Targeted.IsHeroWithinInteractionDistance, t) "
        "out.target.locked = try(Targeted.IsTargetLockedByHero, t) end",
        "local b = try(GetBreadcrumbEntity)",
        "if b ~= nil then out.trailActive = try(Breadcrumber.IsActive, b) "
        "out.trail = try(function() return v(Breadcrumber.GetTargetPosition(b, false)) end) end",
        "local c = try(Refii.camera_pose, P) if c ~= nil then out.cam = {c.fx, c.fy, c.fz} end",
        f"local R, N = {float(radius)}, {int(limit)}",
        "local function search(kind, ec) local s = SearchTools.StartNewSearch(kind) "
        "if ec ~= nil then SearchTools.FilterWithEC(s, ec) end "
        "SearchTools.FilterWithinDistanceOfPos(s, hp, R) return SearchTools.GetSearchResults(s) end",
        "out.near = {} local n = 0",
        "for _, e in ipairs(try(search, 'creature') or {}) do "
        "local it = about(e) if it.id ~= hid and n < N then n = n + 1 "
        "it.alive = try(function() return e:IsAlive() end) it.hp = try(Health.Get, e) "
        "it.foe = try(Faction.IsMyEnemy, e, h) it.dog = try(IsDog, e) it.hero = try(IsPlayer, e) "
        "out.near[n] = it end end",
    ]
    if objects:
        lines.append("out.objects = {} local m = 0")
        for kind, cls, opened in OBJECTS:
            state = f"it.open = try({opened}, e) " if opened else ""
            lines.append(
                f"for _, e in ipairs(try(function() return search('all', {cls}.GetECType()) end) "
                f"or {{}}) do if m < N then m = m + 1 local it = about(e) it.kind = '{kind}' "
                f"{state}out.objects[m] = it end end")
    lines.append("return out")
    return " ".join(lines)


def annotate(world):
    """Distance and stick bearing on every positioned thing, nearest first."""
    origin = world.get("pos")
    forward = world.get("cam") or world.get("facing")
    world["bearingFrom"] = "camera" if world.get("cam") else "facing"
    for key in ("target",):
        if isinstance(world.get(key), dict):
            world[key].update(bearing(origin, forward, world[key].get("pos")))
    if world.get("trail"):
        world["trailWay"] = bearing(origin, forward, world["trail"])
    for key in ("near", "objects"):
        items = world.get(key) or []
        for item in items:
            item.update(bearing(origin, forward, item.get("pos")))
        items.sort(key=lambda item: item.get("distance", 1e9))
    return world


@tool(
    "refii_world",
    "One call: where a player's hero is and what is around it, from the game's own natives "
    "(game Lua through refii_eval). Hero: id (Refii handle), pos, facing, hp/hpmax, gold, in "
    "combat, UI up, cutscene. Story: primary quest (Fable 3 also its active objective tag and "
    "the level keys; Fable 2's level comes from refii_state), the golden trail's end and whether "
    "the trail is active. The hero's current target (what A acts on) with within-interaction-"
    "distance and lock. Nearby creatures (SearchTools, within `radius`: name, id, pos, alive, hp, "
    "foe, dog, hero) and objects (doors and chests with open state, sale signs, level exits, "
    "shopkeepers). Each positioned thing carries distance, bearing (degrees from the camera "
    "forward, + right) and the stick (lx, ly) that points at it, by the guest's own stick "
    "rotation. Positions are guest axes, z up (refii_camera's are Godot axes).",
    {
        "player": {"type": "integer", "description": "1 (default) or 2."},
        "radius": {"type": "number", "description": "Search radius in metres (default 25)."},
        "limit": {"type": "integer", "description": "Most creatures and most objects (default 24)."},
        "objects": {"type": "boolean", "description": "Include objects (default true)."},
    },
)
def world(args):
    title, player, error = context(args)
    if error:
        return {"ok": False, "error": error}
    radius = max(1.0, min(float(args.get("radius", 25)), 200.0))
    limit = max(1, min(int(args.get("limit", 24)), 64))
    reply = run(title, player, world_body(title, radius, limit, args.get("objects", True) is not False),
                timeout=20.0)
    if not reply.get("ok") or not isinstance(reply.get("value"), dict):
        return reply
    out = annotate(reply["value"])
    out["ok"] = True
    out["title"] = title
    if title == "Fable2":
        state = ask({"op": "state"})
        if state.get("ok"):
            out["level"] = state.get("level")
            out["screen"] = state.get("screen")
    return out
