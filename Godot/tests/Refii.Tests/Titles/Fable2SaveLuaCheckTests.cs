namespace Refii.Tests;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using GdUnit4;
using static GdUnit4.Assertions;
using Refii.Save;
using Refii.Tests.Save;
using Refii.Titles.Fable2;
using Value = Refii.Titles.Fable2.Engine_SaveLuaStream.Value;

/// <summary>
/// A SAVE HOLDS NOTHING OF OURS (issue #120). The Lua section of a save is read (Engine_SaveLuaStream); a
/// frame, key, value or root key of ours is found (Engine_SaveLuaCheck). Nothing converts a save: an
/// earlier build's is read by the game as it is, and our load answers its names in memory. The
/// streams here are built to the format the disc executable reads (pluto_unpersist 0x82BF59A0): the
/// shape of issue #120's job-sign thread and of a CombatRegister wrapper, never a player's save. Real
/// saves are checked only when named (REFII_SAVE_LUA_DIRTY / REFII_SAVE_LUA_CLEAN, ';'-separated).
/// </summary>
[TestSuite]
public class Fable2SaveLuaCheckTests
{
	/// <summary>Writes a Pluto stream object by object, references numbered in order as the game does.</summary>
	private sealed class Pluto
	{
		private readonly MemoryStream _m = new();
		private int _counter;

		public byte[] Bytes => _m.ToArray();

		public void Word(int value)
		{
			_m.WriteByte((byte)(value >> 24));
			_m.WriteByte((byte)(value >> 16));
			_m.WriteByte((byte)(value >> 8));
			_m.WriteByte((byte)value);
		}

		public int Object(int type)
		{
			Word(1);
			Word(++_counter);
			Word(type);
			return _counter;
		}

		public void Nil()
		{
			Word(0);
			Word(0);
		}

		public void Back(int reference)
		{
			Word(0);
			Word(reference);
		}

		public int String(string text)
		{
			int r = Object(Engine_SaveLuaStream.TString);
			byte[] b = Encoding.Latin1.GetBytes(text);
			Word(b.Length);
			_m.Write(b);
			return r;
		}

		public int Permanent(string name)
		{
			int r = Object(Engine_SaveLuaStream.TPermanent);
			Object(Engine_SaveLuaStream.TLight);
			Word((int)Engine_SaveLuaStream.Fnv(name));
			return r;
		}

		public int PermanentByString(string name)
		{
			int r = Object(Engine_SaveLuaStream.TPermanent);
			String(name);
			return r;
		}

		public int Table()
		{
			int r = Object(Engine_SaveLuaStream.TTable);
			Word(0);
			Nil();  // no metatable
			return r;
		}

		public int Boolean(bool value)
		{
			int r = Object(Engine_SaveLuaStream.TBoolean);
			Word(value ? 1 : 0);
			return r;
		}

		public int Thread(int stack)
		{
			int r = Object(Engine_SaveLuaStream.TThread);
			Word(stack);
			return r;
		}

		public void ThreadEnd(params (int Base, int Func, int Top, int Results, int SavedPc)[] calls)
		{
			Word(calls.Length);
			foreach (var c in calls)
			{
				Word(c.Base);
				Word(c.Func);
				Word(c.Top);
				Word(c.Results);
				Word(c.SavedPc);
			}

			Word(calls.Length - 1);  // the current call info
			Word(0);                 // savedpc
			_m.WriteByte(1);         // status: suspended
			Word(1);                 // base
			Word(calls[^1].Top);     // top
			Word(0);                 // errfunc
			Nil();                   // no open upvalues
		}
	}

