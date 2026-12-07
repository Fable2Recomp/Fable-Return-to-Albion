namespace Refii.Tests.Ui;

using System.Collections.Generic;
using GdUnit4;
using static GdUnit4.Assertions;
using Refii.Host;
using Refii.Ui;
using Refii.Titles.Fable2;

/// <summary>
/// Fable 2's four options categories as options template pages: the rows each states, the values
/// the guest stated (preview) or the pending record holds (open), player two's Game page, and the one
/// highlight rule. Pure model code — no Godot type is built.
/// </summary>
[TestSuite]
public class OptionsPageModelTests
{
	private sealed class QuietSource : Engine_UiSource
	{
		public readonly List<string> Levers = new();

		public override uint PostFrontEndAction(string name)
		{
			Levers.Add(name);
			return 1;
		}
	}

	private const string Pages = "Foreground.Book.Pages.";

	private static readonly HostBridge.OptionSliders Committed = new(true, 0.55f, 1f, 0.5f, 0.9f, 2);

	private static void WithSource(System.Action<QuietSource> body)
	{
		Engine_UiSource before = Engine_UiSource.Current;
		var source = new QuietSource();
		Engine_UiSource.Current = source;
		Engine_UiOptionsPending.Leave();
		Engine_UiPickBoxes.Clear();
		Engine_UiRowWidgets.Clear();
		try
		{
			body(source);
		}
		finally
		{
			Engine_UiSource.Current = before;
			Engine_UiOptionsPending.Leave();
			Engine_UiPickBoxes.Clear();
			Engine_UiRowWidgets.Clear();
		}
	}

	[TestCase]
	public void TheHighlightIsOneRule()
	{
		AssertThat(Engine_UiOptionsPageModel.Strength(2, 2, open: true)).IsEqual(1f);
		AssertThat(Engine_UiOptionsPageModel.Strength(1, 2, open: true)).IsEqual(Engine_UiOptionsPageModel.Dimmed);
		AssertThat(Engine_UiOptionsPageModel.Strength(1, 2, open: false)).IsEqual(1f);
		AssertThat(Engine_UiOptionsPageModel.Dimmed).IsEqual(0.6f);
		AssertThat(Engine_UiOptionsPageModel.WindowStart(3, 4, 5)).IsEqual(0);
		AssertThat(Engine_UiOptionsPageModel.WindowStart(9, 12, 5)).IsEqual(5);
		AssertThat(Engine_UiOptionsPageModel.WindowStart(11, 12, 5)).IsEqual(7);
	}

	[TestCase]
	public void EachCategoryKeepsItsAuthoredPlacements()
	{
		Engine_UiOptionsPageLayout layout = Fable2OptionsPageLayout.Layout;
		AssertThat(layout.LabelY("Controls", 0)).IsEqual(170f);
		AssertThat(layout.ValueY("Controls", 0, Engine_UiOptionsRowKind.Pick)).IsEqual(126f);
		AssertThat(layout.LabelY("Audio", 1)).IsEqual(61f);
		AssertThat(layout.ValueY("Audio", 3, Engine_UiOptionsRowKind.Pick)).IsEqual(-170f);
		AssertThat(layout.X("Audio", 0)).IsEqual(207f);
		AssertThat(layout.CaptionDrop("Audio", 3)).IsEqual(6f);
		AssertThat(layout.CaptionDrop("Game", 0)).IsEqual(0f);
		AssertThat(layout.ValueY("Video", 0, Engine_UiOptionsRowKind.Slider)).IsEqual(-96f);

		// A host page stands on the Game page's spacing.
		AssertThat(layout.LabelY("DynamicSkyAndWeather", 4)).IsEqual(layout.LabelY("Game", 4));
		AssertThat(layout.ValueY("DynamicSkyAndWeather", 4, Engine_UiOptionsRowKind.Pick))
			.IsEqual(layout.ValueY("Game", 4, Engine_UiOptionsRowKind.Pick));
	}

	[TestCase]
	public void TheCategoriesStateTheirRows()
	{
		WithSource(_ =>
		{
			Engine_UiOptionsPageModel game = Engine_UiOptionsPage.Model("Game", Committed, null, open: false, playerTwo: false);
			AssertThat(game.Count).IsEqual(5);
			AssertThat(game.Row(4).Kind).IsEqual(Engine_UiOptionsRowKind.Pick);

			Engine_UiOptionsPageModel controls = Engine_UiOptionsPage.Model("Controls", Committed, null, open: false, playerTwo: false);
			AssertThat(controls.Count).IsEqual(1);

			Engine_UiOptionsPageModel video = Engine_UiOptionsPage.Model("Video", Committed, null, open: false, playerTwo: false);
			AssertThat(video.Count).IsEqual(1);
			AssertThat(video.Row(0).Kind).IsEqual(Engine_UiOptionsRowKind.Slider);
			AssertThat(video.Row(0).Level).IsEqual(0.55f);

			Engine_UiOptionsPageModel audio = Engine_UiOptionsPage.Model("Audio", Committed, null, open: false, playerTwo: false);
			AssertThat(audio.Count).IsEqual(4);
			AssertThat(audio.Row(1).Kind).IsEqual(Engine_UiOptionsRowKind.Slider);
			AssertThat(audio.Row(1).Level).IsEqual(0.5f);
			AssertThat(audio.Row(3).Kind).IsEqual(Engine_UiOptionsRowKind.Pick);

			// A row with no category page of its own previews the Game page; unknown levels leave the pip alone.
			AssertThat(Engine_UiOptionsPage.Model("VideoSettings", Committed, null, false, false).Page).IsEqual("Game");
			AssertThat(float.IsNaN(Engine_UiOptionsPage.Model("Video", default, null, false, false).Row(0).Level)).IsTrue();
		});
	}

	[TestCase]
	public void PlayerTwosGamePageIsTheSubtitleRowAlone()
	{
		WithSource(_ =>
		{
			AssertThat(Engine_UiOptionsPage.Model("Game", Committed, null, open: false, playerTwo: true).Count).IsEqual(1);
			Engine_UiPickBoxes.State(Pages + "Page1.Contents.Options.Subtitles_pickbox.grp.text", 1, "On");
			Engine_UiOptionsPending.Enter("Game", Committed, playerTwo: true);
			Engine_UiOptionsPageModel open = Engine_UiOptionsPage.Model("Game", Committed, null, open: true, playerTwo: true);
			AssertThat(open.Count).IsEqual(1);
			AssertThat(open.Open).IsTrue();
			AssertThat(open.StrengthOf(0)).IsEqual(1f);
		});
	}

	[TestCase]
	public void AnOpenPageShowsItsPendingValuesAndCursor()
	{
		WithSource(_ =>
		{
			Engine_UiOptionsPending.Enter("Audio", Committed);
			Engine_UiOptionsPending.Track(Engine_UiScreenInput.Down);
			Engine_UiOptionsPending.Track(Engine_UiScreenInput.Left);
			Engine_UiOptionsPageModel open = Engine_UiOptionsPage.Model("Audio", Committed, null, open: true, playerTwo: false);
			AssertThat(open.Cursor).IsEqual(1);
			AssertThat(System.Math.Abs(open.Row(1).Level - 0.45f) < 1e-5f).IsTrue();
			AssertThat(open.StrengthOf(0)).IsEqual(Engine_UiOptionsPageModel.Dimmed);
			AssertThat(open.StrengthOf(1)).IsEqual(1f);
		});
	}
}
