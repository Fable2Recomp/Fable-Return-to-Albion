"""What the play tools share: the hero in a chunk, Lua literals, and stick-relative bearings.

Every value comes from the game's own natives and shipped Lua functions, run through refii_eval
(research/playctl/world/SHEET.md and act/SHEET.md list each call and where it is registered). No
container walks: nearby things come from the game's own SearchTools.
"""
import math

from .gamelua import run_lua, running_title

PLAYERS = (1, 2)


def lua_str(text):
    """A Lua string literal for `text`."""
    out = str(text).replace("\\", "\\\\").replace("'", "\\'").replace("\n", "\\n").replace("\r", "\\r")
    return "'" + out + "'"


def prelude(title, player):
    """Lua that sets P, h (the player's hero entity), v (vector -> {x,y,z}) and try (pcall, one value).

    Player one is the shipped getter (F2 GetPlayerHero, F3 GetLocalHero); player two is the Refii
    handle of that player's hero, made an entity.
    """
    first = "GetLocalHero()" if title == "Fable3" else "GetPlayerHero()"
    return (
        f"local P = {int(player)} "
        f"local h if P == 1 then h = {first} else h = Refii.entity(Refii.player_hero(P)) end "
        "if h == nil then error('no hero for player ' .. P) end "
        "local function v(p) if p == nil then return nil end return {p:GetX(), p:GetY(), p:GetZ()} end "
        "local function try(f, ...) local ok, r = pcall(f, ...) if ok then return r end return nil end "
    )


def player_of(args):
    player = int(args.get("player") or 1)
    if player not in PLAYERS:
        return None, "player is 1 or 2"
    return player, None


def context(args):
    """(title, player, error) for a play tool call."""
    player, error = player_of(args)
    if error:
        return None, None, error
    title = running_title()
    if title is None:
        return None, None, "the running game named no title log folder (is a run up? refii_ping)"
    return title, player, None


def run(title, player, body, timeout=15.0):
    """Run `body` after the prelude; the body returns one value, which comes back as JSON."""
    return run_lua(prelude(title, player) + body, timeout, as_json=True)


def bearing(origin, forward, point):
    """Distance and the stick that points from `origin` toward `point`, relative to `forward`.

    The guest turns the stick by the camera: world = right * x + forward * y with right =
    cross(forward, up) = (fwd.y, -fwd.x) (F3 TU3 sub_828F3998: `vpermwi128` yzx/zxy + `vsubfp` at
    0x828F3AB0, `vmaddfp` at 0x828F3AC0; F2 sub_8283DF30). One camera for both players on either title.
    """
    if not origin or not point:
        return {}
    dx, dy = point[0] - origin[0], point[1] - origin[1]
    dz = point[2] - origin[2] if len(point) > 2 and len(origin) > 2 else 0.0
    out = {"distance": round(math.sqrt(dx * dx + dy * dy + dz * dz), 2)}
    if not forward:
        return out
    fx, fy = forward[0], forward[1]
    length = math.hypot(fx, fy)
    flat = math.hypot(dx, dy)
    if length < 1e-6 or flat < 1e-6:
        return out
    fx, fy = fx / length, fy / length
    ux, uy = dx / flat, dy / flat
    ly = ux * fx + uy * fy
    lx = ux * fy - uy * fx
    out["bearing"] = round(math.degrees(math.atan2(lx, ly)), 1)
    out["stick"] = {"lx": round(lx, 3), "ly": round(ly, 3)}
    return out
