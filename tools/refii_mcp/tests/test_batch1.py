"""Log cursors, refii_eval's wrapper and parser, shot crops, instances, polling expect; no game."""
from pathlib import Path
import json
import os
import shutil
import sys
import tempfile
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parents[2]))
from refii_mcp import channel, logcursor, registry
from refii_mcp.tools import gamelua, expect  # noqa: F401  (registers the tools)
from refii_mcp.tools.expect import poll_checks
from refii_mcp.tools.view import crop_box


def scratch():
    # Never /tmp: the root partition is small. TMPDIR or the refii scratch folder on /home.
    base = os.environ.get("TMPDIR") or os.path.expanduser("~/.cache/refii-scratch")
    os.makedirs(base, exist_ok=True)
    return tempfile.mkdtemp(prefix="refii-mcp-test-", dir=base)


class LogCursorTests(unittest.TestCase):
    def setUp(self):
        self.dir = scratch()

    def tearDown(self):
        shutil.rmtree(self.dir, ignore_errors=True)

    def write(self, name, text, mode="a"):
        path = os.path.join(self.dir, name)
        with open(path, mode) as handle:
            handle.write(text)
        return path

    def test_cursor_stops_before_a_half_written_line(self):
        path = self.write("refii_7.log", "one\ntwo\nthr")
        cursor = logcursor.cursor_at_end(path)
        self.assertEqual(logcursor.parse_cursor(cursor)[1], len("one\ntwo\n"))
        self.write("refii_7.log", "ee\nfour\n")
        read = logcursor.read_since(cursor, "guest")
        self.assertEqual(read["lines"], ["three", "four"])
        again = logcursor.read_since(read["cursor"], "guest")
        self.assertEqual(again["lines"], [])

    def test_match_and_limit(self):
        path = self.write("refii_7.log", "")
        cursor = logcursor.cursor_at_end(path)
        self.write("refii_7.log", "".join(f"[mod lua] x{i}\nother\n" for i in range(5)))
        read = logcursor.read_since(cursor, "guest", match="MOD LUA", limit=2)
        self.assertEqual(read["lines"], ["[mod lua] x3", "[mod lua] x4"])
        self.assertEqual(read["dropped"], 3)

    def test_rotation_keeps_the_rest_of_the_segment_then_the_new_file(self):
        path = self.write("refii_8.log", "a\n")
        cursor = logcursor.cursor_at_end(path)
        self.write("refii_8.log", "b\n")
        os.rename(path, os.path.join(self.dir, "refii_8.1.log"))  # spdlog's rotation
        os.utime(os.path.join(self.dir, "refii_8.1.log"), ns=(1, 1_000_000_000))
        self.write("refii_8.log", "c\n", mode="w")
        read = logcursor.read_since(cursor, "guest")
        self.assertEqual(read["lines"], ["b", "c"])

    def test_a_replaced_single_file_is_read_from_its_start(self):
        path = self.write("godot.log", "old\n")
        cursor = logcursor.cursor_at_end(path)
        os.rename(path, os.path.join(self.dir, "godot2026.log"))
        new = self.write("godot.log", "fresh\n", mode="w")
        os.utime(new, ns=(2**62, 2**62))
        read = logcursor.read_since(cursor, "file")
        self.assertEqual(read["lines"], ["fresh"])

    def test_guest_family_skips_hang_and_crash_files(self):
        for name in ("refii_9.log", "refii_9.1.log", "refiii_3.log", "refii_hang_1.txt",
                     "refii_crash.log", "godot.log"):
            self.write(name, "x\n")
        names = sorted(os.path.basename(f[0]) for f in logcursor.family("guest", self.dir))
        self.assertEqual(names, ["refii_9.1.log", "refii_9.log", "refiii_3.log"])

    def test_bad_cursor(self):
        self.assertFalse(logcursor.read_since("nonsense", "guest")["ok"])


