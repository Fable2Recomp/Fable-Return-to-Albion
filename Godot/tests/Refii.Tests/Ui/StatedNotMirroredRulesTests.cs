namespace Refii.Tests.Ui;

using System.Collections.Generic;
using GdUnit4;
using static GdUnit4.Assertions;
using Refii.Titles.Fable2;
using Refii.Ui;

/// <summary>
/// The pure halves of the mirrors replaced by stated calls: the logbook stats fill's statement
/// (`@Logbook.Stats &lt;0|1&gt; &lt;name&gt; &lt;counter 0..123&gt;`, logbook_stats_stated.cpp) and the
/// host's `query opinion_uid` reply (mod_commands.cpp) the online joiner's opinion meter is answered from.
/// </summary>
[TestSuite]
public class StatedNotMirroredRulesTests
{
	private static Engine_UiModel.GuiNativeCall Stats(string mode, string name, int counters)
	{
		var list = new List<Engine_UiModel.GuiNativeArgument>
		{
			new(Engine_UiModel.GuiNativeArgumentKind.String, mode),
			new(Engine_UiModel.GuiNativeArgumentKind.String, name),
		};
		for (int i = 0; i < counters; ++i)
		{
			list.Add(new Engine_UiModel.GuiNativeArgument(Engine_UiModel.GuiNativeArgumentKind.String,
				(i * 3).ToString(System.Globalization.CultureInfo.InvariantCulture)));
		}

		return new Engine_UiModel.GuiNativeCall("@Logbook.Stats", list);
	}

	[TestCase]
	public void TheHerosOwnFillStatesTheOwnBook()
	{
		Engine_UiLogbookPage.StatsFilled(Stats("0", string.Empty, 124));
		AssertThat(Engine_UiLogbookPage.OtherPlayer).IsNull();
		AssertThat(Engine_UiLogbookPage.OwnBook).IsNotNull();
		AssertThat(Engine_UiLogbookPage.OwnBook![123]).IsEqual(369);
	}

	[TestCase]
	public void AnotherPlayersFillLeavesTheOwnBookAndNamesThePlayer()
	{
		Engine_UiLogbookPage.StatsFilled(Stats("0", string.Empty, 124));
		Engine_UiLogbookPage.StatsFilled(Stats("1", "Sparrow", 124));
		AssertThat(Engine_UiLogbookPage.OtherPlayer).IsNotNull();
		AssertThat(Engine_UiLogbookPage.OtherPlayer!.Name).IsEqual("Sparrow");
		AssertThat(Engine_UiLogbookPage.OtherPlayer!.Stats[1]).IsEqual(3);
		AssertThat(Engine_UiLogbookPage.OwnBook).IsNotNull();
	}

	[TestCase]
	public void AShortFillStatesNoCounters()
	{
		AssertThat(Engine_UiLogbookPage.StatedCounters(Stats("0", string.Empty, 40))).IsNull();
		Engine_UiLogbookPage.StatsFilled(Stats("0", string.Empty, 40));
		AssertThat(Engine_UiLogbookPage.OwnBook).IsNull();
	}

	[TestCase]
	public void AnOpinionReplyGivesTheFiveAxesInOrder()
	{
		var axes = new float[5];
		var reply = new Dictionary<string, object>
		{
			["ok"] = true, ["love"] = 0.5, ["fear"] = -0.25, ["attractiveness"] = 0L, ["morality"] = 1L, ["respect"] = -1.0,
		};
		AssertThat(GameUi.OpinionAnswer(reply, axes)).IsTrue();
		AssertThat(axes).ContainsExactly(0.5f, -0.25f, 0f, 1f, -1f);
	}

	[TestCase]
	public void AnOpinionReplyThatFoundNoVillagerAnswersNothing()
	{
		var axes = new float[5];
		var reply = new Dictionary<string, object> { ["ok"] = false, ["love"] = 0L };
		AssertThat(GameUi.OpinionAnswer(reply, axes)).IsFalse();
		reply = new Dictionary<string, object> { ["ok"] = true, ["love"] = 0.5 };
		AssertThat(GameUi.OpinionAnswer(reply, axes)).IsFalse();
	}
}
