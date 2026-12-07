using System.Collections.Generic;

namespace Refii.Titles.Fable2;

using Refii.Ui;

/// <summary>
/// Fable 2's options template: the options book's (`optionsscreen.bgf`) own art, cloned as assets —
/// the heading and label text elements, a pickbox (caption and arrows), a slider (bar and pip) and
/// the A/B prompts — stood at the Game page's spacing on whichever page leaf the category stands on.
/// The book's own copies of those elements are suppressed by the options screen's template
/// (<c>OwnedElsewhere</c> in Fable2UiTemplates).
/// </summary>
/// <remarks>
/// <para>Each category keeps its authored row placements, read off `optionsscreen.bgf` and now the
/// template's (<see cref="Engine_UiOptionsPageLayout.PlacesOf"/>, label height then value height, in the
/// leaf's units): Game's five rows every 85 from label y 180 (`Options` group +85 over its labels at
/// 95..−245, pickboxes 40 under), Controls' invert row at 170 / 126, Video's gamma at −71 / −96 under
/// its calibration image, Audio's rows on x 207 (the others on 208): Sounds 160 / 140, Music 61 / 40, Voice −49 / −69, Speakers −130 / −170 with its caption at the group's y 0 where the cloned Game pickbox authors y 6.
/// Every host page stands on the Game page's spacing (<see cref="Engine_UiOptionsPageLayout.RowTop"/>
/// 180, pitch 85, a pickbox 40 under its label), heading at (207, 279), A at (189, −290), B at (220, −253).</para>
/// <para>The slider pip's travel is the widget's arithmetic, `x = v·440 − 210` in the slider group's
/// units (`sub_82881E38`, `flt_8210177C` / `flt_82101778`), stepped in twentieths (`sub_82881D60`).</para>
/// <para>Shown at full strength: the caption (authored at half opacity, which the widget's
/// `unselected` slide raises to 100), the arrows, the slider group (authored at 50, raised the same
/// way), the prompt glyphs and captions. Never shown: the pickbox and slider selection frame (the
/// `selected` slide's), and the Game page's unused `Edit` caption.</para>
/// </remarks>
public static class Fable2OptionsPageLayout
{
	/// <summary>The four category leaves, in book order: Game, Controls, Video, Audio.</summary>
	public static readonly string[] Leaves =
	{
		"Foreground.Book.Pages.Page1.Contents", "Foreground.Book.Pages.Page2.Contents",
		"Foreground.Book.Pages.Page3.Contents", "Foreground.Book.Pages.Page4.Contents",
	};

	/// <summary>The leaf each guest category stands on. Every host page stands on the Game page's.</summary>
	public static readonly IReadOnlyDictionary<string, int> LeafOf = new Dictionary<string, int>(System.StringComparer.Ordinal)
	{
		["Game"] = 0,
		["Controls"] = 1,
		["Video"] = 2,
		["Audio"] = 3,
	};

	public static readonly Engine_UiOptionsPageLayout Layout = new()
	{
		Slots = 5,
		Leaves = Leaves,
		LeafOf = LeafOf,
		HeadingArt = "OptionName",
		HeadingX = 207f,
		HeadingY = 279f,
		LabelArt = "Subtitles",
		PickArt = "Subtitles_pickbox",
		SliderArt = "slider1",
		AcceptArt = "Learn",
		CancelArt = "Unlearn",
		AcceptText = "Done",
		CancelText = "Cancel",
		AcceptTag = "GUI_ACCEPT",
		CancelTag = "GUI_CANCEL",
		AcceptX = 189f,
		AcceptY = -290f,
		CancelX = 220f,
		CancelY = -253f,
		PickText = "text",
		SliderGroup = "grp",
		SliderPip = "pip",
		PipSpan = 440f,
		PipOrigin = 210f,
		SliderSteps = 20,
		ShownParts = new[] { "grp", "text", "arrowleft", "arrowright", "pip", "bar", "a_button", "y_button", "Done", "Cancel" },
		HiddenParts = new[] { "frame", "Edit" },
		RowX = 208f,
		RowTop = 180f,
		RowPitch = 85f,
		PickDrop = 40f,
		SliderDrop = 20f,
		PlacesOf = new Dictionary<string, Engine_UiOptionsRowPlace[]>(System.StringComparer.Ordinal)
		{
			["Game"] = new Engine_UiOptionsRowPlace[]
			{
				new(208f, 180f, 140f), new(208f, 95f, 55f), new(208f, 10f, -30f), new(208f, -75f, -115f), new(208f, -160f, -200f),
			},
			["Controls"] = new Engine_UiOptionsRowPlace[] { new(208f, 170f, 126f) },
			["Video"] = new Engine_UiOptionsRowPlace[] { new(208f, -71f, -96f) },
			["Audio"] = new Engine_UiOptionsRowPlace[]
			{
				new(207f, 160f, 140f), new(207f, 61f, 40f), new(207f, -49f, -69f), new(207f, -130f, -170f, CaptionDrop: 6f),
			},
		},
	};
}
