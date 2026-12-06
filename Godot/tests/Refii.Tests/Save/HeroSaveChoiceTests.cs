namespace Refii.Tests.Save;

using System;
using GdUnit4;
using static GdUnit4.Assertions;
using Refii.Save;

/// <summary>
/// The joining player's choice of the save their hero comes from: the question as the bridge states it,
/// anything else reads as none; the rows are the saves in the guest's order then the new hero; a row
/// answers its save's index or the new hero; the new hero is saved only while the profile has a slot.
/// </summary>
[TestSuite]
public class HeroSaveChoiceTests
{
	private const char Sep = '\x1F';

	private static string Record(params string[] fields) => string.Join(Sep, fields);

	[TestCase]
	public void TheQuestionReadsAsStated()
	{
		Engine_HeroSaveChoice.Question q = Engine_HeroSaveChoice.Parse(Record("7", "1", "4", "2", "Hero003", "Hero001", "", ""))!;
		AssertThat(q.Id).IsEqual(7u);
		AssertThat(q.User).IsEqual(1);
		AssertThat(q.Listed).IsEqual(4);
		AssertThat(string.Join(",", q.Saves)).IsEqual("Hero003,Hero001");
		AssertThat(q.Summaries.Count).IsEqual(2);
		AssertThat(q.Summaries[0] is null && q.Summaries[1] is null).IsTrue();
	}

	[TestCase]
	public void AnythingElseIsNoQuestion()
	{
		AssertThat(Engine_HeroSaveChoice.Parse(null)).IsNull();
		AssertThat(Engine_HeroSaveChoice.Parse(string.Empty)).IsNull();
		AssertThat(Engine_HeroSaveChoice.Parse(Record("7", "1", "4"))).IsNull();
		AssertThat(Engine_HeroSaveChoice.Parse(Record("7", "1", "4", "0"))).IsNull();
		AssertThat(Engine_HeroSaveChoice.Parse(Record("7", "1", "4", "2", "Hero003"))).IsNull();
		AssertThat(Engine_HeroSaveChoice.Parse(Record("7", "1", "4", "1", ""))).IsNull();
		AssertThat(Engine_HeroSaveChoice.Parse(Record("x", "1", "4", "1", "Hero003"))).IsNull();
		AssertThat(Engine_HeroSaveChoice.Parse(Record("7", "-1", "4", "1", "Hero003", ""))).IsNull();
		// The record before ABI 278 (names only) is not this one.
		AssertThat(Engine_HeroSaveChoice.Parse(Record("7", "1", "4", "1", "Hero003"))).IsNull();
	}

	[TestCase]
	public void ASummaryReadsAsTheSaveRoomBuiltIt()
	{
		// native: location key, relationships, seconds played, year, month, day, save index.
		Engine_HeroSaveChoice.Summary s = Engine_HeroSaveChoice.Summary.Parse("1129237180,2,45000,2026,11,28,3")!.Value;
		AssertThat(s.Location).IsEqual(0x434ECABCu);
		AssertThat(s.Relationships).IsEqual(2u);
		AssertThat(s.Seconds).IsEqual(45000u);
		AssertThat(s.Year).IsEqual(2026u);
		AssertThat(s.Month).IsEqual(11u);
		AssertThat(s.Day).IsEqual(28u);
		AssertThat(s.Index).IsEqual(3u);
		// The save room's hours: seconds x 1/3600 at one decimal, a whole hour keeping its ".0".
		AssertThat(s.Hours).IsEqual("12.5");
		AssertThat((s with { Seconds = 43200u }).Hours).IsEqual("12.0");
		AssertThat((s with { Seconds = 0u }).Hours).IsEqual("0.0");
		AssertThat(Engine_HeroSaveChoice.Summary.Parse(string.Empty)).IsNull();
		AssertThat(Engine_HeroSaveChoice.Summary.Parse("1,2,3,4,5,6")).IsNull();
		AssertThat(Engine_HeroSaveChoice.Summary.Parse("1,2,3,4,5,6,x")).IsNull();
		AssertThat(Engine_HeroSaveChoice.Summary.Parse("1,2,-3,4,5,6,7")).IsNull();

		Engine_HeroSaveChoice.Question q = Engine_HeroSaveChoice.Parse(
			Record("1", "1", "3", "2", "Hero003", "Hero001", "1129237180,2,45000,2026,11,28,3", ""))!;
		AssertThat(q.Summaries[0] == s).IsTrue();
		AssertThat(q.Summaries[1] is null).IsTrue();
	}