	/// <summary>
	/// Issue #120's shape: QuestSave.job is a QJ00x sign's thread parked as an earlier build left it —
	/// ci1 the old Call1 (after = JobLeave in its register 0, its copy in register 3, saved pc 5), ci2 the
	/// shipped CustomUpdate, ci3 coroutine.yield — and AISave.CombatReg holds our UpdateFormations.
	/// </summary>
	private static byte[] DirtyStream()
	{
		var p = new Pluto();
		p.Table();                                   // the save table
		p.String("QuestSave");
		p.Table();
		p.String("custom_update");
		p.Thread(12);
		p.Nil();                                     // stk0
		p.Permanent("Refii.Call1");                  // stk1: ci1's function
		p.Nil();                                     // stk2, stk3: the varargs moved up
		p.Nil();
		int jobLeave = p.Permanent("Refii.JobLeave");  // stk4 = R0 (after)
		p.Nil();                                     // stk5 = R1 (state)
		p.Permanent("Lua_LQM_QJ003_JobBartenderFuncs.QJ003_JobBartenderSign.CustomUpdate");  // stk6 = R2 (fn)
		p.Back(jobLeave);                            // stk7 = R3 (the copy of after)
		p.Permanent("Lua_LQM_QJ003_JobBartenderFuncs.QJ003_JobBartenderSign.CustomUpdate");  // stk8: ci2's function
		p.Table();                                   // stk9: self
		p.Nil();
		p.PermanentByString("Lua_coroutine.yield");  // stk10: ci3's function
		p.Nil();                                     // stk11
		p.ThreadEnd((1, 0, 12, 1, 0), (4, 1, 8, -1, 5), (9, 8, 12, -1, 123), (11, 10, 12, 0, 0));
		p.Nil();                                     // end of QuestSave
		p.String("AISave");
		p.Table();
		p.String("CombatReg");
		p.Table();
		p.String("UpdateFormations");
		p.Permanent("Refii.CombatRegister.UpdateFormations");
		p.String("RefiiShippedUpdateFormations");
		p.Permanent("Lua_F2S.CombatRegister.UpdateFormations");
		p.Nil();                                     // end of CombatReg
		p.Nil();                                     // end of AISave
		p.String("RefiiCoop");                       // our root key: ours to hold
		p.Table();
		p.String("Leave");
		p.Permanent("Refii.ScopeLeave");
		p.Nil();
		p.Nil();                                     // end of the save table
		return p.Bytes;
	}

	private static byte[] StockStream()
	{
		var p = new Pluto();
		p.Table();
		p.String("QuestSave");
		p.Table();
		p.String("thread");
		p.Thread(4);
		p.Nil();
		p.Permanent("Lua_LQM_QO190_HobbeSquattersFuncs.QO190_HobbeSquatters.Update");
		p.Table();
		p.Nil();
		p.PermanentByString("Lua_coroutine.yield");
		p.ThreadEnd((1, 0, 4, 1, 0), (2, 1, 3, -1, 59), (3, 3, 4, 0, 0));
		p.Nil();
		p.String("CameraSave");
		p.Boolean(true);
		p.Nil();
		return p.Bytes;
	}

	private static Engine_SaveLuaCheck.Names Names() => Engine_SaveLuaCheck.NamesFrom(CoopHeroLua.LuaText);

	private static SaveStream SaveWith(byte[] pluto)
	{
		var lua = new SaveStream();
		lua.Documents.Add(new SaveNode("LuaManagerData"));
		var save = new SaveStream();
		save.Documents.Add(new SaveNode("Header"));
		save.Tail = new byte[] { 0x00, 0x00, 0x00, 0x1f, 0x12, 0x34 }.Concat(lua.Serialize()).Concat(pluto).ToArray();
		return save;
	}

	[TestCase]
	public void TheJobSignFrameOfIssue120IsFlagged()
	{
		Engine_SaveLuaCheck.Report report = Engine_SaveLuaCheck.Check(Engine_SaveLuaStream.Parse(DirtyStream()), Names());
		Engine_SaveLuaCheck.Finding[] hard = report.Findings.Where(f => f.Kind == Engine_SaveLuaCheck.Severity.Hard).ToArray();
		AssertThat(hard.Length).IsEqual(1);
		AssertThat(hard[0].What).IsEqual("frame");
		AssertThat(hard[0].Name).IsEqual("Refii.Call1");
		// Values of ours: the CombatRegister slot and the old frame's registers (JobLeave twice).
		Engine_SaveLuaCheck.Finding[] soft = report.Findings.Where(f => f.Kind == Engine_SaveLuaCheck.Severity.Soft).ToArray();
		AssertThat(soft.Count(f => f.Name == "Refii.CombatRegister.UpdateFormations")).IsEqual(1);
		AssertThat(soft.Count(f => f.Name == "Refii.JobLeave")).IsEqual(2);
		// Our root key is itself a breach of the contract (a stock game ignores it, the contract does not).
		AssertThat(report.Findings.Single(f => f.Kind == Engine_SaveLuaCheck.Severity.RootKey).Name).IsEqual("RefiiCoop");
		AssertThat(report.StockLoads).IsFalse();
		AssertThat(report.Clean).IsFalse();
	}

