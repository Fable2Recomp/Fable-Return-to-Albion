namespace Refii.Tests;

using System;
using System.IO;
using GdUnit4;
using static GdUnit4.Assertions;
using Refii.Titles.Fable2;

/// <summary>
/// CO-OP GAPS B5, THE LUA WORLD RULES (a player two who brought a hero): community service is served by the
/// sentenced hero, a job's rank is its worker's, and dig and dive spots are each player's. Nothing of ours goes
/// into the game's save: the service's threads carry an acting entry in their record (C.CoState, beside the
/// save), hero two's rank stands in only between saves, and who did a spot is a player value.
/// </summary>
[TestSuite]
public class CoopWorldRulesTests
{
	private static string Lua => CoopHeroLua.LuaText;

	[TestCase]
	public void CommunityServiceThreadsServeTheSentencedHeroInTurn()
	{
		string lua = Lua;
		string hero = Between(lua, "C.ServiceHero = C.Permanent(function()", "end, \"ServiceHero\")");
		// The latch: a thread keeps the hero it serves while that hero's stage is not inactive.
		AssertThat(hero).Contains("local latched = C.CoGet(co, \"service\")");
		AssertThat(hero).Contains("if latched == 2 and stage_two ~= nil and stage_two ~= inactive then return two end");
		AssertThat(hero).Contains("if latched == 1 and stage_one ~= nil and stage_one ~= inactive then return one end");
		// None latched: player one first, then hero two.
		AssertThat(hero).Contains("if stage_one ~= nil and stage_one ~= inactive then pick = 1 elseif stage_two ~= nil and stage_two ~= inactive then pick = 2 end");
		AssertThat(hero).Contains("C.CoSet(co, \"service\", pick)");

		// The two shipped threads get the entry in their record; their bodies are never wrapped.
		string watch = Between(lua, "function C.ServiceWatch()", "node = node.next");
		AssertThat(watch).Contains("C.ServiceThreads[quest._Name] and C.CoGet(co, \"acting\") == nil");
		AssertThat(watch).Contains("C.CoSet(co, \"acting\", { RefiiResolve = C.ServiceHero })");
		AssertThat(lua).Contains("C.ServiceThreads = { QR_CommunityService = true, QR_CommunityServiceThread = true }");
		AssertThat(lua).NotContains("QR_CommunityServiceThread.Update =");
		AssertThat(lua).NotContains("QR_CommunityService.Update =");
	}

	[TestCase]
	public void AJobsRankIsItsWorkersAndNeverInPlayerOnesSave()
	{
		string lua = Lua;
		foreach (string job in new[] { "QJ001_JobWoodsman", "QJ002_JobBlacksmith", "QJ003_JobBartender" })
		{
			AssertThat(lua).Contains(job + " = { total = \"TotalMoneyEarnedAs");
		}

		// The rank fields are derived from the tally with the quest's own thresholds, as LevelUp does.
		string fields = Between(lua, "function C.JobRankFields(rank, quest, tally)", "return fields");
		AssertThat(fields).Contains("local threshold = quest[\"ThresholdLevel\" .. n]");
		AssertThat(fields).Contains("CurrentStarRating = \"<star-\" .. level .. \".img>\"");
		AssertThat(fields).Contains("CurrentAcceptanceTitle = \"TEXT_QUEST_\" .. rank.text .. \"_LEVEL_\" .. level");
		AssertThat(fields).Contains("GoldUntilPromotion = next_threshold - tally");

		// Hero two's tally is their own player value; player one's values come back before every save.
		AssertThat(Between(lua, "function C.JobApplyTwo()", "swap.applied = true")).Contains("local tally = Refii.player_value(2, rank.key, 0)");
		string take = Between(lua, "function C.JobTakeTwo()", "Refii.player_save(2, \"refii.job.artisan\", 1)");
		AssertThat(take).Contains("Gameflow[rank.total] = one.total");
		AssertThat(take).Contains("Gameflow.JobDifficulty[swap.layer] = one.difficulty");
		AssertThat(take).Contains("Refii.player_save(2, rank.key, tally)");
		string save = Between(lua, "GetSaveTable = function(...)", "local t = get_save(...)");
		AssertThat(save).Contains("pcall(C.JobTakeTwo)");

		// The worker decides it; the pinned worker answer is unchanged.
		string worker = Between(lua, "C.JobWorker = C.Permanent(function(sign)", "end, \"JobWorker\")");
		AssertThat(worker).Contains("C.JobRank(sign, partner ~= nil and C.CoGet(thread, \"worker\") ~= nil) return partner ~= nil and C.CoGet(thread, \"worker\") or hero");
		// Taken up again after a save, put back when hero two leaves or the running sign's thread is gone.
		string tick = Between(lua, "function C.JobBusyTick()", "local running = C.ActiveJobSign");
		AssertThat(tick).Contains("if C.HeroTwo() == nil or type(thread) ~= \"thread\" or coroutine.status(thread) == \"dead\" then C.JobSwapOut() elseif not C.JobSwap.applied then C.JobApplyTwo() end");
	}

