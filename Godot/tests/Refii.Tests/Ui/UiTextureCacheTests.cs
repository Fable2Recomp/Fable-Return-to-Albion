namespace Refii.Tests.Ui;

using System;
using System.Collections.Generic;
using GdUnit4;
using static GdUnit4.Assertions;
using Refii.Titles.Fable2;
using Refii.Ui;

/// <summary>Which UI textures are decoded ahead and which are let go at an area change (<see cref="Engine_UiTextureCache"/>).</summary>
[TestSuite]
public class UiTextureCacheTests
{
	/// <summary>The load cover warms the small art; the full-size pictures wait until they are shown.</summary>
	[TestCase]
	public void OnlySmallArtIsWarmed()
	{
		AssertThat(GameUi.WarmsForHud("art\\gui\\wheelicons\\items\\icon_gift.tex")).IsTrue();
		AssertThat(GameUi.WarmsForHud("Art\\GUI\\hud\\hud_01.tex")).IsTrue();
		foreach (string path in new[]
		{
			"art\\gui\\loadingscreens\\loading_global.tex", "Art\\GUI\\WorldMap\\uncharted\\a.tex",
			"art\\gui\\minimaps\\bowerstone.tex", "art\\gui\\questscreenshots\\a.tex",
			"art\\gui\\prototypetextures\\prototype_01.tex", "art\\gui\\frontend\\textures\\fe_f2logo.tex",
			"art\\characters\\a.tex",
		})
		{
			AssertThat(GameUi.WarmsForHud(path)).OverrideFailureMessage(path).IsFalse();
		}
	}

	/// <summary>A picture asked for since the last area change stays, an older one goes, small art always stays.</summary>
	[TestCase]
	public void AnAreaChangeLetsGoOfPicturesNoLongerShown()
	{
		string[] held =
		{
			"art/gui/loadingscreens/old.tex", "art/gui/loadingscreens/current.tex",
			"art/gui/worldmap/old.tex", "art/gui/wheelicons/icon.tex",
		};
		var asked = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Art/GUI/loadingscreens/current.tex" };
		AssertThat(string.Join(" ", Engine_UiTextureCache.Unasked(held, asked)))
			.IsEqual("art/gui/loadingscreens/old.tex art/gui/worldmap/old.tex");
	}
}
