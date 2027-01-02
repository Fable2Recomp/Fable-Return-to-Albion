using Godot;
using GdUnit4;
using Refii.Titles.Fable2;
using Refii.Ui;
using static GdUnit4.Assertions;

namespace Refii.Tests;

/// <summary>
/// The shared loading-screen fold and vignette (<see cref="Engine_UiLoadingArt"/>) with Fable 3's
/// tables (sub_82308120: main 0x832E15AC / 0x832E15CC, strip 0x832E15EC / 0x832E160C), and the two window
/// rules both titles place it by (<see cref="Engine_UiLoadingArt.Cover"/>, <see cref="Engine_UiLoadingArt.Furniture"/>),
/// pinned to Fable 2's <see cref="GameLoadingScreen"/> at 16:9, 21:9, 4:3 and 16:10.
/// </summary>
[TestSuite]
public sealed class LoadingArtTests
{
	private static readonly Engine_UiLoadingArt.Fold Fable3Fold = new(
		new Rect2(0f, 0f, 1000f, 720f),
		new Rect2(0f, 0f, 0.9765625f, 0.703125f),
		new Rect2(1000f, 0f, 280f, 720f),
		new Rect2(0f, 0.7265625f, 0.703125f, 0.2734375f));

	private static readonly Vector2 Sheet = new(1024f, 1024f);

	[TestCase]
	public void TheFoldCutsTheShippedSheetIntoAThousandAndTwoEightyColumns()
	{
		Engine_UiLoadingArt.Piece main = Engine_UiLoadingArt.Main(Fable3Fold, Sheet, 1f, Vector2.Zero);
		AssertThat(main.Source).IsEqual(new Rect2(0f, 0f, 1000f, 720f));
		AssertThat(main.Screen).IsEqual(new Rect2(0f, 0f, 1000f, 720f));

		Engine_UiLoadingArt.TurnedPiece strip = Engine_UiLoadingArt.Strip(Fable3Fold, Sheet, 1f, Vector2.Zero);
		// Rows 744..1024 of the sheet, columns 0..720, stored on their side.
		AssertThat(strip.Source).IsEqual(new Rect2(0f, 744f, 720f, 280f));
		// Turned about the destination's bottom-left: 720 up the screen, 280 across.
		AssertThat(strip.Origin).IsEqual(new Vector2(1000f, 720f));
		AssertThat(strip.Local).IsEqual(new Rect2(0f, 0f, 720f, 280f));
	}

	[TestCase]
	public void AnUpscaledSheetKeepsTheSameFractions()
	{
		var doubled = new Vector2(2048f, 2048f);
		AssertThat(Engine_UiLoadingArt.Main(Fable3Fold, doubled, 1f, Vector2.Zero).Source).IsEqual(new Rect2(0f, 0f, 2000f, 1440f));
		AssertThat(Engine_UiLoadingArt.Strip(Fable3Fold, doubled, 1f, Vector2.Zero).Source).IsEqual(new Rect2(0f, 1488f, 1440f, 560f));
	}

	/// <summary>The windows the rules are pinned at: 16:9 (two sizes), 21:9 (two), 4:3 (two), 16:10 (two).</summary>
	private static readonly Vector2[] Windows =
	{
		new(1920f, 1080f), new(2560f, 1440f),
		new(2560f, 1080f), new(3440f, 1440f),
		new(1440f, 1080f), new(1024f, 768f),
		new(1920f, 1200f), new(1680f, 1050f),
	};

	/// <summary>The shared rules give Fable 2's own results, bit for bit, at every aspect.</summary>
	[TestCase]
	public void TheSharedRulesAreFable2sRules()
	{
		foreach (Vector2 window in Windows)
		{
			AssertThat(Engine_UiLoadingArt.Cover(window)).IsEqual(GameLoadingScreen.CanvasToWindow(window));
			AssertThat(Engine_UiLoadingArt.Furniture(window)).IsEqual(GameLoadingScreen.FurnitureToWindow(window));
		}
	}

	[TestCase]
	public void SixteenByNineFillsTheWindowAndBothRulesAgree()
	{
		(float scale, Vector2 offset) = Engine_UiLoadingArt.Cover(new Vector2(2560f, 1440f));
		AssertThat(scale).IsEqual(2f);
		AssertThat(offset).IsEqual(Vector2.Zero);
		AssertThat(Engine_UiLoadingArt.Furniture(new Vector2(2560f, 1440f))).IsEqual((2f, Vector2.Zero));
		AssertThat(Engine_UiLoadingArt.Main(Fable3Fold, Sheet, scale, offset).Screen).IsEqual(new Rect2(0f, 0f, 2000f, 1440f));
		Engine_UiLoadingArt.TurnedPiece strip = Engine_UiLoadingArt.Strip(Fable3Fold, Sheet, scale, offset);
		AssertThat(strip.Origin).IsEqual(new Vector2(2000f, 1440f));
		AssertThat(strip.Local).IsEqual(new Rect2(0f, 0f, 1440f, 560f));
	}