	[TestCase]
	public void AStockSaveIsClean()
	{
		Engine_SaveLuaCheck.Report report = Engine_SaveLuaCheck.Check(Engine_SaveLuaStream.Parse(StockStream()), Names());
		AssertThat(report.Findings.Count).IsEqual(0);
		AssertThat(report.Clean).IsTrue();
		AssertThat(Engine_SaveLuaCheck.CheckSave(SaveWith(StockStream()), Names())!.Clean).IsTrue();
	}

	/// <summary>
	/// A SAVE IS THE GAME'S OWN, NOT POLICED: the Lua our core runs at a save writes only the sidecar (no
	/// list of the game's names beside it) and prints no verdict about the save; at most one info line
	/// when keys of ours moved beside it.
	/// </summary>
	[TestCase]
	public void ASaveWritesOnlyTheSidecarAndPrintsNoVerdict()
	{
		string lua = Engine_SaveCompatLua.Prologue + "\n" + Engine_SaveCompatLua.TailSource + "\n" + CoopHeroLua.LuaText;
		foreach (string gone in new[] { "refii.lua.stock", "STOCK-INCOMPATIBLE", "WriteStock", "holds nothing of ours" })
		{
			AssertThat(lua.Contains(gone, StringComparison.Ordinal)).OverrideFailureMessage(gone).IsFalse();
		}

		foreach (System.Text.RegularExpressions.Match put in System.Text.RegularExpressions.Regex.Matches(lua, @"_lua_state_put\(([^,]+),"))
		{
			AssertThat(put.Groups[1].Value.Trim()).IsEqual("S.BlobKey");
		}
	}

	/// <summary>
	/// A WRAPPER IS SAVED AS THE SHIPPED FUNCTION WHEREVER IT IS HELD AS A VALUE: every function of ours with
	/// a shipped name takes it at a save, not only those the save-time walk reaches (a stripped shipped
	/// closure's upvalues are hidden from it: TU1 aux_upvalue 0x82BCCDD0); a wrapper over a wrapper answers
	/// the shipped function below both; one installed without naming what it replaces takes the shipped name
	/// of the place it stands at. Behaviour: scratch harness int7/ckpt4/harness/t_wrapval.lua.
	/// </summary>
	[TestCase]
	public void AWrapperIsSavedAsTheShippedFunctionReachedOrNot()
	{
		string tail = Engine_SaveCompatLua.TailSource;
		AssertThat(tail.Contains("for value in pairs(SC.ours) do", StringComparison.Ordinal)).IsTrue();
		AssertThat(tail.Contains("ipairs(order)", StringComparison.Ordinal)).IsFalse();
		AssertThat(tail.Contains("SC.key_of[v] = k", StringComparison.Ordinal)).IsTrue();
		string first = Engine_SaveCompatLua.Prologue;
		AssertThat(first.Contains("while shipped ~= nil and S.ours[shipped] ~= nil do", StringComparison.Ordinal)).IsTrue();
		AssertThat(first.Contains("S.key_of[value] or", StringComparison.Ordinal)).IsTrue();
	}

