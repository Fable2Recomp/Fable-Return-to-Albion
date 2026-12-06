namespace Refii.Tests.Ui;

using GdUnit4;
using Refii.Titles.Fable2;
using Refii.Ui;
using Godot;
using static GdUnit4.Assertions;

/// <summary>
/// What the HUD view's report calls on screen (Engine_HudOnScreen): a standing node with every mesh culled
/// at opacity 0 is NOT on screen — player two's health readout under the guest's timed fade read
/// `[hud p2] visible … group.PlayerHealth.PlayerHealth` while nothing of it was drawn — and player two's
/// view draws player one's readout keyed to player two's (`CoopHealth`), so it fades and is held as that
/// one is. Pure.
/// </summary>
[TestSuite]
public class HudOnScreenTests
{
	[TestCase]
	public void AStandingPieceWithEveryMeshFadedIsNotOnScreen()
	{
		AssertThat(Engine_HudOnScreen.Shows(true, 6, 0)).IsFalse();
		AssertThat(Engine_HudOnScreen.FadedOut(true, 6, 0)).IsTrue();
	}

	[TestCase]
	public void OneLitMeshPutsItOnScreen()
	{
		AssertThat(Engine_HudOnScreen.Shows(true, 6, 1)).IsTrue();
		AssertThat(Engine_HudOnScreen.FadedOut(true, 6, 1)).IsFalse();
	}

	[TestCase]
	public void AHiddenNodeIsOffWhateverItsMeshes()
	{
		AssertThat(Engine_HudOnScreen.Shows(false, 6, 6)).IsFalse();
		AssertThat(Engine_HudOnScreen.FadedOut(false, 6, 0)).IsFalse();
	}

	[TestCase]
	public void APieceWithNoBoundMeshIsItsNodesWord()
	{
		AssertThat(Engine_HudOnScreen.Shows(true, 0, 0)).IsTrue();
		AssertThat(Engine_HudOnScreen.Shows(false, 0, 0)).IsFalse();
		AssertThat(Engine_HudOnScreen.FadedOut(true, 0, 0)).IsFalse();
	}

	/// <summary>
	/// The quest box's title after its box went down: the binding culls the label (layers 0) and skips the
	/// opacity write, so the label still holds its string, its mesh and a full or unset opacity. It is not
	/// drawn — counted as drawn, the box's rounded panel stayed fitted round it, empty, at the top of the screen.
	/// </summary>
	[TestCase]
	public void ACulledLabelIsNotDrawnWhateverItsOpacityHolds()
	{
		AssertThat(Engine_HudOnScreen.TextDrawn(true, 0u, null)).IsFalse();
		AssertThat(Engine_HudOnScreen.TextDrawn(true, 0u, 1f)).IsFalse();
	}

	[TestCase]
	public void ALabelIsDrawnWhenVisibleUnculledAndNotFadedOut()
	{
		AssertThat(Engine_HudOnScreen.TextDrawn(true, 1u, null)).IsTrue();
		AssertThat(Engine_HudOnScreen.TextDrawn(true, 1u, 1f)).IsTrue();
		AssertThat(Engine_HudOnScreen.TextDrawn(true, 1u, 0.05f)).IsTrue();
		AssertThat(Engine_HudOnScreen.TextDrawn(true, 1u, 0.04f)).IsFalse();
		AssertThat(Engine_HudOnScreen.TextDrawn(false, 1u, 1f)).IsFalse();
	}

	[TestCase]
	public void PlayerTwosViewDrawsPlayerOnesReadoutKeyedToTheirOwn()
	{
		var one = new Engine_HudLayout.Piece("group.PlayerHealth.PlayerHealth", "PlayerHealth",
			new Engine_HudLayout.Anchor(0f, 0f), Vector2.Zero);
		AssertThat(Fable2HudLayout.Instance.OwnerOf(one)).IsEqual(Engine_UiSeats.Seat.PlayerOne);
		AssertThat(Fable2HudLayout.Instance.PlayerTwoSourceId(one.Id)).IsEqual("group.CoopHealth.CoopHealth");
		AssertThat(Fable2HudLayout.Instance.PlayerOneIdOf("group.CoopHealth.CoopHealth")).IsEqual(one.Id);
	}
}
