namespace Refii.Tests;

using System;
using System.Linq;
using System.Text.RegularExpressions;
using GdUnit4;
using static GdUnit4.Assertions;
using Refii.Save;
using Refii.Titles.Fable2;
using Refii.Titles.Fable3;

/// <summary>
/// FABLE 3'S SAVE HOLDS THE GAME'S OWN SCRIPT STATE ONLY (<see cref="Fable3SaveCompatLua"/>): the sidecar text is
/// Fable 2's, the outermost save chain is Fable 3's, and every chunk runs on Havok Script's <c>pairs</c>.
/// Behaviour (a save, a load in the next world init, a stock load, an old save): scratch harness
/// ahead/f3save2/harness/t_save.lua.
/// </summary>
[TestSuite]
public class Fable3SaveCompatLuaTests
{
	private static readonly Regex PairsLoop = new(@"\bfor\s+([A-Za-z_]\w*(?:\s*,\s*[A-Za-z_]\w*)*)\s+in\s+pairs\s*\(", RegexOptions.Compiled);
	private static readonly Regex LuaComment = new(@"--\[(=*)\[.*?\]\1\]|--[^\n]*", RegexOptions.Compiled | RegexOptions.Singleline);

	[TestCase]
	public void BothTitlesRunOneSidecar()
	{
		AssertThat(Engine_SaveCompatLua.Prologue.Contains(Engine_SaveSidecarLua.Functions, StringComparison.Ordinal)).IsTrue();
		AssertThat(Fable3SaveCompatLua.Prologue.Contains(Engine_SaveSidecarLua.Functions, StringComparison.Ordinal)).IsTrue();
		// Fable 3's string.format takes no %q (TU3 luaopen_string's format pattern "[cdEefgGiouxXsc]").
		AssertThat(Engine_SaveSidecarLua.Functions.Contains("%q", StringComparison.Ordinal)).IsFalse();
		AssertThat(Fable3SaveCompatLua.TailSource.Contains("%q", StringComparison.Ordinal)).IsFalse();
	}

	/// <summary>Fable 3's <c>pairs</c> is kpairs: a loop with other than two variables runs zero times.</summary>
	[TestCase]
	public void EveryPairsLoopHasTwoVariables()
	{
		foreach ((string name, string text) in new[]
		{
			("sidecar", Engine_SaveSidecarLua.Functions),
			("prologue", Fable3SaveCompatLua.Prologue),
			("tail", Fable3SaveCompatLua.TailSource),
			("core", Fable3CoreLua.Source),
		})
		{
			foreach (Match m in PairsLoop.Matches(LuaComment.Replace(text, string.Empty)))
			{
				AssertThat(m.Groups[1].Value.Split(',').Length).OverrideFailureMessage($"{name}: {m.Value}").IsEqual(2);
			}
		}
	}

	/// <summary>
	/// An entry is this save's when its tables, threads and pairs agree with the load's: Fable 3's persist rebuilds a
	/// <c>__persist</c> userdata once per reference, so the userdata count is never compared. The stored shape stays
	/// four numbers. Behaviour (a load whose userdata count alone differs restores a bound key): scratch harness
	/// ahead/f3fix1/lua/t_shape.lua.
	/// </summary>
	[TestCase]
	public void TheShapeMatchIgnoresTheUserdataCount()
	{
		string text = Engine_SaveSidecarLua.Functions;
		AssertThat(text.Contains("string.format(\"%d/%d/%d/%d\", tables, threads, userdata, pairs_)", StringComparison.Ordinal)).IsTrue();
		AssertThat(text.Contains("local t, h, _, p = string.match(shape, \"^(%d+)/(%d+)/(%d+)/(%d+)$\")", StringComparison.Ordinal)).IsTrue();
		AssertThat(text.Contains("return t .. \"/\" .. h .. \"/\" .. p", StringComparison.Ordinal)).IsTrue();
		AssertThat(text.Contains("type(e) == \"table\" and S.SameShape(e.shape, shape)", StringComparison.Ordinal)).IsTrue();
		AssertThat(text.Contains("not S.SameShape(old.shape, shape)", StringComparison.Ordinal)).IsTrue();
		AssertThat(Regex.IsMatch(LuaComment.Replace(text, string.Empty), @"\.shape\s*[~=]=")).IsFalse();
	}

	[TestCase]
	public void TheSaveChunksCompile()
	{
		foreach ((string name, string text) in new[]
		{
			("@refii/core_init.lua", Fable3SaveCompatLua.Prologue + "\n" + Fable3CoreLua.Source),
			("@refii/core_tail.lua", Fable3SaveCompatLua.TailSource),
		})
		{
			byte[]? bytes = CoopLuaSaveSafeTests.Compile(text, name, out string why);
			if (bytes == null && why.Length == 0)
			{
				return;  // no game compiler beside the test host (a packaged run)
			}

			AssertThat(bytes != null).OverrideFailureMessage($"{name} does not compile: {why}").IsTrue();
		}
	}

	/// <summary>
	/// The outermost GetSaveTable leaves the game's four keys: every other goes to the sidecar, and when the
	/// sidecar fails, out of the save. The shipped functions stand while the save is written, ours come back
	/// after it (the WriteSave hook's Saved), and after a load ours go back into the tables the save copied.
	/// </summary>
	[TestCase]
	public void TheSaveTableIsTheGamesOwn()
	{
		string tail = Fable3SaveCompatLua.TailSource;
		AssertThat(tail.Contains("local ok, moved, kept = pcall(SC.Write, t, log)", StringComparison.Ordinal)).IsTrue();
		AssertThat(tail.Contains("if type(k) ~= \"string\" or not SC.ShippedKeys[k] then", StringComparison.Ordinal)).IsTrue();
		AssertThat(tail.Contains("function SC.Saved()", StringComparison.Ordinal)).IsTrue();
		AssertThat(tail.Contains("local placed, back = pcall(PutBack, loaded_table)", StringComparison.Ordinal)).IsTrue();
		AssertThat(tail.Contains("string.sub(info.source, 1, 7) == \"=refii/\"", StringComparison.Ordinal)).IsTrue();
		AssertThat(Fable3CoreLua.Source.Contains("function Refii.on_save(name, take, give)", StringComparison.Ordinal)).IsTrue();
		AssertThat(Fable3SaveCompatLua.TailKey).IsEqual(Engine_SaveCompatLua.TailKey);
	}
}
