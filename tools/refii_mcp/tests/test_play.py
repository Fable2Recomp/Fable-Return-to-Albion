"""The play tools (world, walk, target, combat, express): their chunks compile in Lua 5.1, the world
chunk answers against stubbed natives, the walk always releases, the bearing math; no game."""
from pathlib import Path
import sys
import unittest
from unittest import mock

sys.path.insert(0, str(Path(__file__).resolve().parents[2]))
from refii_mcp.tools import gamelua, play, world, walk, target, combat, express, prompts  # noqa: F401


def lua51():
    try:
        from lupa.lua51 import LuaRuntime
    except ImportError:
        raise unittest.SkipTest("lupa is not installed")
    return LuaRuntime(unpack_returned_tuples=True)


ALL_BODIES = [
    world.world_body("Fable2", 25, 24),
    world.world_body("Fable3", 25, 24),
    walk.start_body({"x": 1, "y": 2, "z": 3}, 1.5, "NAV_SPEED_RUN")[0],
    walk.start_body({"trail": True}, 1.5, "NAV_SPEED_WALK")[0],
    walk.start_body({"entity": 7}, 1.5, "NAV_SPEED_SPRINT")[0],
    walk.POLL, walk.RELEASE, target.READ, combat.SNAPSHOT, express.STATUS,
]


class ChunksCompileTests(unittest.TestCase):
    def test_every_chunk_compiles_wrapped(self):
        lua = lua51()
        for title in ("Fable2", "Fable3"):
            for player in (1, 2):
                for body in ALL_BODIES:
                    chunk = gamelua.build_chunk(play.prelude(title, player) + body, "m", True)
                    ok, error = lua.eval("function(c) local f, e = loadstring(c) "
                                         "return f ~= nil, e end")(chunk)
                    self.assertTrue(ok, f"{title} p{player}: {error}\n{body[:200]}")


STUBS = r"""
local function vec(x, y, z) return {GetX = function() return x end, GetY = function() return y end,
  GetZ = function() return z end} end
local function ent(id, name, x, y) return {id = id, GetName = function() return name end,
  GetPosition = function() return vec(x, y, 0) end, IsAlive = function() return true end} end
local hero = ent(1, 'Hero', 0, 0)
local wolf = ent(2, 'Wolf', 3, 4)
local door = ent(3, 'Door01', 0, 10)
function GetPlayerHero() return hero end
Refii.handle = function(e) return e.id end
Refii.in_cutscene = function() return false end
Refii.camera_pose = function() return {fx = 0, fy = 1, fz = 0} end
Physics = {GetFacingVector = function() return vec(0, 1, 0) end}
Health = {Get = function() return 80 end, GetMax = function() return 100 end}
Money = {Get = function() return 550 end}
CombatRegister = {IsInCombat = function(self, e, d) return false end}
GUI = {IsUIActive = function() return false end}
QuestTracker = {GetPrimaryQuestName = function() return 'Q1' end}
Targeting = {GetTarget = function() return door end}
Targeted = {IsHeroWithinInteractionDistance = function() return true end,
  IsTargetLockedByHero = function() return false end}
function GetBreadcrumbEntity() return {} end
Breadcrumber = {IsActive = function() return true end, GetTargetPosition = function() return vec(5, 5, 0) end}
local results = {creature = {hero, wolf}, Door = {door}}
local pending
SearchTools = {StartNewSearch = function(kind) pending = kind return kind end,
  FilterWithEC = function(s, ec) pending = ec end, FilterWithinDistanceOfPos = function() end,
  GetSearchResults = function(s) return results[pending] or {} end}
Faction = {IsMyEnemy = function(e) return e == wolf end}
function IsDog() return false end
function IsPlayer(e) return e == hero end
Door = {GetECType = function() return 'Door' end, IsOpen = function() return false end}
"""


