namespace Refii.Tests.Host;

using System;
using GdUnit4;
using static GdUnit4.Assertions;

/// <summary>
/// A DIG OR DIVE SPOT DONE BEFORE THE PARTNER JOINED IS GIVEN BACK TO THEM (T2, gaps28 #12), as one done after the
/// join is: near player two, inactive and empty with no mark of theirs, refilled with its definition's
/// InitialItems (story records kept player one's) and re-armed with the game's own setters. Source checks of
/// CoopHeroLua's rule.
/// </summary>
[TestSuite]
public class CoopSpotsBeforeJoinTests
{
	private static string Lua => Refii.Tests.RepoSourceHelper.ReadGodotFile("src/Titles/Fable2/host/CoopHeroLua.cs");

	[TestCase]
	public void TheWatchNearPlayerTwoGivesBackSpotsDoneBeforeTheJoin()
	{
		string lua = Lua;
		AssertThat(lua.Contains("function C.RestoreSpotsNear(hero)", StringComparison.Ordinal)).IsTrue();
		AssertThat(lua.Contains("C.RestoreChestsNear(two)\n\t\t\t\tif C.RestoreSpotsNear ~= nil then\n\t\t\t\t\tC.RestoreSpotsNear(two)", StringComparison.Ordinal)).IsTrue();
		AssertThat(lua.Contains("rearm = not DiggingSpot.IsActive(spot) and C.DigRearm or nil", StringComparison.Ordinal)).IsTrue();
		AssertThat(lua.Contains("rearm = not DiveSpot.IsActive(spot) and C.DiveRearm or nil", StringComparison.Ordinal)).IsTrue();
	}

	[TestCase]
	public void ItRefillsTheGamesOwnWayAndKeepsStoryRecordsPlayerOnes()
	{
		string lua = Lua;
		AssertThat(lua.Contains("if items ~= nil and #items == 0 then\n\t\t\t\t\t\tInventory.AddInitialItems(spot)", StringComparison.Ordinal)).IsTrue();
		AssertThat(lua.Contains("select(6, Refii._coop_item(stack.definition, 3, 2)) == 1", StringComparison.Ordinal)).IsTrue();
		AssertThat(lua.Contains("not C.SpotsEmpty[key] and not Refii._took(handle, 2)", StringComparison.Ordinal)).IsTrue();
		AssertThat(lua.Contains("if not Refii._took(handle, 1) then\n\t\t\t\t\t\t\t\t\tRefii._take(handle, 1)", StringComparison.Ordinal)).IsTrue();
	}
}
