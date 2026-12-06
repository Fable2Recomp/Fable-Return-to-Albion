namespace Refii.Tests.Titles;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using GdUnit4;
using static GdUnit4.Assertions;
using Refii.Save;
using Refii.Titles.Fable3;

/// <summary>
/// Fable 3's "Replace a save" at New Game's limit (Fable3SaveReplace): the guest's own limit query told from
/// what it states, how many saves a new game needs set aside, the saves' numbers and labels, the choice, and
/// the profile's slots listed in the guest's index order.
/// </summary>
[TestSuite]
public class Fable3SaveReplaceTests
{
	private const uint Fable3 = 0x4D5308D6;

	private static Fable3OptionsState.State State(int page, int row, int saves, bool query) =>
		new(0x12345678u, page, row, true, false, true, 0u, 0u, true, saves, 4, query, false);

	private static string Number(string key, int number) => key + ":" + number;

	private static Fable3SaveReplace.Save Save(string name, string display = "") =>
		new(name, Fable3SaveReplace.NumberOf(name), display, string.Empty, null);

	[TestCase]
	public void TheLimitQueryIsNewGamesOnTheOptionsPageAtTheLimit()
	{
		AssertThat(Refii.Core.Engine_Title.Fable3.SaveSlots).IsEqual(10);
		AssertThat(Fable3SaveReplace.IsLimitQuery(State(1, 3, 10, true), 10)).IsTrue();
		AssertThat(Fable3SaveReplace.IsLimitQuery(State(1, 3, 12, true), 10)).IsTrue();
		AssertThat(Fable3SaveReplace.IsLimitQuery(State(1, 3, 9, true), 10)).IsFalse();
		AssertThat(Fable3SaveReplace.IsLimitQuery(State(1, 3, 10, false), 10)).IsFalse();
		AssertThat(Fable3SaveReplace.IsLimitQuery(State(5, 3, 10, true), 10)).IsFalse();
		AssertThat(Fable3SaveReplace.IsLimitQuery(State(1, 4, 10, true), 10)).IsFalse();
		AssertThat(Fable3SaveReplace.IsLimitQuery(State(2, 1, 10, true), 10)).IsFalse();
	}

	[TestCase]
	public void ANewGameNeedsTheSavesOverTheLimitPlusOneSetAside()
	{
		AssertThat(Fable3SaveReplace.NeedFor(10, 10)).IsEqual(1);
		AssertThat(Fable3SaveReplace.NeedFor(12, 10)).IsEqual(3);
		AssertThat(Fable3SaveReplace.NeedFor(3, 10)).IsEqual(1);
	}

	[TestCase]
	public void ASavesNumberIsItsPackagesIndexPlusOne()
	{
		AssertThat(Fable3SaveReplace.NumberOf("Hero000")).IsEqual(1);
		AssertThat(Fable3SaveReplace.NumberOf("Hero009")).IsEqual(10);
		AssertThat(Fable3SaveReplace.NumberOf("hero012")).IsEqual(13);
		AssertThat(Fable3SaveReplace.NumberOf("Hero")).IsEqual(0);
		AssertThat(Fable3SaveReplace.NumberOf("Hero-1")).IsEqual(0);
		AssertThat(Fable3SaveReplace.NumberOf("Copied save")).IsEqual(0);
	}

	[TestCase]
	public void TheLabelIsTheHeadersNameElseTheNumberElseThePackage()
	{
		AssertThat(Fable3SaveReplace.Label(Save("Hero004", "My hero"), Number)).IsEqual("My hero");
		AssertThat(Fable3SaveReplace.Label(Save("Hero004"), Number)).IsEqual("REFII_F3_SAVES_SAVE_N:5");
		AssertThat(Fable3SaveReplace.Label(Save("Other"), Number)).IsEqual("Other");
	}

	[TestCase]
	public void OneSaveToChooseAsksAtOnceAndBClearsTheChoice()
	{
		var saves = Enumerable.Range(0, 10).Select(i => Save($"Hero{i:000}")).ToList();
		var replace = new Fable3SaveReplace(saves, 10);
		AssertThat(replace.Need).IsEqual(1);
		replace.MoveTo(20);
		AssertThat(replace.Cursor).IsEqual(9);
		AssertThat(replace.Pick(4)).IsTrue();
		AssertThat(replace.Confirming).IsTrue();
		AssertThat(replace.ChosenLabels(Number)).IsEqual("REFII_F3_SAVES_SAVE_N:5");
		AssertThat(replace.Pick(5)).IsFalse();
		replace.Unconfirm();
		AssertThat(replace.Confirming).IsFalse();
		AssertThat(replace.Chosen.Count).IsEqual(0);
		AssertThat(replace.Rows(Number)[4].Pips).IsNull();
	}

	[TestCase]
	public void ManySavesToChooseAreMarkedAndAPickCanBeTakenBack()
	{
		var saves = Enumerable.Range(0, 12).Select(i => Save($"Hero{i:000}")).ToList();
		var replace = new Fable3SaveReplace(saves, 10);
		AssertThat(replace.Need).IsEqual(3);
		AssertThat(replace.Pick(1)).IsFalse();
		AssertThat(replace.Pick(1)).IsFalse();
		AssertThat(replace.Chosen.Count).IsEqual(0);
		AssertThat(replace.Pick(0)).IsFalse();
		AssertThat(replace.Pick(7)).IsFalse();
		List<Fable3ScreenPage.Row> rows = replace.Rows(Number);
		AssertThat(rows[0].Pips).IsEqual((1, 1));
		AssertThat(rows[1].Pips).IsEqual((0, 1));
		AssertThat(replace.Pick(11)).IsTrue();
		AssertThat(replace.ChosenLabels(Number)).IsEqual("REFII_F3_SAVES_SAVE_N:1\nREFII_F3_SAVES_SAVE_N:8\nREFII_F3_SAVES_SAVE_N:12");
	}

	[TestCase]
	public void TheSlotsAreListedInTheGuestsIndexOrderWithTheirHeadersName()
	{
		string profile = Path.Combine(Refii.Tests.TestTemp.Root, "refii-f3replace-" + Guid.NewGuid().ToString("N"));
		try
		{
			string slots = Engine_SaveLayout.SaveGames(profile, Fable3);
			foreach (string name in new[] { "Hero010", "Hero002", "Hero000", "Copied" })
			{
				Directory.CreateDirectory(Path.Combine(slots, name));
				File.WriteAllText(Path.Combine(slots, name, "checksumsave.bin"), name);
			}

			List<Fable3SaveReplace.Save> listed = Fable3SaveReplace.List(profile, Fable3);
			AssertThat(listed.Select(save => save.Name).ToArray()).IsEqual(new[] { "Hero000", "Hero002", "Hero010", "Copied" });
			AssertThat(listed.Select(save => save.Number).ToArray()).IsEqual(new[] { 1, 3, 11, 0 });
			AssertThat(listed.All(save => save.Written is not null)).IsTrue();
			AssertThat(Fable3SaveReplace.List(Path.Combine(profile, "none"), Fable3).Count).IsEqual(0);
		}
		finally
		{
			if (Directory.Exists(profile))
			{
				Directory.Delete(profile, true);
			}
		}
	}
}