class EvalTests(unittest.TestCase):
    def test_body(self):
        self.assertEqual(gamelua.body_from({"expr": "Refii.health(1)"}),
                         ("return Refii.health(1)", None))
        self.assertEqual(gamelua.body_from({"chunk": "local h = 1 return h"})[0],
                         "local h = 1 return h")
        self.assertIsNone(gamelua.body_from({})[0])
        self.assertIsNone(gamelua.body_from({"expr": "1", "chunk": "return 2"})[0])

    def test_markers_differ(self):
        self.assertNotEqual(gamelua.new_marker(), gamelua.new_marker())

    def test_chunk_carries_marker_and_body(self):
        chunk = gamelua.build_chunk("return {marker}", "refii-eval-1-1-abc")
        self.assertIn("'[refii-eval-1-1-abc] '", chunk)
        self.assertIn("'[refii-eval-1-1-abc #'", chunk)
        self.assertIn("pcall(function() return {marker} end)", chunk)
        self.assertNotIn("\n", chunk)
        self.assertIn("\nend)", gamelua.build_chunk("local a = 1\nreturn a", "m"))
        self.assertIn("__refii_j", gamelua.build_chunk("return 1", "m", as_json=True))

    def test_parse(self):
        marker = "refii-eval-9-2-ff"
        stamp = "[2026-11-30 16:00:00.000] [info] [mod lua] "
        lines = ["[mod lua] [refii-eval-9-1-ee] ok 0",
                 f"{stamp}[{marker} #1] 550\t\"He|",
                 f"{stamp}[{marker} #2] ro\"\tnil|",
                 f"{stamp}[{marker}] ok 2"]
        got = gamelua.parse_result(lines, marker)
        self.assertEqual(got["values"], ["550", "\"Hero\"", "nil"])
        self.assertTrue(got["ok"])
        one = gamelua.parse_result([f"[{marker} #1] 550 |", f"[{marker}] ok 1"], marker)
        self.assertEqual(one["value"], "550 ")
        none = gamelua.parse_result([f"[mod lua] [{marker}] ok 0"], marker)
        self.assertIsNone(none["value"])
        error = gamelua.parse_result([f"[{marker} #1] attempt to call nil|",
                                      f"[{marker}] error 1.0"], marker)
        self.assertFalse(error["ok"])
        self.assertIn("attempt to call nil", error["error"])
        self.assertIsNone(gamelua.parse_result(lines[:3], marker))
        lost = gamelua.parse_result([f"[{marker} #1] x|", f"[{marker}] ok 2"], marker)
        self.assertFalse(lost["ok"])
        js = gamelua.parse_result([f"[{marker} #1] {{\"a\":[1,2]}}|", f"[{marker}] ok 1"],
                                  marker, as_json=True)
        self.assertEqual(js["value"], {"a": [1, 2]})


class EvalWrapperInLuaTests(unittest.TestCase):
    """The wrapper run in a real Lua 5.1 (lupa), with Refii.log captured. Skipped without lupa."""

    def run_wrapped(self, body, as_json=False):
        try:
            from lupa.lua51 import LuaRuntime
        except ImportError:
            self.skipTest("lupa is not installed")
        lua = LuaRuntime(unpack_returned_tuples=True)
        logged = []
        lua.execute("Refii = {}")
        lua.globals().Refii.log = lambda text: logged.append(str(text))
        marker = "refii-eval-1-1-abc"
        lua.execute(gamelua.build_chunk(body, marker, as_json))
        for line in logged:
            self.assertLessEqual(len(line.encode()), 255, line)
        return gamelua.parse_result([f"[mod lua] {line}" for line in logged], marker, as_json)

    def test_text_values(self):
        got = self.run_wrapped("return 550, 'Hero', nil")
        self.assertEqual(got["values"], ["550", "\"Hero\"", "nil"])

    def test_long_answer_is_split_and_rejoined(self):
        got = self.run_wrapped("local s = '' for i = 1, 300 do s = s .. 'ab ' end return s")
        self.assertEqual(got["value"], "\"" + "ab " * 300 + "\"")

    def test_error(self):
        got = self.run_wrapped("return nil + 1")
        self.assertFalse(got["ok"])
        self.assertIn("arithmetic", got["error"])

    def test_json(self):
        got = self.run_wrapped(
            "return {pos = {1.5, -2, 3}, name = 'a\"b\\\\c\\n', ok = true, none = nil, "
            "list = {}, near = {{id = 4, foe = false}}}", as_json=True)
        self.assertEqual(got["value"], {"pos": [1.5, -2, 3], "name": "a\"b\\c\n", "ok": True,
                                        "list": [], "near": [{"id": 4, "foe": False}]})
        self.assertIsNone(self.run_wrapped("return 0/0", as_json=True)["value"])
        big = self.run_wrapped("local t = {} for i = 1, 200 do t[i] = {x = i} end return t",
                               as_json=True)
        self.assertEqual(len(big["value"]), 200)


