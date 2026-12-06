namespace Refii.Tests.Titles;

using GdUnit4;
using static GdUnit4.Assertions;
using Refii.Titles.Fable3;
using Refii.Ui;

/// <summary>
/// Fable 3's ls+0x1A5 statement (Fable3LoadingStill): `@LoadingScreen.Still(screen, still)` answers for
/// that screen only, and the latest screen replaces the one before.
/// </summary>
[TestSuite]
public class Fable3LoadingStillTests
{
	private static Engine_UiModel.GuiNativeCall Still(string screen, bool still) =>
		new("@LoadingScreen.Still", new[]
		{
			new Engine_UiModel.GuiNativeArgument(Engine_UiModel.GuiNativeArgumentKind.String, screen),
			new Engine_UiModel.GuiNativeArgument(Engine_UiModel.GuiNativeArgumentKind.Boolean, still ? "1" : "0"),
		});

	[TestCase]
	public void AStatedScreenAnswersForItselfOnly()
	{
		Fable3LoadingStill.Stated(Still("4A001230", true));
		AssertThat(Fable3LoadingStill.For(0x4A001230u)).IsTrue();
		AssertThat(Fable3LoadingStill.For(0x4A001240u)).IsFalse();
		AssertThat(Fable3LoadingStill.For(0u)).IsFalse();
	}

	[TestCase]
	public void TheNextScreenReplacesTheLast()
	{
		Fable3LoadingStill.Stated(Still("4A001230", true));
		Fable3LoadingStill.Stated(Still("4A001240", false));
		AssertThat(Fable3LoadingStill.For(0x4A001230u)).IsFalse();
		AssertThat(Fable3LoadingStill.For(0x4A001240u)).IsFalse();

		// A malformed screen is ignored.
		Fable3LoadingStill.Stated(Still("", true));
		AssertThat(Fable3LoadingStill.For(0x4A001240u)).IsFalse();
	}
}