	/// <summary>
	/// AN EARLIER BUILD'S SAVE IS ANSWERED IN MEMORY, never converted on disk: every name a build of ours
	/// wrote into a save answers on our load (the frozen trampolines keep their names, an unknown name of
	/// ours is the stub, a B37 path name is aliased), the threads it parked under the trampolines are
	/// started again from the game's own CustomUpdate after the game loaded them, and its root keys go
	/// beside the save.
	/// </summary>
	[TestCase]
	public void AnEarlierBuildsSaveIsAnsweredInMemory()
	{
		string core = CoopHeroLua.LuaText;
		AssertThat(core.Contains("C.Call1 = C.Permanent(function(after, state, fn, ...) return after(state, fn(...)) end, \"Call1\")", StringComparison.Ordinal)).IsTrue();
		AssertThat(core.Contains("\"Wait1\")", StringComparison.Ordinal)).IsTrue();
		AssertThat(core.Contains("C.RestartOldFrames(t)", StringComparison.Ordinal)).IsTrue();
		AssertThat(Engine_SaveCompatLua.Source.Contains("setmetatable(PlutoPermanentsLoadTable, { __index = function(_, key)", StringComparison.Ordinal)
			|| Engine_SaveCompatLua.Prologue.Contains("setmetatable(PlutoPermanentsLoadTable, { __index = function(_, key)", StringComparison.Ordinal)
			|| Engine_SaveCompatLua.TailSource.Contains("setmetatable(PlutoPermanentsLoadTable, { __index = function(_, key)", StringComparison.Ordinal)).IsTrue();
		AssertThat(Engine_SaveCompatLua.TailSource.Contains("rawset(PlutoPermanentsLoadTable, hash, v)", StringComparison.Ordinal)).IsTrue();
	}

	[TestCase]
	public void AKeyOfOursIsAStockGamesStopAndIsFlagged()
	{
		var p = new Pluto();
		p.Table();
		p.String("QuestSave");
		p.Table();
		p.Permanent("Refii.JobLeave");  // a key a stock game reads as nil: the table ends there
		p.Boolean(true);
		p.Nil();
		p.Nil();
		Engine_SaveLuaCheck.Report report = Engine_SaveLuaCheck.Check(Engine_SaveLuaStream.Parse(p.Bytes), Names());
		AssertThat(report.Findings.Single().What).IsEqual("table key");
		AssertThat(report.StockLoads).IsFalse();
	}

	[TestCase]
	public void TheSectionIsFoundInASave()
	{
		SaveStream save = SaveWith(DirtyStream());
		int offset = Engine_SaveLuaStream.FindIn(save);
		AssertThat(offset).IsEqual(save.Tail.Length - DirtyStream().Length);
		AssertThat(Engine_SaveLuaCheck.CheckSave(save, Names())!.Clean).IsFalse();
		// Through the guest's chunked zlib and back.
		SaveStream read = SaveStream.Parse(SaveStream.Inflate(SaveStreamFixture.Deflate(save.Serialize())));
		AssertThat(Engine_SaveLuaCheck.CheckSave(read, Names())!.Hard).IsEqual(1);
	}

	[TestCase]
	public void OurNamesAndTheirShippedNames()
	{
		Engine_SaveLuaCheck.Names names = Names();
		AssertThat(names.Ours.ContainsKey(Engine_SaveLuaCheck.Call1Hash)).IsTrue();
		AssertThat(names.Ours.ContainsKey(Engine_SaveLuaCheck.Wait1Hash)).IsTrue();
		AssertThat(names.Shipped[Engine_SaveLuaStream.Fnv("Refii.CombatRegister.UpdateFormations")])
			.IsEqual("Lua_F2S.CombatRegister.UpdateFormations");
		AssertThat(names.Shipped[Engine_SaveLuaStream.Fnv("Refii.OnActionUseTakeItems.Update")])
			.IsEqual("Lua_F2S.OnActionUseTakeItems.Update");
		AssertThat(names.Shipped[Engine_SaveLuaStream.Fnv("Refii.GetPlayerHero")]).IsEqual("Lua_F2S.GetPlayerHero");
		// The helpers' wrappers by their literal arguments (an earlier build's save held this one in a table).
		AssertThat(names.Ours[0xb115b0bfu]).IsEqual("Refii.Face.ReactionHelpers.PerformReactionNoWait");
		AssertThat(names.Shipped[0xb115b0bfu]).IsEqual("Lua_F2S.ReactionHelpers.PerformReactionNoWait");
		// Our own helpers and namespaces are never given a shipped name.
		AssertThat(names.Shipped.ContainsKey(Engine_SaveLuaStream.Fnv("Refii.JobLeave"))).IsFalse();
		AssertThat(names.Shipped.ContainsKey(Engine_SaveLuaStream.Fnv("Refii.Api.show_to_player"))).IsFalse();
		// A mod's wrapper of a shipped method (souls_combat's ai.lua) is "RefiiPatch.<path>" over "Lua_F2S.<path>".
		Engine_SaveLuaCheck.Names withMod = Engine_SaveLuaCheck.NamesFrom(CoopHeroLua.LuaText,
			new[] { "CombatInfo.Update = function(self, ...)\n\treturn nil\nend\n" });
		AssertThat(withMod.Shipped[Engine_SaveLuaStream.Fnv("RefiiPatch.CombatInfo.Update")]).IsEqual("Lua_F2S.CombatInfo.Update");
	}