class CropTests(unittest.TestCase):
    def test_region_clamped(self):
        self.assertEqual(crop_box(2560, 1440, region=[2400, 1300, 400, 400])[0],
                         (2400, 1300, 2560, 1440))
        self.assertIsNone(crop_box(2560, 1440, region=[3000, 0, 10, 10])[0])

    def test_player_halves(self):
        self.assertEqual(crop_box(2560, 1440, player=2, split=True)[0], (1280, 0, 2560, 1440))
        self.assertEqual(crop_box(2560, 1440, player=1, split=True)[0], (0, 0, 1280, 1440))
        self.assertEqual(crop_box(2560, 1440, player=2, split=True, stacked=True)[0],
                         (0, 720, 2560, 1440))
        self.assertEqual(crop_box(2560, 1440, player=2, split=False)[0], (0, 0, 2560, 1440))

    def test_both_refused(self):
        self.assertIsNone(crop_box(10, 10, region=[0, 0, 5, 5], player=1)[0])


class InstanceTests(unittest.TestCase):
    def setUp(self):
        self.dir = scratch()
        self.saved = (channel.HANDSHAKE, list(channel.TWIN_HANDSHAKES), channel.alive,
                      channel.package_of)

    def tearDown(self):
        channel.HANDSHAKE, channel.TWIN_HANDSHAKES[:], channel.alive, channel.package_of = (
            self.saved[0], self.saved[1], self.saved[2], self.saved[3])
        shutil.rmtree(self.dir, ignore_errors=True)

    def handshake(self, name, pid):
        path = os.path.join(self.dir, name)
        with open(path, "w") as handle:
            json.dump({"pid": pid, "port": 1}, handle)
        return path

    def test_default_is_unchanged(self):
        self.assertEqual(channel.resolve_instance(None), (channel.HANDSHAKE, None))
        self.assertEqual(channel.resolve_instance(""), (channel.HANDSHAKE, None))

    def test_twin_picks_the_live_twin_package(self):
        stale = self.handshake("a.json", 111)
        live = self.handshake("b.json", 222)
        channel.TWIN_HANDSHAKES[:] = [stale, live]
        channel.alive = lambda pid: int(pid) == 222
        channel.package_of = lambda pid: "/x/out/package/Fable Return to Albion P2"
        self.assertEqual(channel.resolve_instance("twin"), (live, None))
        self.assertEqual(channel.resolve_instance(2), (live, None))

    def test_twin_with_none_live_names_the_stale_file(self):
        stale = self.handshake("a.json", 111)
        channel.TWIN_HANDSHAKES[:] = [os.path.join(self.dir, "missing.json"), stale]
        channel.alive = lambda pid: False
        self.assertEqual(channel.resolve_instance("twin"), (stale, None))

    def test_main_refuses_a_twin_pid(self):
        channel.HANDSHAKE = self.handshake("main.json", 333)
        channel.alive = lambda pid: True
        channel.package_of = lambda pid: "/x/out/package/Fable Return to Albion P2"
        path, error = channel.resolve_instance("main")
        self.assertIsNone(path)
        self.assertIn("twin package", error)
        channel.package_of = lambda pid: "/x/out/package/Fable Return to Albion"
        self.assertEqual(channel.resolve_instance("1"), (channel.HANDSHAKE, None))

    def test_unknown_instance(self):
        self.assertIsNone(channel.resolve_instance("three")[0])

    def test_every_tool_takes_instance_and_the_call_selects_it(self):
        self.assertTrue(all("instance" in t["inputSchema"]["properties"] for t in registry.TOOLS))
        live = self.handshake("t.json", 444)
        channel.TWIN_HANDSHAKES[:] = [live]
        channel.alive = lambda pid: True
        channel.package_of = lambda pid: None
        seen = {}

        @registry.tool("refii_test_probe_instance", "test only")
        def probe(args):
            seen["path"] = channel.handshake_path()
            seen["args"] = args
            return {"ok": True}

        try:
            reply = registry.call("refii_test_probe_instance", {"instance": "twin", "x": 1})
            self.assertEqual(seen, {"path": live, "args": {"x": 1}})
            self.assertEqual(reply["instance"]["handshake"], live)
            registry.call("refii_test_probe_instance", {})
            self.assertEqual(seen["path"], channel.HANDSHAKE)
        finally:
            registry.TOOLS[:] = [t for t in registry.TOOLS if t["name"] != "refii_test_probe_instance"]
            registry.HANDLERS.pop("refii_test_probe_instance", None)


