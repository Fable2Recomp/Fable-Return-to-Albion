namespace Refii.Tests.Ui;

using System.Collections.Generic;
using GdUnit4;
using static GdUnit4.Assertions;
using Refii.Titles.Fable2;

[TestSuite]
public class AbilityStatsBlockTests
{
	private const string Block = "Foreground.Book.Pages.Page2.Contents.Text.Stats";
	private const string Area = Block + ".area";

	[TestCase(2, 2, true, false, TestName = "a strength ability shows its own stats without the spell half")]
	[TestCase(6, 1, true, false, TestName = "a skill ability shows its own stats without the spell half")]
	[TestCase(7, 2, true, true, TestName = "a spell shows both halves")]
	[TestCase(14, 4, true, true, TestName = "the last spell shows both halves")]
	[TestCase(7, 5, false, false, TestName = "a spell at level five shows neither")]
	[TestCase(1, 2, false, false, TestName = "an ability without stats shows neither")]
	public void TheBlocksFollowTheAbility(int type, int level, bool block, bool area)
	{
		IReadOnlyDictionary<string, bool> shown = Engine_UiAbilityPage.StatsBlocks(type, level);
		AssertThat(shown[Block]).IsEqual(block);
		AssertThat(shown[Area]).IsEqual(area);
	}
}