	[TestCase]
	public void TheBundledModsShippedWrappersAreNamed()
	{
		string? root = RepoRoot();
		if (root == null)
		{
			return;
		}

		Engine_SaveLuaCheck.Names names = Engine_SaveLuaCheck.RunningNames(Path.Combine(root, "Fable2", "mods-src"));
		foreach (string path in new[] { "CombatInfo.Update", "CombatWheel.Create", "CombatWheel.UpdateActiveAttacker" })
		{
			AssertThat(names.Shipped.GetValueOrDefault(Engine_SaveLuaStream.Fnv("RefiiPatch." + path))).IsEqual("Lua_F2S." + path);
		}
	}

	/// <summary>
	/// Real saves, when named: REFII_SAVE_LUA_DIRTY ones (an earlier build's: issue #120's, live Hero002,
	/// backup Hero004) a stock game cannot load; REFII_SAVE_LUA_CLEAN ones (a stock game's own, or one this
	/// build wrote) hold nothing of ours. Nothing is written.
	/// </summary>
	[TestCase]
	public void RealSavesWhenGiven()
	{
		foreach ((string variable, bool dirty) in new[] { ("REFII_SAVE_LUA_DIRTY", true), ("REFII_SAVE_LUA_CLEAN", false) })
		{
			string? list = Environment.GetEnvironmentVariable(variable);
			if (string.IsNullOrEmpty(list))
			{
				continue;
			}

			string? root = RepoRoot();
			Engine_SaveLuaCheck.Names names = root != null
				? Engine_SaveLuaCheck.RunningNames(Path.Combine(root, "Fable2", "mods-src"))
				: Names();
			foreach (string file in list.Split(';', StringSplitOptions.RemoveEmptyEntries))
			{
				SaveStream save = SaveStream.ReadFile(file);
				Engine_SaveLuaStream? section = Engine_SaveLuaCheck.Section(save, out _);
				AssertThat(section != null).OverrideFailureMessage(file + ": no Lua section").IsTrue();
				Engine_SaveLuaCheck.Report report = Engine_SaveLuaCheck.Check(section!, names);
				Console.WriteLine($"{file}: {report.Summary()}");
				foreach (Engine_SaveLuaCheck.Finding f in report.Findings.Take(12))
				{
					Console.WriteLine($"   {f.Kind} {f.What} {f.Name} at {f.Where}");
				}

				if (dirty)
				{
					AssertThat(report.StockLoads).OverrideFailureMessage(file + ": not flagged").IsFalse();
				}
				else
				{
					AssertThat(report.Clean).OverrideFailureMessage(file + ": holds something of ours").IsTrue();
				}
			}
		}
	}

	private static string? RepoRoot()
	{
		string? at = AppContext.BaseDirectory;
		for (int i = 0; i < 12 && at != null; i++)
		{
			if (File.Exists(Path.Combine(at, "Godot", "src", "Titles", "Fable2", "host", "CoopHeroLua.cs")))
			{
				return at;
			}

			at = Path.GetDirectoryName(at);
		}

		return null;
	}
}