class PollTests(unittest.TestCase):
    def test_passes_on_a_later_round(self):
        replies = iter([{"ok": True, "screen": 31}, {"ok": True, "screen": 0}])
        now = [0.0]
        result = poll_checks([{"op": "state", "path": "screen", "equals": 0}],
                             lambda payload, timeout: next(replies), 5, 0.5,
                             clock=lambda: now[0], sleep=lambda s: now.__setitem__(0, now[0] + s))
        self.assertTrue(result["passed"])
        self.assertEqual(result["rounds"], 2)

    def test_times_out_with_the_last_values(self):
        now = [0.0]
        result = poll_checks([{"op": "state", "path": "screen", "equals": 0}],
                             lambda payload, timeout: {"ok": True, "screen": 31}, 2, 0.5,
                             clock=lambda: now[0], sleep=lambda s: now.__setitem__(0, now[0] + s))
        self.assertFalse(result["ok"])
        self.assertTrue(result["timedOut"])
        self.assertEqual(result["checks"][0]["value"], 31)



class PerTitleChainTests(unittest.TestCase):
    def test_a_chain_takes_the_running_builds_base(self):
        from refii_mcp import chainfile
        self.assertEqual(chainfile.get("game-root", "Fable2", "tu")[0], 0x83496AB8)
        self.assertEqual(chainfile.get("game-root", "Fable2", "disc")[0], 0x83496920)
        self.assertEqual(chainfile.get("game-root", "Fable3", "tu")[0], 0x83597034)
        self.assertEqual(chainfile.get("game-root", "Fable3", "disc")[0], 0x83556540)

    def test_a_chain_not_known_on_a_title_is_refused(self):
        from refii_mcp import chainfile
        self.assertIsInstance(chainfile.get("game-p", "Fable3", "tu"), str)
        self.assertIsInstance(chainfile.get("game-root", "Fable2", None), str)

    def test_symbol_tables_are_per_title_and_build(self):
        from refii_mcp import symbols
        self.assertTrue(symbols.paths("Fable2", "tu")[0].endswith("guest_symbols.tsv"))
        self.assertIn(os.path.join("Fable3", "disc"), symbols.paths("Fable3", "disc")[0])
        self.assertNotEqual(symbols.paths("Fable2", "disc")[0], symbols.paths("Fable2", "tu")[0])


if __name__ == "__main__":
    unittest.main()
