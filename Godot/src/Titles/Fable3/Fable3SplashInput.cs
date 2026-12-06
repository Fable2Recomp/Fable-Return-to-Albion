namespace Refii.Titles.Fable3;

/// <summary>
/// The "Press START" splash's START as a Godot lever (Fable3/src/hooks/src/splash_screen.cpp): the
/// Startup state's input handler (TU3 sub_82319AB8 / disc sub_82313128) accepts START on its RELEASE
/// (record type 15, button 5) for the pad that released it, which becomes the playing profile's pad. So
/// while <see cref="Fable3Splash"/> stands, each guest pad's START going up — the keys bound onto START
/// folded in — posts `splash-start:&lt;pad&gt;`, run through that handler; the pad's own START release no
/// longer accepts there. Pure, so the tests run it.
/// </summary>
public static class Fable3SplashInput
{
	/// <summary>XInput's START.</summary>
	public const uint Start = 0x0010u;

	private static readonly uint[] Was = new uint[4];

	/// <summary>The lever for guest pad <paramref name="pad"/>'s buttons going from <paramref name="was"/> to <paramref name="now"/>, or null.</summary>
	public static string? Lever(int pad, uint was, uint now, bool splashUp) =>
		splashUp && (was & Start) != 0u && (now & Start) == 0u
			? "splash-start:" + pad.ToString(System.Globalization.CultureInfo.InvariantCulture)
			: null;

	/// <summary>One published state of guest pad <paramref name="pad"/> (0-based) with <paramref name="buttons"/> down.</summary>
	public static void Drive(int pad, uint buttons, bool splashUp, System.Action<string> post)
	{
		if (pad < 0 || pad >= Was.Length)
		{
			return;
		}

		if (Lever(pad, Was[pad], buttons, splashUp) is { } lever)
		{
			post(lever);
		}

		Was[pad] = buttons;
	}
}
