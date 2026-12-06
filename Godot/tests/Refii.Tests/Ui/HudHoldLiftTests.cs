namespace Refii.Tests.Ui;

using GdUnit4;
using Refii.Ui;
using static GdUnit4.Assertions;

/// <summary>
/// A held piece's trunk is drawn at no less than its authored opacity (Engine_UiHudHold.Lifted), whichever
/// channel brought the fade: Fable 2's HUD clears the stated channel, and the guest's told fade on the health
/// readout arrives as a PLAYED value, which stood over the hold — a hold on `CoopHealth` lit nothing in
/// player two's half or on a joiner's window. Pure.
/// </summary>
[TestSuite]
public class HudHoldLiftTests
{
	[TestCase]
	public void APlayedFadeIsLiftedWhenNothingIsStated()
	{
		AssertThat(Engine_UiHudHold.Lifted(null, 0f, 100f)).IsEqual(100f);
		AssertThat(Engine_UiHudHold.Lifted(null, 35f, 100f)).IsEqual(100f);
	}

	[TestCase]
	public void AStatedFadeIsLiftedOverAnyPlayedValue()
	{
		AssertThat(Engine_UiHudHold.Lifted(20f, 100f, 100f)).IsEqual(100f);
	}

	[TestCase]
	public void NothingBelowAuthoredWritesNothing()
	{
		AssertThat(Engine_UiHudHold.Lifted(null, float.NaN, 100f)).IsNull();
		AssertThat(Engine_UiHudHold.Lifted(null, 100f, 100f)).IsNull();
		AssertThat(Engine_UiHudHold.Lifted(100f, 0f, 100f)).IsNull();
	}
}
