namespace Refii.Tests;

using System;
using System.IO;
using System.Linq;
using GdUnit4;
using static GdUnit4.Assertions;
using Refii.Titles.Fable2;

/// <summary>
/// CO-OP GAPS B1, REWARDS AND PURSE (a player two who brought a hero). The quest card's gold and experience are
/// mirrored in full by the native grant (mod_events.cpp THE QUEST REWARD MIRROR) and a quest thread's own
/// Money.Modify / Experience.Modify by the core Lua; a knocked-out hero's orbs are theirs (coop_ui_hooks.cpp); the
/// joiner's own gold goes through the host and its gold / experience stats reach it (mod_events.cpp); its scars are
/// added on the joiner; and a job sign's worker is never a field of the saved sign.
/// </summary>
[TestSuite]
public class CoopQuestRewardTests
{
	private static string Lua => CoopHeroLua.LuaText;

	[TestCase]
	public void AQuestThreadsPayToPlayerOneIsPaidToHeroTwoOnceMore()
	{
		string lua = Lua;
		// The scope: every quest and entity thread runs inside QuestManager.Update, counted on the main thread and
		// registered again with the game (the scripts registered the shipped one before this chunk ran).
		string update = Between(lua, "QuestManager.Update = C.Permanent(function(...)", "end, \"QuestManager.Update\", shipped)");
		AssertThat(update).Contains("C.QuestDepth = C.QuestDepth + 1");
		AssertThat(update).Contains("local results = { pcall(shipped, ...) }");
		AssertThat(update).Contains("C.QuestDepth = C.QuestDepth - 1");
		AssertThat(lua).Contains("SetQuestUpdateFunction(QuestManager.Update)");

		// The rule: inside a quest's update, a positive amount, the world here, not a job sign's own thread (its pay
		// is the worker's), no acting player two, paid to player one, with a hero player two standing.
		string rule = Between(lua, "function C.QuestPayTwo(entity, amount)", "if Money ~= nil");
		foreach (string part in new[] { "C.QuestDepth <= 0", "amount <= 0", "not C.WorldHere()", "C.CoGet(coroutine.running(), \"job\")",
			"C.Acting() ~= nil", "entity ~= one", "local two = C.HeroTwo()", "two == nil or not two:IsAlive()" })
		{
			AssertThat(rule).OverrideFailureMessage("C.QuestPayTwo lacks " + part).Contains(part);
		}

		// Both writers: the mirror first (a native, never yields), then player one's own call by a tail call.
		AssertThat(Between(lua, "Money.Modify = C.Permanent(function(entity, amount, ...)", "end, \"Money.Modify\", shipped)"))
			.Contains("shipped(two, amount, ...) end return shipped(entity, amount, ...)");
		AssertThat(Between(lua, "Experience.Modify = C.Permanent(function(entity, pool, amount, ...)", "end, \"Experience.Modify\", shipped)"))
			.Contains("shipped(two, pool, amount, ...) end return shipped(entity, pool, amount, ...)");
	}

	[TestCase]
	public void TheMirrorWrappersCompileAndEndInATailCall()
	{
		string lua = Lua;
		byte[]? bytes = CoopLuaSaveSafeTests.Compile(lua, "@refii/core_init.lua", out string why);
		if (bytes == null && why.Length == 0)
		{
			return;  // no game compiler beside the test host (a packaged run)
		}

		AssertThat(bytes != null).OverrideFailureMessage("the core chunk does not compile: " + why).IsTrue();
		LuaProto main = LuaChunk.Parse(bytes!);
		foreach (string head in new[] { "Money.Modify = C.Permanent(function(entity, amount, ...)",
			"Experience.Modify = C.Permanent(function(entity, pool, amount, ...)" })
		{
			LuaProto? wrapper = LuaChunk.ProtoAtLine(main, LineOf(lua, head));
			AssertThat(wrapper != null).OverrideFailureMessage(head + " not found").IsTrue();
			LuaCall[] calls = LuaChunk.Calls(wrapper!).ToArray();
			LuaCall[] shipped = calls.Where(c => c.Callee == "shipped").ToArray();
			AssertThat(shipped.Length).OverrideFailureMessage(head).IsEqual(2);
			AssertThat(shipped[0].Tail).IsFalse();
			AssertThat(shipped[1].Tail).IsTrue();
			AssertThat(calls[^1].Callee).IsEqual("shipped");
		}
	}

	[TestCase]
	public void AJobSignsWorkerIsItsThreadsRecordNotAFieldOfTheSign()
	{
		string lua = Lua;
		AssertThat(lua.Contains("sign.RefiiWorker =", StringComparison.Ordinal)).IsFalse();
		AssertThat(lua.Contains("sign.RefiiWorker ~=", StringComparison.Ordinal)).IsFalse();
		string worker = Between(lua, "C.JobWorker = C.Permanent(function(sign)", "end, \"JobWorker\")");
		AssertThat(worker).Contains("local thread = type(sign.custom_update) == \"thread\" and sign.custom_update or nil");
		AssertThat(worker).Contains("C.CoSet(thread, \"worker\", theirs and not mine and partner or nil)");
		AssertThat(worker).Contains("Refii._job_worker(C.CoGet(thread, \"worker\") ~= nil and partner ~= nil and 2 or 1)");
		AssertThat(worker).Contains("return partner ~= nil and C.CoGet(thread, \"worker\") or hero");
		// An earlier build's key on a sign loaded from its save leaves it.
		AssertThat(worker).Contains("rawset(sign, \"RefiiWorker\", nil)");
	}

