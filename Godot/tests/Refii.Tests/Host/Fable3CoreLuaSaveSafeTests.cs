namespace Refii.Tests;

using System;
using System.Collections.Generic;
using System.Linq;
using GdUnit4;
using static GdUnit4.Assertions;
using Refii.Titles.Fable3;

/// <summary>
/// FABLE 3'S CORE CHUNK CALLS THE GAME'S OWN CODE AS A TAIL CALL, held at the bytecode the game runs
/// (compiled with the game's compiler, as <see cref="CoopLuaSaveSafeTests"/> does Fable 2's). A wrapper's
/// frame left under a shipped function that yields — a camera script, a quest or action-use thread —
/// is a frame of ours inside a suspended coroutine the save writes. So every call to a local or upvalue
/// named fn or shipped* is a TAILCALL, except the listed sites that never yield.
/// </summary>
[TestSuite]
public class Fable3CoreLuaSaveSafeTests
{
	/// <summary>
	/// Calls that are not tail calls and are allowed, each by a snippet of its source line and why. Every
	/// entry must still match a call (a stale entry fails the test).
	/// </summary>
	private static readonly (string Anchor, string Why)[] NeverYields =
	{
		("local save = shipped(...)", "CameraManager.GetSaveTable: builds a table (cameramanager.lua 208-213), no call"),
		("local r1, r2, r3 = shipped(self, ...)", "RangedCombatCamera:UpdateCurrentDirection: the camera update; rangedcombatcamera.lua has no yield"),
		("local r1, r2, r3 = shipped(self, player, ...)", "CameraManager:OnLevelLoad (409-417): cameramanager.lua's one yield is IsEntityVisibleOnAnyScreen (458), not reached"),
		("local x, y, z = fn(N(e))", "Refii._queries' XYZ: fn is Refii.position / facing / velocity, natives"),
		("return Leave(key, before, fn(...))", "Refii._run_as_player_frames: the body a save written before the acting records holds a parked frame of, kept byte for byte and never called (TheOldRunAsPlayerBodyIsKeptForOldSaves); Refii.run_as_player itself tail-calls fn"),
	};

	/// <summary>
	/// The old Refii.run_as_player, as builds before the acting records shipped it. A save those builds wrote
	/// may hold a coroutine parked in it, written by its name "Lua_F2S.Refii.run_as_player" at a pc of THIS
	/// code; the load answers that name with <c>Refii._run_as_player_frames</c> (Fable3SaveCompatLua BeforeLoad),
	/// so its code must be this code, instruction for instruction.
	/// </summary>
	private const string OldRunAsPlayer = """
		local function ActingKey() end
		local function WrapHeroes() end
		local function Leave() end
		function Refii.run_as_player(p, fn, ...)
			if type(fn) ~= "function" then return nil end
			if (p ~= 1 and p ~= 2) or Refii.player_hero(p) == nil or not WrapHeroes() then return fn(...) end
			local key = ActingKey()
			local before = Refii._acting[key]
			Refii._acting[key] = p
			if key ~= Refii._acting then
				Refii._wrap_acting_save()
				return Leave(key, before, fn(...))
			end
			local ok, a, b, c, d, e, f, g, h = pcall(fn, ...)
			Refii._acting[key] = before
			if not ok then error(a, 0) end
			return a, b, c, d, e, f, g, h
		end
		""";

	[TestCase]
	public void TheOldRunAsPlayerBodyIsKeptForOldSaves()
	{
		const string name = "@refii/core_init.lua";
		string text = Fable3CoreLua.Source;
		AssertThat(text.Contains("t.RefiiActing = { Version = 2, Threads = threads }", StringComparison.Ordinal)).IsTrue();
		AssertThat(text.Contains("(saved.Version == 1 or saved.Version == 2)", StringComparison.Ordinal)).IsTrue();
		AssertThat(Fable3SaveCompatLua.TailSource.Contains("FNVHash(\"Lua_F2S.Refii.run_as_player\"), Refii._run_as_player_frames", StringComparison.Ordinal)).IsTrue();
		byte[]? bytes = CoopLuaSaveSafeTests.Compile(text, name, out string why);
		byte[]? old = CoopLuaSaveSafeTests.Compile(OldRunAsPlayer, "@old", out string oldWhy);
		if ((bytes == null && why.Length == 0) || (old == null && oldWhy.Length == 0))
		{
			return;  // no game compiler beside the test host (a packaged run)
		}

		AssertThat(bytes != null && old != null).OverrideFailureMessage($"does not compile: {why} {oldWhy}").IsTrue();
		string[] lines = text.Split('\n');
		int LineOf(string needle) => Array.FindIndex(lines, l => l.Contains(needle, StringComparison.Ordinal)) + 1;
		LuaProto? kept = LuaChunk.ProtoAtLine(LuaChunk.Parse(bytes!), LineOf("function Refii._run_as_player_frames(p, fn, ...)"));
		LuaProto? was = LuaChunk.ProtoAtLine(LuaChunk.Parse(old!), 4);
		AssertThat(kept != null && was != null).OverrideFailureMessage("a body was not found").IsTrue();
		AssertThat(kept!.Code).IsEqual(was!.Code);
		AssertThat(kept.Constants.Select(c => c?.ToString() ?? "nil").ToArray()).IsEqual(was.Constants.Select(c => c?.ToString() ?? "nil").ToArray());
		AssertThat(kept.Nups).IsEqual(3);
		if (kept.Upvalues.Length == 3)
		{
			AssertThat(kept.Upvalues).IsEqual(new[] { "WrapHeroes", "ActingKey", "Leave" });
		}
	}

	[TestCase]
	public void TheCoreChunkCallsTheGamesOwnCodeAsATailCall()
	{
		const string name = "@refii/core_init.lua";
		string text = Fable3CoreLua.Source;
		byte[]? bytes = CoopLuaSaveSafeTests.Compile(text, name, out string why);
		if (bytes == null && why.Length == 0)
		{
			return;  // no game compiler beside the test host (a packaged run)
		}

		AssertThat(bytes != null).OverrideFailureMessage($"{name} does not compile: {why}").IsTrue();
		string[] lines = text.Split('\n');
		var violations = new List<string>();
		var used = new HashSet<string>(StringComparer.Ordinal);
		foreach (LuaProto proto in LuaChunk.All(LuaChunk.Parse(bytes!)))
		{
			foreach (LuaCall call in LuaChunk.Calls(proto))
			{
				if (call.Callee == "coroutine.yield")
				{
					violations.Add($"yields: {name}:{call.Line}");
					continue;
				}

				if (call.Tail || !(call.Callee == "fn" || call.Callee.StartsWith("shipped", StringComparison.Ordinal)))
				{
					continue;
				}

				string line = call.Line > 0 && call.Line <= lines.Length ? lines[call.Line - 1].Trim() : "?";
				(string Anchor, string Why) allowed = NeverYields.FirstOrDefault(a => line.Contains(a.Anchor, StringComparison.Ordinal));
				if (allowed.Anchor != null)
				{
					used.Add(allowed.Anchor);
					continue;
				}

				violations.Add($"not a tail call: {name}:{call.Line} {call.Callee}: {line}");
			}
		}

		AssertThat(violations.Count == 0).OverrideFailureMessage("not save-safe:\n" + string.Join("\n", violations)).IsTrue();
		string[] stale = NeverYields.Select(a => a.Anchor).Where(a => !used.Contains(a)).ToArray();
		AssertThat(stale.Length == 0).OverrideFailureMessage("stale allowlist entries:\n" + string.Join("\n", stale)).IsTrue();
	}
}
