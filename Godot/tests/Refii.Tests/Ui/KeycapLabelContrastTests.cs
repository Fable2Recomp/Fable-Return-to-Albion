namespace Refii.Tests.Ui;

using GdUnit4;
using Refii.Ui;
using static GdUnit4.Assertions;

/// <summary>
/// A keycap's label is drawn from the font's 720p coverage atlas magnified into a 128-pixel cap. It takes the text
/// shader's rule for magnified text (Engine_UiKeyGlyphs.LabelCoverage): the coverage is re-contrasted about its half
/// point by the magnification, capped at 8, so a stroke is solid and its edge one drawn pixel wide; at or below 1:1 the
/// shipped coverage stands. Pure.
/// </summary>
[TestSuite]
public class KeycapLabelContrastTests
{
	[TestCase]
	public void AtOrBelowOneToOneTheShippedCoverageStands()
	{
		AssertThat(Engine_UiKeyGlyphs.LabelCoverage(0.3f, 1f)).IsEqual(0.3f);
		AssertThat(Engine_UiKeyGlyphs.LabelCoverage(0.7f, 0.5f)).IsEqual(0.7f);
	}

	[TestCase]
	public void MagnifiedAStrokeIsSolidAndItsFringeGoes()
	{
		// A 4.5x label: the bilinear read inside a stem (0.75) is solid, the fringe beside it (0.3) is gone.
		AssertThat(Engine_UiKeyGlyphs.LabelCoverage(0.75f, 4.5f)).IsEqual(1f);
		AssertThat(Engine_UiKeyGlyphs.LabelCoverage(0.3f, 4.5f)).IsEqual(0f);

		// The half point stays where it is: the stroke keeps its width.
		AssertThat(Engine_UiKeyGlyphs.LabelCoverage(0.5f, 4.5f)).IsEqualApprox(0.5f, 0.0001f);
	}

	[TestCase]
	public void TheContrastIsCappedAtEight()
	{
		AssertThat(Engine_UiKeyGlyphs.LabelCoverage(0.55f, 20f)).IsEqualApprox(Engine_UiKeyGlyphs.LabelCoverage(0.55f, 8f), 0.0001f);
		AssertThat(Engine_UiKeyGlyphs.LabelCoverage(0.55f, 8f)).IsEqualApprox(0.9f, 0.0001f);
	}
}
