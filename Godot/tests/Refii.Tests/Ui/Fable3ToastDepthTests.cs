namespace Refii.Tests.Ui;

using GdUnit4;
using Refii.Titles.Fable3;
using static GdUnit4.Assertions;

/// <summary>
/// Fable 3's toast stands inside its canvas camera's clip range (Fable3Canvas.InView): the camera sits at
/// Z 100 looking down -Z with a far plane of 500, so Fable 2's toast depth (9000, in front of ITS camera at
/// 10000) put Fable 3's toast behind the camera and nothing was drawn. Pure.
/// </summary>
[TestSuite]
public class Fable3ToastDepthTests
{
	[TestCase]
	public void TheToastAndItsTextAreInFrontOfTheCanvasCamera()
	{
		// The panel at the mount's depth, the icon and text one unit nearer (Engine_AchievementToast.Layout).
		AssertThat(Fable3Canvas.InView(Refii.Game.GameAchievementOverlay.ToastDepth)).IsTrue();
		AssertThat(Fable3Canvas.InView(Refii.Game.GameAchievementOverlay.ToastDepth + 1f)).IsTrue();
	}

	[TestCase]
	public void FableTwosToastDepthIsBehindThisCamera()
	{
		AssertThat(Fable3Canvas.InView(9000f)).IsFalse();
	}

	[TestCase]
	public void TheClipRangeIsTheCamerasNearAndFarPlanes()
	{
		AssertThat(Fable3Canvas.InView(Fable3Canvas.CameraZ)).IsFalse();
		AssertThat(Fable3Canvas.InView(Fable3Canvas.CameraZ - Fable3Canvas.CameraFar)).IsFalse();
		AssertThat(Fable3Canvas.InView(1f)).IsTrue();
		AssertThat(Fable3Canvas.InView(-399f)).IsTrue();
	}
}
