namespace Refii.Tests.Titles;

using GdUnit4;
using static GdUnit4.Assertions;
using Refii.Titles.Fable3;

/// <summary>
/// Fable 3's GUI sticks as its input map makes them (Fable3GuiStick): the radial dead zone of 0.3, the rescale
/// past it, each part clamped, y turned up and the pair kept to length 1; and the lever they are stated on.
/// </summary>
[TestSuite]
public class Fable3GuiStickTests
{
	[TestCase]
	public void InsideTheDeadZoneIsRest()
	{
		AssertThat(Fable3GuiStick.Map(0, 0) == (0f, 0f)).IsTrue();
		// 0.29 of full throw on one axis, and 0.2 / 0.2 (|v|² = 0.08) on both: under 0.09.
		AssertThat(Fable3GuiStick.Map(9502, 0) == (0f, 0f)).IsTrue();
		AssertThat(Fable3GuiStick.Map(6553, -6553) == (0f, 0f)).IsTrue();
	}

	[TestCase]
	public void FullThrowIsOneWithYUp()
	{
		(float x, float y) = Fable3GuiStick.Map(32767, 0);
		AssertThat(x).IsEqualApprox(1f, 1e-5f);
		AssertThat(y).IsEqualApprox(0f, 1e-5f);
		(x, y) = Fable3GuiStick.Map(0, 32767);
		AssertThat(x).IsEqualApprox(0f, 1e-5f);
		AssertThat(y).IsEqualApprox(1f, 1e-5f);
		(x, y) = Fable3GuiStick.Map(-32768, -32768);
		// The diagonal past length 1 is scaled back to it.
		AssertThat(x).IsEqualApprox(-0.70710677f, 1e-4f);
		AssertThat(y).IsEqualApprox(-0.70710677f, 1e-4f);
	}

	[TestCase]
	public void PastTheDeadZoneTheThrowIsRescaled()
	{
		// Half throw on y: (0.5 - 0.3) * 1.4285715 = 0.2857.
		(float x, float y) = Fable3GuiStick.Map(0, 16384);
		AssertThat(x).IsEqualApprox(0f, 1e-5f);
		AssertThat(y).IsEqualApprox(0.28575f, 1e-3f);
	}

	[TestCase]
	public void TheLeverCarriesTheStickToAThousandth()
	{
		AssertThat(Fable3GuiStick.Rounded(0.123456f)).IsEqual(0.123f);
		AssertThat(Fable3GuiStick.Rounded(-0.0001f)).IsEqual(0f);
		AssertThat(Fable3GuiStick.Lever(Fable3GuiStick.Movement, 0f, -1f)).IsEqual("interaction-stick:1:26:0:-1");
		AssertThat(Fable3GuiStick.Lever(Fable3GuiStick.Scrolling, 0.25f, 0.5f, Fable3ActingPlayer.Two))
			.IsEqual("interaction-stick:2:27:0.25:0.5");
	}
}