	[TestCase]
	public void TwentyOneByNineCoversThePictureAndKeepsTheFurnitureOnScreen()
	{
		var window = new Vector2(3440f, 1440f);
		(float scale, Vector2 offset) = Engine_UiLoadingArt.Cover(window);
		AssertThat(scale).IsEqual(2.6875f);
		AssertThat(offset).IsEqual(new Vector2(0f, -247.5f));
		AssertThat(Engine_UiLoadingArt.Main(Fable3Fold, Sheet, scale, offset).Screen).IsEqual(new Rect2(0f, -247.5f, 2687.5f, 1935f));
		AssertThat(Engine_UiLoadingArt.Strip(Fable3Fold, Sheet, scale, offset).Origin).IsEqual(new Vector2(2687.5f, 1687.5f));

		// The spinner (1120,464)-(1213,563) and the tip's first line at x 65, y 612 under the furniture rule.
		(float furniture, Vector2 at) = Engine_UiLoadingArt.Furniture(window);
		AssertThat(furniture).IsEqual(2f);
		AssertThat(at).IsEqual(new Vector2(440f, 0f));
		AssertThat(Engine_UiLoadingArt.ToWindow(new Rect2(1120f, 464f, 93f, 99f), furniture, at)).IsEqual(new Rect2(2680f, 928f, 186f, 198f));
		AssertThat(Engine_UiLoadingArt.ToWindow(new Rect2(65f, 612f, 0f, 0f), furniture, at).Position).IsEqual(new Vector2(570f, 1224f));
	}

	[TestCase]
	public void FourByThreeCropsTheSidesUnderBothRules()
	{
		var window = new Vector2(1440f, 1080f);
		(float scale, Vector2 offset) = Engine_UiLoadingArt.Cover(window);
		AssertThat(scale).IsEqual(1.5f);
		AssertThat(offset).IsEqual(new Vector2(-240f, 0f));
		AssertThat(Engine_UiLoadingArt.Furniture(window)).IsEqual((1.5f, new Vector2(-240f, 0f)));
		AssertThat(Engine_UiLoadingArt.Main(Fable3Fold, Sheet, scale, offset).Screen).IsEqual(new Rect2(-240f, 0f, 1500f, 1080f));
		Engine_UiLoadingArt.TurnedPiece strip = Engine_UiLoadingArt.Strip(Fable3Fold, Sheet, scale, offset);
		AssertThat(strip.Origin).IsEqual(new Vector2(1260f, 1080f));
		AssertThat(strip.Local).IsEqual(new Rect2(0f, 0f, 1080f, 420f));

		// Canvas x 160..1120 is what shows: the guests' own 4:3 window.
		AssertThat(Engine_UiLoadingArt.ToWindow(new Rect2(160f, 0f, 960f, 720f), scale, offset)).IsEqual(new Rect2(0f, 0f, 1440f, 1080f));
	}

	[TestCase]
	public void FurnitureOverTheWholeCanvasFitsByWidthBelowSixteenByNine()
	{
		// 4:3: the tip's first line (x 65) and the spinner (1120..1213) stay on screen.
		var window = new Vector2(1440f, 1080f);
		(float scale, Vector2 offset) = Engine_UiLoadingArt.Furniture(window, 0f, Engine_UiLoadingArt.CanvasWidth);
		AssertThat(scale).IsEqual(1.125f);
		AssertThat(offset).IsEqual(new Vector2(0f, 135f));
		Rect2 spinner = Engine_UiLoadingArt.ToWindow(new Rect2(1120f, 464f, 93f, 99f), scale, offset);
		AssertThat(spinner.End.X <= window.X).IsTrue();
		AssertThat(Engine_UiLoadingArt.ToWindow(new Rect2(65f, 612f, 0f, 0f), scale, offset).Position.X >= 0f).IsTrue();

		// At 16:9 and wider it is the height-fitted rule.
		foreach (Vector2 wide in new[] { new Vector2(2560f, 1440f), new Vector2(3440f, 1440f), new Vector2(1280f, 720f) })
		{
			AssertThat(Engine_UiLoadingArt.Furniture(wide, 0f, Engine_UiLoadingArt.CanvasWidth))
				.IsEqual(Engine_UiLoadingArt.Furniture(wide));
		}

		// Over the guests' own 4:3 span (160..1120) it is the height-fitted rule at 4:3 too.
		AssertThat(Engine_UiLoadingArt.Furniture(window, 160f, 1120f)).IsEqual(Engine_UiLoadingArt.Furniture(window));
	}