	[TestCase]
	public void ASummarisedSaveShowsTheSaveRoomsLinesInTheTitlesWords()
	{
		Engine_HeroSaveChoice.Question q = Engine_HeroSaveChoice.Parse(
			Record("1", "1", "3", "2", "Hero003", "Hero001", "1129237180,2,45000,2026,11,28,3", ""))!;
		var book = new System.Collections.Generic.Dictionary<string, string>
		{
			[Engine_HeroSaveChoice.DateTag] = "%day%/%month%/%year%",
			[Engine_HeroSaveChoice.TimePlayedTag] = "Time Played: %1% hrs",
			[Engine_HeroSaveChoice.RelationshipsTag] = "Relationships",
		};
		var game = new Engine_HeroSaveChoice.GameText(
			tag => book.TryGetValue(tag, out string? text) ? text : null,
			key => key == 0x434ECABCu ? "Bowerstone Castle" : null);
		var written = new DateTime(2026, 11, 20, 18, 5, 0);
		var rows = Engine_HeroSaveChoice.Rows(q, _ => new Engine_HeroSaveChoice.SaveFacts(written, "Hero 4"),
			word => "<" + word + ">", game);
		AssertThat(rows[0].Label).IsEqual("Hero 4");
		AssertThat(rows[0].Value).IsEqual("28/11/2026");
		AssertThat(rows[0].Description).IsEqual("Bowerstone Castle\nTime Played: 12.5 hrs\nRelationships: 2\nHero003");
		// No summary: the date it was last written, the description as before.
		AssertThat(rows[1].Label).IsEqual("Hero 4");
		AssertThat(rows[1].Value).IsEqual("2026-11-20 18:05");
		AssertThat(rows[1].Description).IsEqual("Hero001");

		// Without the title's book: ISO date, our words, no location line.
		var plain = Engine_HeroSaveChoice.Rows(q, _ => new Engine_HeroSaveChoice.SaveFacts(null),
			word => "<" + word + ">");
		AssertThat(plain[0].Value).IsEqual("2026-11-28");
		AssertThat(plain[0].Description).IsEqual("<REFII_SAVE_TIME_PLAYED>\n<REFII_SAVE_RELATIONSHIPS>\nHero003");
	}

	[TestCase]
	public void TheRowsAreTheSavesInTheGuestsOrderThenTheNewHero()
	{
		Engine_HeroSaveChoice.Question q = Engine_HeroSaveChoice.Parse(Record("1", "1", "3", "2", "Hero003", "Hero001", "", ""))!;
		var written = new DateTime(2026, 11, 20, 18, 5, 0);
		var rows = Engine_HeroSaveChoice.Rows(q,
			save => save == "Hero003" ? new Engine_HeroSaveChoice.SaveFacts(written) : new Engine_HeroSaveChoice.SaveFacts(null),
			word => "<" + word + ">");
		AssertThat(rows.Count).IsEqual(3);
		AssertThat(rows[0].Save).IsEqual("Hero003");
		AssertThat(rows[0].Label).IsEqual("Hero003");
		AssertThat(rows[0].Value).IsEqual("2026-11-20 18:05");
		AssertThat(rows[1].Label).IsEqual("Hero001");
		AssertThat(rows[1].Value).IsEqual(string.Empty);
		AssertThat(rows[2].Save).IsNull();
		AssertThat(rows[2].Label).IsEqual("<REFII_NEW_HERO>");
		AssertThat(rows[2].Description).IsEqual("<REFII_NEW_HERO_SAVED>");
	}

	[TestCase]
	public void ARowAnswersItsSaveOrTheNewHero()
	{
		Engine_HeroSaveChoice.Question q = Engine_HeroSaveChoice.Parse(Record("1", "1", "3", "2", "Hero003", "Hero001", "", ""))!;
		AssertThat(Engine_HeroSaveChoice.Answer(q, 0)).IsEqual(0);
		AssertThat(Engine_HeroSaveChoice.Answer(q, 1)).IsEqual(1);
		AssertThat(Engine_HeroSaveChoice.Answer(q, 2)).IsEqual(Engine_HeroSaveChoice.NewHero);
		AssertThat(Engine_HeroSaveChoice.Answer(q, 3)).IsNull();
		AssertThat(Engine_HeroSaveChoice.Answer(q, -1)).IsNull();
	}