class WorldTests(unittest.TestCase):
    def test_world_answers_against_stubs(self):
        lua = lua51()
        logged = []
        lua.execute("Refii = {}")
        lua.globals().Refii.log = lambda text: logged.append(str(text))
        lua.execute(STUBS)
        body = play.prelude("Fable2", 1) + world.world_body("Fable2", 25, 24)
        lua.execute(gamelua.build_chunk(body, "m", True))
        got = gamelua.parse_result(logged, "m", True)
        self.assertTrue(got["ok"], got)
        out = world.annotate(got["value"])
        self.assertEqual(out["gold"], 550)
        self.assertEqual(out["quest"], "Q1")
        self.assertEqual([n["name"] for n in out["near"]], ["Wolf"])
        self.assertTrue(out["near"][0]["foe"])
        self.assertEqual(out["near"][0]["distance"], 5.0)
        self.assertEqual([o["kind"] for o in out["objects"]], ["door"])
        self.assertIs(out["objects"][0]["open"], False)
        self.assertTrue(out["target"]["within"])
        self.assertEqual(out["target"]["bearing"], 0.0)
        self.assertEqual(out["trailWay"]["bearing"], 45.0)
        self.assertEqual(out["bearingFrom"], "camera")


class BearingTests(unittest.TestCase):
    def test_ahead_right_behind(self):
        fwd = [0, 1, 0]
        self.assertEqual(play.bearing([0, 0, 0], fwd, [0, 5, 0])["bearing"], 0.0)
        right = play.bearing([0, 0, 0], fwd, [5, 0, 0])
        self.assertEqual(right["bearing"], 90.0)
        self.assertEqual(right["stick"], {"lx": 1.0, "ly": 0.0})
        self.assertEqual(abs(play.bearing([0, 0, 0], fwd, [0, -5, 0])["bearing"]), 180.0)
        self.assertNotIn("bearing", play.bearing([0, 0, 0], None, [1, 1, 0]))

    def test_lua_str(self):
        self.assertEqual(play.lua_str("a'b\\c\n"), "'a\\'b\\\\c\\n'")


class WalkTests(unittest.TestCase):
    def fake(self, polls):
        calls = []

        def run(title, player, body, timeout=15.0):
            calls.append(body)
            if body is walk.RELEASE:
                return {"ok": True, "value": {"pos": [0, 9.5, 0]}}
            value = polls.pop(0)
            if isinstance(value, Exception):
                raise value
            return {"ok": True, "value": value}
        return calls, run

    def clock(self):
        now = [0.0]
        return (lambda: now[0]), (lambda s: now.__setitem__(0, now[0] + s))

    def test_arrives_and_releases(self):
        calls, run = self.fake([{"path": False}, {"path": True}, {"path": True},
                                {"path": False, "turning": False}])
        tick, sleep = self.clock()
        with mock.patch.object(walk, "run", run):
            out = walk.wait_for("Fable2", 1, [0, 10, 0], 1.5, 60, clock=tick, sleep=sleep)
        self.assertTrue(out["arrived"])
        self.assertEqual(out["reason"], "stopped")
        self.assertIs(calls[-1], walk.RELEASE)

    def test_releases_on_timeout_and_on_error(self):
        calls, run = self.fake([{"path": True}] * 400)
        tick, sleep = self.clock()
        with mock.patch.object(walk, "run", run):
            out = walk.wait_for("Fable2", 1, [0, 10, 0], 1.5, 5, clock=tick, sleep=sleep)
        self.assertEqual(out["reason"], "timeout")
        self.assertIs(calls[-1], walk.RELEASE)

        calls, run = self.fake([RuntimeError("channel dropped")])
        with mock.patch.object(walk, "run", run):
            with self.assertRaises(RuntimeError):
                walk.wait_for("Fable2", 1, [0, 10, 0], 1.5, 5, clock=tick, sleep=sleep)
        self.assertIs(calls[-1], walk.RELEASE)

    def test_start_needs_a_place(self):
        self.assertIsNone(walk.start_body({}, 1.5, "NAV_SPEED_RUN")[0])


