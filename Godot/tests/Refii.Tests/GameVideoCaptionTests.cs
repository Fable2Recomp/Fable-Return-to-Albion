namespace Refii.Tests;

using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Refii.Game;
using Refii.Ui;
using static GdUnit4.Assertions;

/// <summary>
/// The guest wraps a movie's caption to 0.8 of its 1280 pixel screen (sub_824F83B0) and stands it on
/// 7/8 of the height (sub_823C1EC0).
/// </summary>
[TestSuite]
public class GameVideoCaptionTests
{
	private const float WidestGuestLine = 1280f * 0.8f;
	private const float LineAdvance = 28f;

	[TestCase(1280f, 720f)]
	[TestCase(3840f, 2160f)]
	[TestCase(3440f, 1440f)]
	[TestCase(1024f, 768f)]
	[TestCase(720f, 1280f)]
	public void TheWidestLineTheGuestLeavesStandsInsideEveryView(float width, float height)
	{
		var view = new Vector2(width, height);
		float drawn = WidestGuestLine * GameVideoCaption.ScaleOn(view);
		Vector2 origin = GameVideoCaption.LineOrigin(view, WidestGuestLine, LineAdvance, 1);

		AssertFloat(origin.X).IsGreaterEqual(width * 0.0999f);
		AssertFloat(origin.X + drawn).IsLessEqual(width * 0.9001f);
	}

	[TestCase]
	public void TheLastLineStandsOnSevenEighthsAndTheOthersAboveIt()
	{
		var view = new Vector2(1280f, 720f);
		AssertFloat(GameVideoCaption.LineOrigin(view, 100f, LineAdvance, 1).Y).IsEqualApprox(630f - 28f, 0.01f);
		AssertFloat(GameVideoCaption.LineOrigin(view, 100f, LineAdvance, 2).Y).IsEqualApprox(630f - 56f, 0.01f);
	}

	/// <summary>The font library can load after the caption is stated: the standing caption is drawn once it has.</summary>
	[TestCase]
	[RequireGodotRuntime]
	public async Task AStandingCaptionIsDrawnAgainWhenItsFontArrives()
	{
		var tree = (SceneTree)Engine.GetMainLoop();
		var caption = new GameVideoCaption();
		int draws = 0;
		caption.Draw += () => ++draws;
		tree.Root.AddChild(caption);
		try
		{
			caption.SetCaption(" ", null);
			await Settle(tree);
			int withoutFont = draws;

			caption.SetCaption(" ", null);
			await Settle(tree);
			AssertThat(draws).IsEqual(withoutFont);

			var font = new UiFont(
				BitmapGlyphRectTests.Fable2Font(8, 8, lineHeight: 7, u0: 0f, v0: 0f, u1: 1f, v1: 1f, drawWidth: 8),
				new PlaceholderTexture2D());
			caption.SetCaption(" ", font);
			await Settle(tree);
			AssertThat(draws).IsEqual(withoutFont + 1);
		}
		finally
		{
			caption.Free();
		}
	}

	private static async Task Settle(SceneTree tree)
	{
		await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
		await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
	}
}