	[TestCase]
	public void AnOnlineHeroTwosScarIsAddedOnTheJoiner()
	{
		string scars = Between(Lua, "C.ReviveScars = C.Permanent(function(message, ...)", "end, \"ReviveScars\")");
		AssertThat(scars).Contains("local remote = C.RouteRemote ~= nil and C.RouteRemote(2)");
		AssertThat(scars).Contains("C.RouteOut(2, \"Morph.AddRandomScar\", { mode = \"c\" }, two)");
		// Couch: as before, on hero two here.
		AssertThat(scars).Contains("Morph.AddRandomScar(two)");
	}

	[TestCase]
	public void TheNativeSidesStateTheirRules()
	{
		if (Refii.Tests.Modding.GodotModScripts.RepoRoot() is not { } root)
		{
			return;
		}

		string events = Path.Combine(root, "Fable2", "src", "vfs", "src", "hooks", "mod_events.cpp");
		string ui = Path.Combine(root, "Fable2", "src", "hooks", "src", "coop_ui_hooks.cpp");
		string api = Path.Combine(root, "Fable2", "src", "vfs", "src", "hooks", "mod_api.cpp");
		if (!File.Exists(events) || !File.Exists(ui) || !File.Exists(api))
		{
			return;
		}

		string text = Norm(File.ReadAllText(events));
		// The grant raises the scope; each writer mirrors hero one's top-level positive credit once, unsplit.
		AssertThat(text).Contains("REX_EXTERN(rex_QuestTracker_GrantReward) { REX_FUNC_PROLOGUE(); ++g_quest_reward_depth;");
		AssertThat(text).Contains("g_experience_depth == 0 && stated > 0.0 ? QuestRewardMirror(base, ctx.r3.u32, kExperienceComponent)");
		AssertThat(text).Contains("g_gold_depth == 0 && stated > 0 ? QuestRewardMirror(base, purse, 81u)");
		AssertThat(text).Contains("refii_mod_component(base, one, kind) != component || !RenownDecidedHere(base, one)");
		// The joiner's gold: sent by the mod API, made on the host through the game's own Modify.
		AssertThat(text).Contains("PostHousehold(\"gold\", 1u, delta);");
		AssertThat(text).Contains("if (action == \"gold\") {");
		AssertThat(Norm(File.ReadAllText(api))).Contains("return refii::vfs::JoinerGoldRelayed(base, purse, delta) ? 1 : 0;");
		// Hero two's gold and experience stats go to the joiner whole (not packed into 16 bits).
		AssertThat(text).Contains("PostHousehold(\"stat\", (1ull << 32) | ctx.r4.u32, ctx.r5.s32);");
		AssertThat(text).Contains("call(0x822D8E08u, stats, static_cast<uint32_t>(uid), static_cast<uint32_t>(value));");
		AssertThat(text).Contains("return g_hero_two_credit > 0 && two != 0u && refii_mod_coop_mode(base) == 2");
		// A knocked-out hero's orbs: the reward's own entity.
		AssertThat(Norm(File.ReadAllText(ui))).Contains("if (owner != 0u && (owner == one || owner == two)) { killer = owner;");

		// The grant is named on both builds.
		foreach ((string build, string address) in new[] { ("Fable2TU1", "0x8251F7C0"), ("Fable2", "0x825FC180") })
		{
			string config = File.ReadAllText(Path.Combine(root, "Fable2", "versions", build, "refii_config.toml"));
			AssertThat(config).Contains(address + " = { name = \"rex_QuestTracker_GrantReward\" }");
		}
	}

	private static string Between(string text, string start, string end)
	{
		int from = text.IndexOf(start, StringComparison.Ordinal);
		AssertThat(from >= 0).OverrideFailureMessage("not found: " + start).IsTrue();
		int to = text.IndexOf(end, from + start.Length, StringComparison.Ordinal);
		AssertThat(to > from).OverrideFailureMessage("no end after: " + start).IsTrue();
		return Norm(text[from..(to + end.Length)]);
	}

	/// <summary>Whitespace runs as one space, so a check reads the code, not its indentation.</summary>
	private static string Norm(string text) => System.Text.RegularExpressions.Regex.Replace(text, @"\s+", " ");

	private static int LineOf(string text, string needle)
	{
		int at = text.IndexOf(needle, StringComparison.Ordinal);
		return at < 0 ? -1 : text.Take(at).Count(c => c == '\n') + 1;
	}
}
