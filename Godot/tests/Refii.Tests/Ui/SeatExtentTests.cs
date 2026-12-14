namespace Refii.Tests.Ui;

using GdUnit4;
using Godot;
using Refii.Ui;
using static GdUnit4.Assertions;

/// <summary>
/// A HALF NEVER DRAWS BELOW THE CONSOLE'S DENSITY, NOR SHORTER THAN THREE QUARTERS OF THE DESIGN (A14, SS-07). A
/// stacked half is wider than 4:3, so its own canvas extent keeps the 720-unit design height in half the window's
/// height; the seat's extent shrinks so the half draws at one pixel per console unit (or the whole window's density,
/// when that is less), down to <see cref="Engine_HudLayout.SeatMinimumHeight"/> units. A side-by-side half is at the
/// authored box's width already and keeps its extent. Pure.
/// </summary>
[TestSuite]
public class SeatExtentTests
{
	private static float Density(Vector2 seat, Vector2 window) => seat.Y / Engine_HudLayout.SeatExtent(seat, window).Y;

	[TestCase]
	public void AStackedHalfAt1080pDrawsAtTheConsolesDensity()
	{
		var window = new Vector2(1920f, 1080f);
		var half = new Vector2(1920f, 540f);
		AssertThat(Density(half, window)).IsEqualApprox(Engine_UiSceneBuilder.PixelsPerUnit, 0.0001f);
		Vector2 own = Engine_HudLayout.CanvasExtent(half);
		Vector2 seat = Engine_HudLayout.SeatExtent(half, window);
		AssertThat(seat.X / seat.Y).IsEqualApprox(own.X / own.Y, 0.0001f);
		AssertThat(seat.Y * Engine_UiSceneBuilder.PixelsPerUnit).IsEqualApprox(Engine_HudLayout.SeatMinimumHeight, 0.01f);
	}

	[TestCase]
	public void HalvesAlreadyDenseEnoughOrAtTheBoxsWidthAreUntouched()
	{
		foreach ((Vector2 half, Vector2 window) in new[]
		{
			(new Vector2(2560f, 720f), new Vector2(2560f, 1440f)),  // stacked 1440p
			(new Vector2(3440f, 720f), new Vector2(3440f, 1440f)),  // stacked 21:9 1440p
			(new Vector2(1280f, 1440f), new Vector2(2560f, 1440f)), // side by side 1440p
			(new Vector2(960f, 1080f), new Vector2(1920f, 1080f)),  // side by side 1080p
			(new Vector2(640f, 720f), new Vector2(1280f, 720f)),    // side by side 720p: the 4:3 box's width
		})
		{
			AssertThat(Engine_HudLayout.SeatExtent(half, window)).IsEqual(Engine_HudLayout.CanvasExtent(half));
		}
	}

	[TestCase]
	public void AShortHalfKeepsThreeQuartersOfTheDesignHeight()
	{
		foreach ((Vector2 half, Vector2 window) in new[]
		{
			(new Vector2(1280f, 360f), new Vector2(1280f, 720f)),   // stacked 720p
			(new Vector2(1024f, 384f), new Vector2(1024f, 768f)),   // stacked 4:3
		})
		{
			Vector2 seat = Engine_HudLayout.SeatExtent(half, window);
			AssertThat(seat.Y * Engine_UiSceneBuilder.PixelsPerUnit).IsEqualApprox(Engine_HudLayout.SeatMinimumHeight, 0.01f);
			AssertThat(Density(half, window) > half.Y / Engine_HudLayout.CanvasExtent(half).Y).IsTrue();
		}
	}

	[TestCase]
	public void AHalfIsNeverDenserThanTheWholeWindow()
	{
		var window = new Vector2(640f, 480f);
		var half = new Vector2(640f, 240f);
		float whole = window.Y / Engine_HudLayout.CanvasExtent(window).Y;
		AssertThat(Density(half, window) <= whole + 0.0001f).IsTrue();
	}

	[TestCase]
	public void TheSeatFrameTakesTheShrunkExtentAndPiecesStayAtFullSize()
	{
		Refii.Core.Engine_Views.SetStacked(true);
		try
		{
			var window = new Vector2(1920f, 1080f);
			Engine_UiSeats.Frame frame = Engine_UiSeats.Of(window, Engine_UiSeats.Seat.PlayerTwo);
			AssertThat(frame.Extent).IsEqual(Engine_HudLayout.SeatExtent(new Vector2(1920f, 540f), window));
			AssertThat(frame.UnitsPerPixel).IsEqualApprox(1f / Engine_UiSceneBuilder.PixelsPerUnit, 0.0001f);
			AssertThat(Engine_HudLayout.Scale(frame.Extent)).IsEqual(1f);
		}
		finally
		{
			Refii.Core.Engine_Views.SetStacked(false);
		}
	}
}