	[TestCase]
	public void DigAndDiveSpotsAreEachPlayersOwn()
	{
		string lua = Lua;
		string state = Between(lua, "function C.SpotState(spot, user)", "loot = Refii.inventory(handle) or {} }");
		AssertThat(state).Contains("local key = tostring(Refii.uid(handle))");
		AssertThat(state).Contains("if Refii._took(handle, player) then return false end");
		// Done: recorded, then re-armed and refilled for a partner who has not done it, story items skipped.
		string done = Between(lua, "function C.SpotDone(state, rearm)", "Refii.add_item(handle, stack.definition)");
		AssertThat(done).Contains("Refii._take(state.handle, state.player)");
		AssertThat(done).Contains("Refii._took(state.handle, state.other)");
		AssertThat(done).Contains("story = select(6, Refii._coop_item(stack.definition, 3, state.other))");
		AssertThat(done).Contains("if story ~= 1 then");
		// The game's own setters re-arm a spot (no native of ours).
		AssertThat(lua).Contains("DiveSpot.SetAsActive(spot, true)");
		AssertThat(lua).Contains("DiggingSpot.SetAsActive(spot, true)");
		AssertThat(lua).NotContains("_dig_rearm");
		// Each use runs per_player (a unique item is not copied too) and through C.Scoped / C.WithFlag only.
		AssertThat(lua).Contains("return C.Scoped(C.DiveAfter, state, C.WithFlag, \"per_player\", true, shipped, self, ...)");
		AssertThat(lua).Contains("return C.WithFlag(\"spot_by\", user == two and 2 or 1, C.WithFlag, \"per_player\", true, shipped, self, ...)");
		AssertThat(lua).Contains("C.Wrap(\"DiggingSpot\", \"IsActive\", \"Spot\"");
		AssertThat(lua).Contains("C.Wrap(\"DiggingSpot\", \"OnDug\", \"Spot\"");
	}

	[TestCase]
	public void SilverKeyChestsAreMarkedInTheWorldByHero()
	{
		string lua = Lua;
		// Who has opened a chest is the hero's took mark in this world, never a value in the hero's own file.
		AssertThat(lua).NotContains("\"refii.chest.\"");
		AssertThat(lua).NotContains("\"refii.spot.\"");
		string take = Between(lua, "C.TakeItems = C.Permanent(function(self, ...)", "end, \"OnActionUseTakeItems.Update\")");
		AssertThat(take).Contains("if Refii._took(handle, player) then return end");
		string after = Between(lua, "C.TakeItemsAfter = C.Permanent(function(state, ...)", "end, \"TakeItemsAfter\")");
		AssertThat(after).Contains("Refii._take(handle, state.player)");
		AssertThat(after).Contains("not Refii._took(handle, state.other)");
		string near = Between(lua, "function C.RestoreChestsNear(hero)", "Refii._chest_money(handle)");
		AssertThat(near).Contains("not Refii._took(handle, 2)");
		AssertThat(near).Contains("Refii._take(handle, 1)");
	}

	private static string Between(string text, string start, string end)
	{
		int from = text.IndexOf(start, StringComparison.Ordinal);
		AssertThat(from >= 0).OverrideFailureMessage("not found: " + start).IsTrue();
		int to = text.IndexOf(end, from + start.Length, StringComparison.Ordinal);
		AssertThat(to > from).OverrideFailureMessage("no end after: " + start).IsTrue();
		return Norm(text[from..(to + end.Length)]);
	}

	private static string Norm(string text) => System.Text.RegularExpressions.Regex.Replace(text, @"\s+", " ");
}
