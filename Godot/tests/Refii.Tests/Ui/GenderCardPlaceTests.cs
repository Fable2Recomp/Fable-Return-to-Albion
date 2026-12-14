namespace Refii.Tests.Ui;

using GdUnit4;
using static GdUnit4.Assertions;
using Refii.Titles.Fable2;

/// <summary>
/// The new-game gender card's places are the template's, at frontendmainmenu.bgf's numbers: the panel at
/// `Layer.choosecard` (0, 0, -30), the tint at `choosecard.Background` (0, 0, -3) scaled 20. Run C drew the
/// panel at Godot (0, 0, 30) and the boy card at (-168, 0, 26). Pure data — no Godot node is built.
/// </summary>
[TestSuite]
public class GenderCardPlaceTests
{
	[TestCase]
	public void ThePanelStandsWhereTheFilePutsTheGroup()
	{
		Godot.Transform3D place = Engine_FrontEndCardChoice.Place;
		AssertThat(place.Origin.X).IsEqual(0f);
		AssertThat(place.Origin.Y).IsEqual(0f);
		AssertThat(place.Origin.Z).IsEqual(30f);
		AssertThat(place.Basis == Godot.Basis.Identity).IsTrue();

		// The boy's resting card in the panel lands where the run measured it.
		Engine_FrontEndCardChoice.Pose boy = Engine_FrontEndCardChoice.Poses[0, 0];
		AssertThat(place.Origin.Z + boy.Z).IsEqual(26f);
	}

	[TestCase]
	public void TheTintIsTheFilesTwentyTimesQuadInFrontOfTheCards()
	{
		Godot.Transform3D tint = Engine_FrontEndCardChoice.TintPose;
		AssertThat(tint.Basis.Scale.X).IsEqual(20f);
		AssertThat(tint.Basis.Scale.Y).IsEqual(20f);
		AssertThat(tint.Basis.Scale.Z).IsEqual(1f);
		AssertThat(tint.Origin.Z).IsEqual(3f);
	}
}