	[TestCase]
	public void SixteenByTenCoversByHeight()
	{
		(float scale, Vector2 offset) = Engine_UiLoadingArt.Cover(new Vector2(1680f, 1050f));
		AssertThat(scale).IsEqual(1050f / 720f);
		AssertThat(offset.Y).IsEqual(0f);
		AssertThat(Engine_UiLoadingArt.Furniture(new Vector2(1680f, 1050f))).IsEqual((scale, offset));
	}

	[TestCase]
	public void OnlyASquareSheetHoldsTheFold()
	{
		AssertThat(Engine_UiLoadingArt.IsFoldable(new Vector2(1024f, 1024f))).IsTrue();
		AssertThat(Engine_UiLoadingArt.IsFoldable(new Vector2(2048f, 2048f))).IsTrue();
		AssertThat(Engine_UiLoadingArt.IsFoldable(new Vector2(1100f, 1000f))).IsTrue();
		AssertThat(Engine_UiLoadingArt.IsFoldable(new Vector2(1280f, 720f))).IsFalse();
		AssertThat(Engine_UiLoadingArt.IsFoldable(new Vector2(1920f, 1080f))).IsFalse();
		AssertThat(Engine_UiLoadingArt.IsFoldable(Vector2.Zero)).IsFalse();
	}

	[TestCase]
	public void AWholeSheetSpansTheCanvas()
	{
		Engine_UiLoadingArt.Piece whole = Engine_UiLoadingArt.Whole(new Vector2(3440f, 1440f), 2.6875f, new Vector2(0f, -247.5f));
		AssertThat(whole.Screen).IsEqual(new Rect2(0f, -247.5f, 3440f, 1935f));
		AssertThat(whole.Source).IsEqual(new Rect2(0f, 0f, 3440f, 1440f));
	}

	[TestCase]
	public void TheVignetteMirrorsOneCornerIntoAllFour()
	{
		Engine_UiLoadingArt.Piece[] corners = Engine_UiLoadingArt.VignetteCorners(new Vector2(2560f, 1440f), 512f, new Vector2(256f, 256f));
		AssertThat(corners.Length).IsEqual(4);
		AssertThat(corners[0]).IsEqual(new Engine_UiLoadingArt.Piece(new Rect2(0f, 0f, 512f, 512f), new Rect2(0f, 0f, 256f, 256f)));
		AssertThat(corners[1]).IsEqual(new Engine_UiLoadingArt.Piece(new Rect2(2048f, 0f, 512f, 512f), new Rect2(256f, 0f, -256f, 256f)));
		AssertThat(corners[2]).IsEqual(new Engine_UiLoadingArt.Piece(new Rect2(0f, 928f, 512f, 512f), new Rect2(0f, 256f, 256f, -256f)));
		AssertThat(corners[3]).IsEqual(new Engine_UiLoadingArt.Piece(new Rect2(2048f, 928f, 512f, 512f), new Rect2(256f, 256f, -256f, -256f)));
	}

	/// <summary>
	/// Fable 2's packing as `GameLoadingScreen` states it today (MainU 0.9766, MainV 0.7031, StripU 0.7031,
	/// StripVMin 0.7266, split at 1000, its cover rule max(W/1280, H/720) centred), fed through the shared
	/// fold, against that file's own draw arithmetic written out: equal at 16:9, 21:9 and 4:3, so moving
	/// Fable 2 onto the shared fold with these constants leaves its picture unchanged.
	/// </summary>
	[TestCase]
	public void Fable2sPackingThroughTheSharedFoldIsItsOwnArithmetic()
	{
		const float mainU = 0.9766f, mainV = 0.7031f, stripU = 0.7031f, stripVMin = 0.7266f, stripVMax = 1.0f;
		const float splitX = 1000f, canvasWidth = 1280f, canvasHeight = 720f;
		var fold = new Engine_UiLoadingArt.Fold(
			new Rect2(0f, 0f, splitX, canvasHeight),
			new Rect2(0f, 0f, mainU, mainV),
			new Rect2(splitX, 0f, canvasWidth - splitX, canvasHeight),
			new Rect2(0f, stripVMin, stripU, stripVMax - stripVMin));

		foreach (Vector2 window in new[] { new Vector2(1920f, 1080f), new Vector2(2560f, 1080f), new Vector2(1440f, 1080f) })
		{
			float scale = Mathf.Max(window.X / canvasWidth, window.Y / canvasHeight);
			var offset = new Vector2((window.X - (canvasWidth * scale)) * 0.5f, (window.Y - (canvasHeight * scale)) * 0.5f);
			foreach (float side in new[] { 1024f, 2048f })
			{
				float width = side, height = side;
				Engine_UiLoadingArt.Piece main = Engine_UiLoadingArt.Main(fold, new Vector2(width, height), scale, offset);
				AssertThat(main.Screen).IsEqual(new Rect2(offset, new Vector2(splitX * scale, canvasHeight * scale)));
				AssertThat(main.Source).IsEqual(new Rect2(0f, 0f, mainU * width, mainV * height));

				Engine_UiLoadingArt.TurnedPiece strip = Engine_UiLoadingArt.Strip(fold, new Vector2(width, height), scale, offset);
				AssertThat(strip.Origin).IsEqual(offset + new Vector2(splitX * scale, canvasHeight * scale));
				AssertThat(strip.Local).IsEqual(new Rect2(0f, 0f, canvasHeight * scale, (canvasWidth - splitX) * scale));
				AssertThat(strip.Source).IsEqual(new Rect2(0f, stripVMin * height, stripU * width, (stripVMax - stripVMin) * height));
			}
		}
	}

