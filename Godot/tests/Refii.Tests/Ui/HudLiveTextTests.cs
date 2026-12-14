namespace Refii.Tests.Ui;

using GdUnit4;
using static GdUnit4.Assertions;
using Refii.Ui;
using Refii.Titles.Fable2;

/// <summary>
/// The HUD's live-text paint rule (<see cref="Engine_HudView.LiveTextToPaint"/>): the text stated
/// for the element's name wins, an element still holding the string the file authors was never
/// written and paints blank, and `TargetedQueryButton` keeps its authored text. Pure model code —
/// no Godot type is built.
/// </summary>
[TestSuite]
public class HudLiveTextTests
{
	private const string QuestBox = "group.QuestBox.TopBox";

	[TestCase]
	public void TheAuthoredPlaceholderIsUnwrittenAndPaintsBlank()
	{
		// The quest box the guest never wrote in this HUD instance: its elements hold the file's
		// "Text", and the slab used to say so.
		AssertThat(Engine_HudView.LiveTextToPaint(QuestBox, "Text", "Text", null)).IsEqual(string.Empty);
		AssertThat(Engine_HudView.LiveTextToPaint(QuestBox, null, "Text", null)).IsEqual(string.Empty);
		AssertThat(Engine_HudView.LiveTextToPaint(QuestBox, string.Empty, "Text", null)).IsEqual(string.Empty);
	}

	[TestCase]
	public void TheGuestsOwnTextPaints()
	{
		AssertThat(Engine_HudView.LiveTextToPaint(QuestBox, "Find the abbot in Oakfield.", "Text", null))
			.IsEqual("Find the abbot in Oakfield.");
		// No authored string to compare against: the element's text as it is.
		AssertThat(Engine_HudView.LiveTextToPaint(QuestBox, "Text", null, null)).IsEqual("Text");
		AssertThat(Engine_HudView.LiveTextToPaint(QuestBox, "Text", string.Empty, null)).IsEqual("Text");
	}

	[TestCase]
	public void TheStatedTextWinsAndAnEmptyStatementClears()
	{
		// The host's TopBox body for TopMain (Engine_UiHudTopBox.Publish) over the element's text.
		AssertThat(Engine_HudView.LiveTextToPaint(QuestBox, "Text", "Text", "Poppy the Stall Vendor"))
			.IsEqual("Poppy the Stall Vendor");
		AssertThat(Engine_HudView.LiveTextToPaint(QuestBox, "An old body", "Text", string.Empty))
			.IsEqual(string.Empty);
	}

	[TestCase]
	public void TargetedQueryButtonKeepsItsAuthoredText()
	{
		const string piece = "group.TargetedQuery.TargetedQueryButton.More";
		AssertThat(Engine_HudView.LiveTextToPaint(piece, null, "More Info", null)).IsEqual("More Info");
		AssertThat(Engine_HudView.LiveTextToPaint(piece, "More Info", "More Info", null)).IsEqual("More Info");
		// A text the guest did write to it still paints.
		AssertThat(Engine_HudView.LiveTextToPaint(piece, "Accept", "More Info", null)).IsEqual("Accept");
	}

	/// <summary>Fable 3's epilogue A prompt: its authored, localised `GUI_ACCEPT` label, bound to no TextName.</summary>
	[TestCase]
	public void TheEpilogueButtonRowKeepsItsAuthoredText()
	{
		const string piece = "group.EpilogueButtons.Buttons";
		AssertThat(Engine_HudView.LiveTextToPaint(piece, null, "Accept", null)).IsEqual("Accept");
		AssertThat(Engine_HudView.LiveTextToPaint(piece, "Accept", "Accept", null)).IsEqual("Accept");
		// Any other piece still paints the unwritten placeholder blank.
		AssertThat(Engine_HudView.LiveTextToPaint("group.Epilogue.elements", "Reward", "Reward", null)).IsEqual(string.Empty);
	}

	/// <summary>Fable 2's headless HUD: a non-null text is a guest write, so the wheel's B label "Back"
	/// (`GUI_BACK`, equal to `wheelmenu.Buttons.Back`'s authored text) paints; an unwritten one is still blank.</summary>
	[TestCase]
	public void AWriteEqualToTheAuthoredTextPaintsWhenTextsAreWrites()
	{
		const string piece = "group.ExpressionWheel.wheelmenu";
		AssertThat(Engine_HudView.LiveTextToPaint(piece, "Back", "Back", null, writesOnly: true)).IsEqual("Back");
		AssertThat(Engine_HudView.LiveTextToPaint(piece, null, "Back", null, writesOnly: true)).IsEqual(string.Empty);
	}
}
