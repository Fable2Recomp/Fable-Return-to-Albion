namespace Refii.Tests.Ui;

using System.Collections.Generic;
using System.IO;
using GdUnit4;
using Refii.Gdb;
using Refii.Host;
using Refii.Titles.Fable2;
using Refii.Ui;
using static GdUnit4.Assertions;

/// <summary>The logbook's renown and dog pages: a tick or a cross for what the hero and the dog know.</summary>
[TestSuite]
public sealed class LogbookPageTests
{
	private const string Renown = "Foreground.Book.Pages.RenownPage.Contents.LogBook.Renown.";

	private const string Dog = "Foreground.Book.Pages.DogPage.Contents.LogBook.Dog.";

	private const uint BegRecord = 0x550013D4u;
	private const uint LogbookScreenId = 17u;

	private static void Fill(params string[] arguments)
	{
		var list = new List<Engine_UiModel.GuiNativeArgument>();
		foreach (string argument in arguments)
		{
			list.Add(new Engine_UiModel.GuiNativeArgument(Engine_UiModel.GuiNativeArgumentKind.String, argument));
		}

		Engine_UiPageFills.Filled(new Engine_UiModel.GuiNativeCall("@PageFill", list));
	}

	private static HostBridge.HeroDerived Hero(bool dog, params uint[] tricks) =>
		new(true, 0, 0u, dog, 1, 1, 0, string.Empty, 0u, tricks, new float[6]);

	[TestCase]
	public void AnExpressionRenownHasNotUnlockedShowsItsCross()
	{
		Engine_UiPageFills.Reset();
		Fill("17", "pages", "0",
			"shown", Renown + "FollowValueOff", "0",
			"shown", Renown + "BlowkissValueOn", "0");

		IReadOnlyDictionary<string, bool> active = Engine_UiLogbookPage.Active(null, Hero(false));

		AssertThat(active.ContainsKey(Renown + "BlowkissValueOn")).IsTrue();
		AssertThat(active[Renown + "BlowkissValueOn"]).IsFalse();
		AssertThat(active[Renown + "FollowValueOff"]).IsFalse();
		AssertThat(active.ContainsKey(Renown + "BlowkissValueOff")).IsFalse();
		Engine_UiPageFills.Reset();
	}

	[TestCase]
	[RequireGodotRuntime]
	public void ARegionShowsTheRenownItsOwnFillWrote()
	{
		Engine_UiPageFills.Reset();
		AssertThat(Engine_UiLogbookPage.Values(null, Hero(false), null)
			["RenownPage.Contents.LogBook.Renown.WestcliffValue"]).IsEqual(string.Empty);

		Fill("17", "pages", "0",
			"text", Renown + "WestcliffValue", "Unknown",
			"text", Renown + "BowerstoneValue", "Renowned");

		IReadOnlyDictionary<string, string> values = Engine_UiLogbookPage.Values(null, Hero(false), null);
		AssertThat(values["RenownPage.Contents.LogBook.Renown.WestcliffValue"]).IsEqual("Unknown");
		AssertThat(values["RenownPage.Contents.LogBook.Renown.BowerstoneValue"]).IsEqual("Renowned");
		Engine_UiPageFills.Reset();
	}

	[TestCase]
	[RequireGodotRuntime]
	public void ADogTrickIsTickedOnlyOnceLearned()
	{
		Engine_UiPageFills.Reset();
		var database = new GdbPatchDatabase();
		database.Entries.Add(new GdbPatchEntry(BegRecord, 0x01));
		database.Names[BegRecord] = "ExpressionDogTrickBeg";
		byte[] tricks = GdbWriter.Serialize(database);
		byte[] empty = GdbWriter.Serialize(new GdbPatchDatabase());
		Engine_GameGdb.SetResolver(path => path switch
		{
			"entity/entity.gdb" => tricks,
			_ when Path.GetExtension(path) == ".gdb" => empty,
			_ => null,
		});

		try
		{
			IReadOnlyDictionary<string, bool> learned = Engine_UiDetailPages.Active(LogbookScreenId, null, Hero(true, BegRecord));
			AssertThat(learned[Dog + "ExpressionDogTrickBegOff"]).IsFalse();
			AssertThat(learned.ContainsKey(Dog + "ExpressionDogTrickBegOn")).IsFalse();
			AssertThat(learned[Dog + "ExpressionDogTrickWaveOn"]).IsFalse();

			IReadOnlyDictionary<string, bool> none = Engine_UiDetailPages.Active(LogbookScreenId, null, Hero(true));
			AssertThat(none[Dog + "ExpressionDogTrickBegOn"]).IsFalse();
			AssertThat(Engine_UiDetailPages.Active(LogbookScreenId, null, Hero(false)).ContainsKey(Dog + "ExpressionDogTrickBegOn")).IsFalse();
		}
		finally
		{
			Engine_GameGdb.SetResolver(null);
		}
	}
}
