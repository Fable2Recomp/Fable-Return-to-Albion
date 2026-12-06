namespace Refii.Titles.Fable3;

using System;
using System.Globalization;

/// <summary>
/// THE GUI STICKS AS FABLE 3'S INPUT MAP MAKES THEM: GAME_ACTION_GUI_MOVEMENT (26) from the left stick and
/// GAME_ACTION_GUI_SCROLLING (27) from the right (globals records #1549355a / #72780540, InputType 4 / 5),
/// the values the interaction mode's list, the shop's weapon page and the rug placer test (+4 x, +8 y).
/// The guest's own steps, TU3 / disc:
/// <list type="number">
/// <item>The pad read (sub_82280E70 / sub_82282C70): x = LX / 32767, y = -LY / 32767 (`neg r5,r7`
/// 0x82280F18 / 0x82282D18; the scale flt_820743A8 / flt_8207429C = 3.0518509e-05).</item>
/// <item>The radial dead zone (sub_82280D10 / sub_82282B10): |v|² under 0.09 (flt_832E8D0C / flt_832A825C)
/// is (0, 0); else (|v| - 0.3) × 1.4285715 along v (flt_8206CBF4 / flt_8206CBA0, flt_82074300 /
/// flt_820741E0), each part clamped to [-1, 1].</item>
/// <item>The input type's value (NControlSystem__CInputTypeXboxPadRightStickEvent_vf4 0x82C1EBF8 /
/// 0x82BE92D0, both sticks'): y × -1 (flt_82070520 / flt_82070544), and the pair scaled back to length 1
/// when it is longer.</item>
/// </list>
/// So x is right and y up, each in [-1, 1]. The values are posted rounded to 0.001: every consumer's
/// threshold is 0.35 or more (the weapon page ±0.35, the list and the rug ±0.5, the stick direction 0.6).
/// The lever is `interaction-stick:&lt;p&gt;:&lt;26|27&gt;:&lt;x&gt;:&lt;y&gt;` (interaction_mode_input.cpp hands
/// it to the interaction mode once a pass of the input map while it is off centre, and once at rest).
/// Pure — no Godot type — so the tests drive it.
/// </summary>
public static class Fable3GuiStick
{
	/// <summary>GAME_ACTION_GUI_MOVEMENT (the left stick) and GAME_ACTION_GUI_SCROLLING (the right).</summary>
	public const int Movement = 26, Scrolling = 27;

	/// <summary>The pad read's scale, 1 / 32767.</summary>
	public const float RawScale = 3.0518509e-05f;

	/// <summary>The dead zone: |v|² under this is rest; the zone's radius and the rescale past it.</summary>
	public const float DeadZoneSquared = 0.09f, DeadZone = 0.3f, Rescale = 1.4285715f;

	/// <summary>
	/// The stick at (<paramref name="rawX"/>, <paramref name="rawY"/>) — the pad's thumb as it is published
	/// to the guest, XInput's -32768..32767 with y up — as the input map makes it: x right, y up.
	/// </summary>
	public static (float X, float Y) Map(int rawX, int rawY)
	{
		float x = rawX * RawScale;
		float y = -rawY * RawScale;
		if ((x * x) + (y * y) < DeadZoneSquared)
		{
			return (0f, 0f);
		}

		float length = MathF.Sqrt((x * x) + (y * y));
		float scale = (length - DeadZone) * Rescale / length;
		x = Math.Clamp(x * scale, -1f, 1f);
		y = -Math.Clamp(y * scale, -1f, 1f);
		float mapped = MathF.Sqrt((x * x) + (y * y));
		if (mapped > 1f)
		{
			x /= mapped;
			y /= mapped;
		}

		return (x, y);
	}

	/// <summary><paramref name="value"/> as the lever carries it: to 0.001, no negative zero.</summary>
	public static float Rounded(float value)
	{
		float rounded = MathF.Round(value * 1000f) / 1000f;
		return rounded == 0f ? 0f : rounded;
	}

	/// <summary>`interaction-stick:&lt;p&gt;:&lt;code&gt;:&lt;x&gt;:&lt;y&gt;` for <paramref name="player"/>.</summary>
	public static string Lever(int code, float x, float y, int player = Fable3ActingPlayer.One) =>
		"interaction-stick:" + Fable3ActingPlayer.Field(player) + ":" + code.ToString(CultureInfo.InvariantCulture) +
		":" + x.ToString("0.###", CultureInfo.InvariantCulture) + ":" + y.ToString("0.###", CultureInfo.InvariantCulture);
}
