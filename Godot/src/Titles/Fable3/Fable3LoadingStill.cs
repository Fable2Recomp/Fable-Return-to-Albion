namespace Refii.Titles.Fable3;

using System.Globalization;
using Refii.Ui;

/// <summary>
/// Whether Fable 3's loading screen shows a still of the last frame instead of its named sheet: the
/// byte ls+0x1A5 as its constructor stores it.
/// </summary>
/// <remarks>
/// `@LoadingScreen.Still(screen, still)` (Fable3/src/hooks/src/loading_screen_scene.cpp) is posted once
/// per screen, when its create returns. The constructor (TU3 0x82304DAC `stb r25,0x1A5`, disc
/// sub_823002F0 0x82300494 `stb r24,0x1A5`) stores the value the create took from sub_8230CB30 (disc
/// sub_82308160): 1 for kind 9, 1 for kind 10 when the game's byte *(*(dword_83597034+12)+186) is set,
/// else 0. A screen with it set draws one whole quad of `Art\GUI\Persistant\Screenshot.tex`
/// (dword_83598E14, a frame capture) over (0,0)-(1280,720), table 0x832E158C, and no vignette
/// (sub_82308120's first branch, disc sub_823037A0). Only the latest screen is kept: the manager has one.
/// </remarks>
public static class Fable3LoadingStill
{
	private static (uint Screen, bool Still) _latest;

	/// <summary>`@LoadingScreen.Still`: the latest screen's byte.</summary>
	public static void Stated(Engine_UiModel.GuiNativeCall call)
	{
		if (uint.TryParse(call.Argument(0).Text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint screen) &&
			screen != 0u)
		{
			_latest = (screen, call.Argument(1).Boolean);
		}
	}

	/// <summary>Whether <paramref name="screen"/> stated ls+0x1A5 set.</summary>
	public static bool For(uint screen) => screen != 0u && _latest.Screen == screen && _latest.Still;
}