	[TestCase]
	public void TheNewHeroIsSavedOnlyWhileTheProfileHasASlot()
	{
		AssertThat(Engine_HeroSaveChoice.SaveSlots).IsEqual(Refii.Core.Engine_Title.Fable3.SaveSlots);
		AssertThat(Engine_HeroSaveChoice.NewHeroIsSaved(Engine_HeroSaveChoice.Parse(Record("1", "1", "9", "1", "A", ""))!)).IsTrue();
		AssertThat(Engine_HeroSaveChoice.NewHeroIsSaved(Engine_HeroSaveChoice.Parse(Record("1", "1", "10", "1", "A", ""))!)).IsFalse();
		var rows = Engine_HeroSaveChoice.Rows(Engine_HeroSaveChoice.Parse(Record("1", "1", "10", "1", "A", ""))!,
			_ => new Engine_HeroSaveChoice.SaveFacts(null), word => word);
		AssertThat(rows[1].Description).IsEqual("REFII_NEW_HERO_UNSAVED");
	}

	[TestCase]
	public void CancelIsTheNativeAnswerNoRowGives()
	{
		// native hero_save_choice.h: REFII_HERO_CHOICE_NEW_HERO -1, _NO_ANSWER -2, _CANCEL -3.
		AssertThat(Engine_HeroSaveChoice.Cancel).IsEqual(-3);
		Engine_HeroSaveChoice.Question q = Engine_HeroSaveChoice.Parse(Record("1", "1", "3", "2", "Hero003", "Hero001", "", ""))!;
		for (int row = -2; row <= 4; ++row)
		{
			AssertThat(Engine_HeroSaveChoice.Answer(q, row) == Engine_HeroSaveChoice.Cancel).IsFalse();
		}
	}

	[TestCase]
	public void TheHeadersOwnNameLabelsASaveTheGuestDidNotSummarise()
	{
		// Fable 3's Hero003.header: device 1, type 1, then "Hero 4" UTF-16 big-endian.
		var header = new byte[328];
		header[3] = 1;
		header[7] = 1;
		byte[] name = System.Text.Encoding.BigEndianUnicode.GetBytes("Hero 4");
		System.Array.Copy(name, 0, header, 8, name.Length);
		AssertThat(Engine_SaveHeader.DisplayName(header)).IsEqual("Hero 4");
		AssertThat(Engine_SaveHeader.DisplayName(new byte[8])).IsNull();
		AssertThat(Engine_SaveHeader.DisplayName(new byte[328])).IsNull();

		Engine_HeroSaveChoice.Question q = Engine_HeroSaveChoice.Parse(Record("1", "1", "3", "2", "Hero003", "Hero001", "", ""))!;
		var rows = Engine_HeroSaveChoice.Rows(q,
			save => save == "Hero003"
				? new Engine_HeroSaveChoice.SaveFacts(null, "Hero 4")
				: new Engine_HeroSaveChoice.SaveFacts(null, "Hero 2"),
			word => word);
		AssertThat(rows[0].Label).IsEqual("Hero 4");
		AssertThat(rows[0].Description).IsEqual("Hero003");
		AssertThat(rows[1].Label).IsEqual("Hero 2");
		AssertThat(rows[1].Description).IsEqual("Hero001");
	}

	[TestCase]
	public void EverySummarisedRowIsTitledAsTheSaveRoomTitlesIt()
	{
		// Every summarised row takes TEXT_GUI_SAVE_GAME_TITLE with the guest's index + 1, whatever the
		// save's header says.
		Engine_HeroSaveChoice.Question q = Engine_HeroSaveChoice.Parse(Record("1", "1", "5", "2", "Hero004", "Hero002",
			"1129237180,0,0,2026,12,6,4", "1129237180,0,0,2026,11,1,2"))!;
		var game = new Engine_HeroSaveChoice.GameText(
			tag => tag == Engine_HeroSaveChoice.SaveTitleTag ? "Hero %1%" : null, _ => null);
		var rows = Engine_HeroSaveChoice.Rows(q, save => new Engine_HeroSaveChoice.SaveFacts(null, "Header " + save), word => word, game);
		AssertThat(rows[0].Label).IsEqual("Hero 5");
		AssertThat(rows[1].Label).IsEqual("Hero 3");
		AssertThat(rows[0].Description.EndsWith("\nHeader Hero004 (Hero004)", StringComparison.Ordinal)).IsTrue();
		// Without the title format the header's name stands in.
		AssertThat(Engine_HeroSaveChoice.SaveTitle(q.Summaries[0]!.Value, null)).IsNull();
		var plain = Engine_HeroSaveChoice.Rows(q, save => new Engine_HeroSaveChoice.SaveFacts(null, "Header " + save), word => word);
		AssertThat(plain[0].Label).IsEqual("Header Hero004");
	}
}
