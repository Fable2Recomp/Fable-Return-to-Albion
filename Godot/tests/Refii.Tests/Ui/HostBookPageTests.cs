namespace Refii.Tests.Ui;

using GdUnit4;
using static GdUnit4.Assertions;
using Refii.Titles.Fable2;
using Refii.Ui;

/// <summary>
/// The host books' right-hand page — achievements (1013), multiplayer (1014), Active Mods (1015) and
/// the host page question (1016) — is a template page (<see cref="Engine_UiPageLayout"/>): art from
/// `logbookscreen.bgf` by path, placed by the record, the authored page furniture dropped from the
/// book. Pure .NET — no Godot runtime.
/// </summary>
[TestSuite]
public class HostBookPageTests
{
	private static readonly uint[] HostBooks =
	{
		Engine_UiAchievementPage.ScreenId, Engine_UiMultiplayerPage.ScreenId,
		Engine_UiMultiplayerPage.ModsScreenId, Engine_UiHostBoxPage.ScreenId,
	};

	private static readonly string[] Roles =
	{
		"paper", "frame", "rule", Engine_UiPageLayout.TitleRole, Engine_UiPageLayout.IconRole,
		Engine_UiPageLayout.BodyRole, Engine_UiPageLayout.ScrollBarRole,
	};

	/// <summary>Each record states the page, drops the book's own page, and keeps no book scroll region.</summary>
	[TestCase]
	public void EveryHostBookStatesTheTemplatePage()
	{
		Engine_UiTemplateSet authored = Fable2UiTemplates.AuthoredDefaults();
		foreach (uint id in HostBooks)
		{
			Engine_UiScreenTemplate screen = authored.Screens[id];
			AssertThat(screen.Page is not null).OverrideFailureMessage($"screen {id} has no page").IsTrue();
			foreach (string role in Roles)
			{
				AssertThat(screen.Page!.Of(role) is not null).OverrideFailureMessage($"screen {id}: no {role}").IsTrue();
			}

			AssertThat(screen.OwnedElsewhere.Contains("Foreground.Book")).OverrideFailureMessage($"screen {id}").IsTrue();
			AssertThat(screen.ScrollContent).IsEqual(string.Empty);
			AssertThat(screen.PageRootUnit).IsEqual(string.Empty);
			AssertThat(screen.WideRight.Contains("Foreground.Book")).OverrideFailureMessage($"screen {id}").IsFalse();
			AssertThat(screen.Page!.Ride).IsEqual(1);
		}
	}

	/// <summary>The placement is the logbook's subject page as it stands open, and the window its `Mask`.</summary>
	[TestCase]
	public void ThePageStandsWhereTheLogbookShowsIt()
	{
		Engine_UiPageLayout page = Fable2UiTemplates.AuthoredDefaults().Screens[Engine_UiAchievementPage.ScreenId].Page!;
		AssertThat(page.Of(Engine_UiPageLayout.TitleRole)!.At).IsEqual(new Godot.Vector2(207f, 279f));
		AssertThat(page.Of(Engine_UiPageLayout.BodyRole)!.At).IsEqual(new Godot.Vector2(40f, 140f));
		AssertThat(page.Of(Engine_UiPageLayout.IconRole)!.At).IsEqual(new Godot.Vector2(207f, 179f));
		AssertThat(page.Of(Engine_UiPageLayout.ScrollBarRole)!.At).IsEqual(new Godot.Vector2(351f, -248f));
		AssertThat(page.Of(Engine_UiPageLayout.BodyRole)!.Art)
			.IsEqual("Foreground.Book.Pages.ExpressionsPage.Contents.Description");
		AssertThat(page.Window).IsEqual(new Godot.Vector4(-42f, -226f, 458f, 214f));
	}

	/// <summary>The page round-trips through a screen record and through the shipped templates file.</summary>
	[TestCase]
	public void ThePageRoundTripsThroughTheTemplatesFile()
	{
		Engine_UiScreenTemplate authored = Fable2UiTemplates.AuthoredDefaults().Screens[Engine_UiMultiplayerPage.ScreenId];
		Engine_UiScreenTemplate? read = Engine_UiTemplateJson.ParseScreen(
			authored.ScreenId, Engine_UiTemplateJson.ScreenJson(authored, full: false));
		AssertThat(Engine_UiTemplateJson.Write(read!.Page!.ToJson())).IsEqual(Engine_UiTemplateJson.Write(authored.Page!.ToJson()));

		var shipped = new Engine_UiTemplateSet();
		shipped.ApplyText(Engine_UiGameTemplates.Text, owner: string.Empty, "the game's templates", shipped: true);
		foreach (uint id in HostBooks)
		{
			AssertThat(shipped.Screens[id].Page is { Pieces.Count: 7 }).OverrideFailureMessage($"screen {id}").IsTrue();
		}

		Engine_UiScreenTemplate patched = Engine_UiTemplateJson.ParseScreen(
			authored.ScreenId, Engine_UiTemplateJson.ParseObject("{\"page\": null}"), authored)!;
		AssertThat(patched.Page is null).IsTrue();
		AssertThat(authored.Page is not null).IsTrue();
	}

	/// <summary>The body's first line starts at the window's top; what hangs below the window scrolls.</summary>
	[TestCase]
	public void TheBodyScrollsWhatHangsBelowTheWindow()
	{
		(float lead, float range) = Engine_UiPageLayout.ScrollOf(214f, -226f, 150f, -100f);
		AssertThat(lead).IsEqual(0f);
		AssertThat(range).IsEqual(0f);

		(lead, range) = Engine_UiPageLayout.ScrollOf(214f, -226f, 150f, -400f);
		AssertThat(lead).IsEqual(0f);
		AssertThat(range).IsEqual(174f);

		(lead, range) = Engine_UiPageLayout.ScrollOf(214f, -226f, 260f, -300f);
		AssertThat(lead).IsEqual(46f);
		AssertThat(range).IsEqual(120f);

		(lead, range) = Engine_UiPageLayout.ScrollOf(214f, -226f, float.MinValue, float.MaxValue);
		AssertThat(range).IsEqual(0f);
	}

	/// <summary>A centred title wider than the text span is drawn smaller about its anchor, never below the floor.</summary>
	[TestCase]
	public void ALongTitleIsKeptOnThePage()
	{
		AssertThat(Engine_UiPageLayout.FitOf(207f, 120f, 294f, 50f, 387f, 1)).IsEqual(1f);
		float fit = Engine_UiPageLayout.FitOf(207f, 7f, 407f, 50f, 387f, 1);
		AssertThat(System.MathF.Abs(fit - 0.785f) < 0.001f).OverrideFailureMessage($"fit {fit}").IsTrue();
		AssertThat(Engine_UiPageLayout.FitOf(207f, -600f, 1014f, 50f, 387f, 1)).IsEqual(Engine_UiPageLayout.MinimumFit);
		AssertThat(Engine_UiPageLayout.FitOf(50f, 50f, 300f, 50f, 387f, 0)).IsEqual(1f);
	}
}