	[TestCase]
	public void AStatedQuadsFractionsBecomeTexels()
	{
		// The spinner's frame 8 (column 1, row 1 of 99-texel cells, sub_82308628) on the 1024 sheet.
		const float cell = 99f / 1024f;
		Rect2 source = Engine_UiLoadingArt.Texels(new Rect2(cell, cell, cell, cell), Sheet);
		AssertThat(source).IsEqual(new Rect2(99f, 99f, 99f, 99f));
	}

	[TestCase]
	public void RefiisBoxesStandOverBothTitlesLoadingScreensUnderTheVideos()
	{
		AssertThat(Engine_UiLoadingScreen.Layer).IsEqual(GameLoadingScreen.LayerIndex);
		AssertThat(Engine_UiLoadingScreen.ConsoleLayer).IsGreater(Engine_UiLoadingScreen.Layer);
		// GameVideo's layer.
		AssertThat(Engine_UiLoadingScreen.ConsoleLayer).IsLess(10);
	}

	[TestCase]
	public void TheBackdropFadesWithTheCoverOverAWorldAndIsBlackWithoutOne()
	{
		AssertThat(Engine_UiLoadingArt.BackdropAlpha(0f, worldUnder: true)).IsEqual(0f);
		AssertThat(Engine_UiLoadingArt.BackdropAlpha(0.4f, worldUnder: true)).IsEqual(0.4f);
		AssertThat(Engine_UiLoadingArt.BackdropAlpha(1.5f, worldUnder: true)).IsEqual(1f);
		AssertThat(Engine_UiLoadingArt.BackdropAlpha(0f, worldUnder: false)).IsEqual(1f);
		AssertThat(Engine_UiLoadingArt.BackdropAlpha(0.4f, worldUnder: false)).IsEqual(1f);
	}

	[TestCase]
	public void OnlySixteenByNinePutsTheFurnitureOnThePictureWhereTheGuestPlacedIt()
	{
		AssertThat(Engine_UiLoadingArt.FurnitureOnThePicture(new Vector2(1920f, 1080f), 0f, 1280f)).IsTrue();
		AssertThat(Engine_UiLoadingArt.FurnitureOnThePicture(new Vector2(2560f, 1440f), 0f, 1280f)).IsTrue();
		AssertThat(Engine_UiLoadingArt.FurnitureOnThePicture(new Vector2(2560f, 1080f), 0f, 1280f)).IsFalse();
		AssertThat(Engine_UiLoadingArt.FurnitureOnThePicture(new Vector2(1400f, 1050f), 0f, 1280f)).IsFalse();
		AssertThat(Engine_UiLoadingArt.FurnitureOnThePicture(new Vector2(1680f, 1050f), 0f, 1280f)).IsFalse();
	}

	/// <summary>A save states its "Saving content" screen in the middle of a guest frame and holds that frame until
	/// it is written: a guest frame that was polled once is polled again.</summary>
	[TestCase]
	[RequireGodotRuntime]
	public void TheLoadingScreenIsPolledAgainWhileTheGuestHoldsItsFrame()
	{
		var screen = new GameLoadingScreen();
		((SceneTree)Engine.GetMainLoop()).Root.AddChild(screen);
		try
		{
			var furniture = screen.GetNode<Control>("LoadingLayer/LoadingFurniture");
			Refii.Core.Engine_GuestFrame.Publish(7u);
			for (int poll = 0; poll < 2; ++poll)
			{
				// The guest has no screen up, so every poll that reads it takes this down.
				furniture.Visible = true;
				screen.Poll();
				AssertThat(furniture.Visible).IsFalse();
			}
		}
		finally
		{
			Refii.Core.Engine_GuestFrame.Publish(0u);
			screen.Free();
		}
	}
}