class CombatTests(unittest.TestCase):
    def test_hold_always_lets_go(self):
        presses = []

        def press(title, player, button, held):
            presses.append((button, held))
            return {"ok": True, "value": True}

        states = iter([{"flourish": False}, {"flourish": True}])
        now = [0.0]
        with mock.patch.object(combat, "press", press), \
                mock.patch.object(combat, "snapshot", lambda t, p: next(states)):
            out = combat.hold("Fable2", 1, "X", "flourish", {},
                              clock=lambda: now[0], sleep=lambda s: now.__setitem__(0, now[0] + s))
        self.assertEqual(out["endedBy"], "flourish charging")
        self.assertEqual(presses, [("X", True), ("X", False)])

        presses.clear()

        def broken(title, player):
            raise RuntimeError("gone")
        with mock.patch.object(combat, "press", press), mock.patch.object(combat, "snapshot", broken):
            with self.assertRaises(RuntimeError):
                combat.hold("Fable2", 1, "B", "charge", {})
        self.assertEqual(presses[-1], ("B", False))

    def test_a_long_hold_renews_its_lease_and_lets_go(self):
        presses = []

        def press(title, player, button, held):
            presses.append((button, held))
            return {"ok": True}

        now = [0.0]
        with mock.patch.object(combat, "press", press), \
                mock.patch.object(combat, "snapshot", lambda t, p: {"blocking": True}):
            out = combat.hold("Fable2", 1, "X", "time", {"hold": 3.5},
                              clock=lambda: now[0], sleep=lambda s: now.__setitem__(0, now[0] + s))
        self.assertTrue(out["released"])
        downs = [held for button, held in presses if held]
        # Down once, then a renewal about every RENEW (1 s) of the 3.5 s hold, each inside the lease.
        self.assertEqual(len(downs), 4)
        self.assertLess(combat.RENEW, combat.LEASE)
        self.assertEqual(presses[-1], ("X", False))

    def test_the_hold_op_carries_a_bounded_lease(self):
        sent = []

        def ask(payload, timeout=5.0):
            sent.append(payload)
            return {"ok": True, "held": ["LT"], "leaseMs": payload["ms"]}
        with mock.patch.object(combat, "ask", ask):
            combat.press("Fable3", 2, "LT", True, lease=600)
            combat.press("Fable3", 2, "LT", False)
        self.assertEqual(sent[0], {"op": "hold", "player": 2, "button": "LT", "held": 1,
                                   "ms": int(combat.MAX_LEASE * 1000)})
        self.assertEqual(sent[1]["held"], 0)


class PromptsTests(unittest.TestCase):
    def test_filters_prompts_and_fills_pooled_titles(self):
        icons = [
            {"type": 34, "title": "", "pooled": True, "slot": 0, "player": 1},
            {"type": 35, "title": "", "pooled": True, "slot": 1, "player": 2},
            {"type": 52, "title": "", "pooled": True, "slot": 2, "player": 1},
            {"type": 7, "title": "", "pooled": False, "slot": -1, "player": 1},
        ]

        def ask(payload, timeout=5.0):
            if payload["op"] == "worldicons":
                return {"ok": True, "icons": [dict(icon) for icon in icons]}
            return {"ok": True, "pieces": [{"id": "WorldIcon1/Contents/Title", "texts": ["Open"]},
                                           {"id": "WorldIcon10/Contents/Title", "texts": ["Wrong"]}]}
        with mock.patch.object(prompts, "ask", ask):
            out = prompts.prompts({})
            self.assertEqual([icon["kind"] for icon in out["prompts"]], ["use", "hold"])
            self.assertEqual(out["prompts"][0]["drawnTitle"], "Open")
            self.assertEqual(prompts.prompts({"player": 2})["count"], 1)
            self.assertEqual(prompts.prompts({"all": True})["count"], 4)

    def test_adds_the_titles_stated_choices(self):
        def ask(payload, timeout=5.0):
            if payload["op"] == "worldicons":
                return {"ok": True, "icons": []}
            if payload["op"] == "prompts":
                return {"ok": True, "choices": [{"text": "Hold Hands", "drawn": True}]}
            return {"ok": True, "pieces": []}
        with mock.patch.object(prompts, "ask", ask):
            out = prompts.prompts({})
            self.assertEqual(out["count"], 1)
            self.assertEqual(out["choices"][0]["text"], "Hold Hands")


if __name__ == "__main__":
    unittest.main()
