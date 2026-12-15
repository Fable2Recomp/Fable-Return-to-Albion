namespace Refii.Tests.Ui;

using System.Collections.Generic;
using GdUnit4;
using static GdUnit4.Assertions;
using Refii.Titles.Fable2;
using Refii.Ui;

/// <summary>
/// The template page on a guest book (<see cref="Engine_UiBookPageModel"/>): a record stating both
/// its book pages and a page stands the page on each, its art under that page; and Fable 2's crime
/// book (screen 21) is the first. Pure model code — no Godot node is built.
/// </summary>
[TestSuite]
public class BookPageModelTests
{
	private static readonly string[] CrimePages =
	{
		"Foreground.Book.Pages.Page1", "Foreground.Book.Pages.Page2", "Foreground.Book.Pages.Page3",
	};

	[TestCase]
	public void TheCrimeBookStandsTheTemplatePageOnEachPageAndDropsTheBooksCopies()
	{
		Engine_UiScreenTemplate record = Fable2UiTemplates.AuthoredDefaults().Screens[21];
		AssertThat(Engine_UiBookPageModel.OnEveryPage(record)).IsTrue();
		AssertThat(record.Pages).ContainsExactly(CrimePages);
		AssertThat(record.ScrollContent).IsEqual(string.Empty);
		AssertThat(record.ScrollBar).IsEqual(string.Empty);
		foreach (string page in new[] { "Page1", "Page2", "Page3" })
		{
			foreach (string piece in new[] { "Title", "motifs", "Text", "Scrollbar" })
			{
				AssertThat(record.OwnedElsewhere.Contains($"{page}.Contents.{piece}"))
					.OverrideFailureMessage($"{page}.Contents.{piece} still drawn by the book").IsTrue();
			}

			// The A prompt stays the book's: the provider switches it per page.
			AssertThat(record.OwnedElsewhere.Contains($"{page}.Contents.Select")).IsFalse();
		}
	}

	[TestCase]
	public void TheCrimePageStandsWhereThePresentationAuthorsPageOne()
	{
		Engine_UiPageLayout page = Fable2UiTemplates.AuthoredDefaults().Screens[21].Page!;
		AssertThat(page.Of(Engine_UiPageLayout.TitleRole)!.At).IsEqual(new Godot.Vector2(207f, 279f));
		AssertThat(page.Of("rule")!.At).IsEqual(new Godot.Vector2(207f, 236f));
		AssertThat(page.Of(Engine_UiPageLayout.BodyRole)!.At).IsEqual(new Godot.Vector2(35f, 194f));
		AssertThat(page.Of(Engine_UiPageLayout.ScrollBarRole)!.At).IsEqual(new Godot.Vector2(379f, -189f));
		AssertThat(page.Of(Engine_UiPageLayout.IconRole)).IsNull();
		AssertThat(page.Window).IsEqual(new Godot.Vector4(-6f, -200f, 394f, 200f));
		AssertThat(page.Ride).IsEqual(0);
	}

	[TestCase]
	public void EachPageClonesItsOwnArt()
	{
		Engine_UiPageLayout layout = Fable2UiTemplates.AuthoredDefaults().Screens[21].Page!;
		Engine_UiPageLayout second = Engine_UiBookPageModel.For(layout, CrimePages[1]);
		AssertThat(second.Of(Engine_UiPageLayout.BodyRole)!.Art).IsEqual("Foreground.Book.Pages.Page2.Contents.Text");
		AssertThat(second.Of(Engine_UiPageLayout.BodyRole)!.At).IsEqual(layout.Of(Engine_UiPageLayout.BodyRole)!.At);
		AssertThat(layout.Of(Engine_UiPageLayout.BodyRole)!.Art).IsEqual("Contents.Text");
	}

	[TestCase]
	public void EachPageShowsItsOwnTextAndKeepsItsAuthoredTitle()
	{
		Engine_UiPageLayout layout = Fable2UiTemplates.AuthoredDefaults().Screens[21].Page!;
		IReadOnlyDictionary<string, string> values = Engine_UiCrimePage.Values(
			new Refii.Host.HostBridge.CrimeScreen(true, 120, true, false, "Assault", string.Empty), strings: null);

		for (int i = 0; i < CrimePages.Length; ++i)
		{
			Dictionary<string, string> page = Engine_UiBookPageModel.Values(layout, CrimePages[i], values, "authored");
			AssertThat(page[Engine_UiPageLayout.BodyRole]).IsEqual(values[$"Page{i + 1}.Contents.Text"]);
			AssertThat(page[Engine_UiPageLayout.TitleRole]).IsEqual("authored");
		}

		AssertThat(Engine_UiBookPageModel.Values(layout, CrimePages[0], null, "authored")[Engine_UiPageLayout.BodyRole])
			.IsEqual(string.Empty);
	}

	[TestCase]
	public void AValueIsMatchedByItsTailButNeverByAnotherPagesTail()
	{
		var values = new Dictionary<string, string> { ["Contents.Text"] = "shared", ["Page1.Contents.Text"] = "one" };
		AssertThat(Engine_UiBookPageModel.TryStated(values, CrimePages[0], "Contents.Text", out string? one)).IsTrue();
		AssertThat(one).IsEqual("one");
		AssertThat(Engine_UiBookPageModel.TryStated(values, CrimePages[1], "Contents.Text", out _)).IsFalse();

		var whole = new Dictionary<string, string> { ["Foreground.Book.Pages.Page2.Contents.Text"] = "two" };
		AssertThat(Engine_UiBookPageModel.TryStated(whole, CrimePages[1], "Contents.Text", out string? two)).IsTrue();
		AssertThat(two).IsEqual("two");
	}

	[TestCase]
	public void APageIsUpAsTheProviderSwitchesItElseAsItDraws()
	{
		var active = new Dictionary<string, bool> { [CrimePages[0]] = false, [CrimePages[1]] = true };
		AssertThat(Engine_UiBookPageModel.Up(active, CrimePages[0], drawn: true)).IsFalse();
		AssertThat(Engine_UiBookPageModel.Up(active, CrimePages[1], drawn: false)).IsTrue();
		AssertThat(Engine_UiBookPageModel.Up(active, CrimePages[2], drawn: true)).IsTrue();
		AssertThat(Engine_UiBookPageModel.Up(null, CrimePages[2], drawn: false)).IsFalse();
	}

	[TestCase]
	public void AHostBookPageIsNotStoodOnGuestPages()
	{
		Engine_UiTemplateSet authored = Fable2UiTemplates.AuthoredDefaults();
		AssertThat(Engine_UiBookPageModel.OnEveryPage(authored.Screens[Engine_UiAchievementPage.ScreenId])).IsFalse();
		AssertThat(Engine_UiBookPageModel.OnEveryPage(authored.Screens[22])).IsFalse();
	}

	[TestCase]
	public void TheCrimePageRoundTripsThroughTheShippedTemplates()
	{
		var shipped = new Engine_UiTemplateSet();
		shipped.ApplyText(Engine_UiGameTemplates.Text, owner: string.Empty, "the game's templates", shipped: true);
		Engine_UiScreenTemplate crime = shipped.Screens[21];
		AssertThat(crime.Page is { Pieces.Count: 4 }).IsTrue();
		AssertThat(Engine_UiTemplateJson.Write(crime.Page!.ToJson()))
			.IsEqual(Engine_UiTemplateJson.Write(Fable2UiTemplates.AuthoredDefaults().Screens[21].Page!.ToJson()));
	}
}
