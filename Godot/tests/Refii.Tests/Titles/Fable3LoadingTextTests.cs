namespace Refii.Tests.Titles;

using System.Collections.Generic;
using System.Globalization;
using GdUnit4;
using static GdUnit4.Assertions;
using Refii.Titles.Fable3;
using Refii.Ui;

/// <summary>
/// Fable 3's loading-screen text model (Fable3LoadingText): `@LoadingScreen.Text` replaces one
/// group's lines, a count of 0 empties it, a screen change forgets the old screen, and the log
/// speaks once per change of words, not per step of the guest's alpha ramp.
/// </summary>
[TestSuite]
public class Fable3LoadingTextTests
{
	private readonly List<string> _log = new();

	private static Engine_UiModel.GuiNativeArgument S(string text) =>
		new(Engine_UiModel.GuiNativeArgumentKind.String, text);

	private static Engine_UiModel.GuiNativeArgument N(float value) =>
		new(Engine_UiModel.GuiNativeArgumentKind.Number, value.ToString(CultureInfo.InvariantCulture));

	private static Engine_UiModel.GuiNativeArgument B(bool value) =>
		new(Engine_UiModel.GuiNativeArgumentKind.Boolean, value ? "1" : "0");

	private static Engine_UiModel.GuiNativeCall Text(uint screen, int group,
		params (string Text, float X, float Y, uint Bgra, int H, int V, bool Outline, uint Font)[] lines)
	{
		var arguments = new List<Engine_UiModel.GuiNativeArgument>
		{
			S(screen.ToString("X8", CultureInfo.InvariantCulture)), N(group), N(lines.Length),
		};
		foreach (var line in lines)
		{
			arguments.Add(S(line.Text));
			arguments.Add(N(line.X));
			arguments.Add(N(line.Y));
			arguments.Add(S(line.Bgra.ToString("X8", CultureInfo.InvariantCulture)));
			arguments.Add(N(line.H));
			arguments.Add(N(line.V));
			arguments.Add(B(line.Outline));
			arguments.Add(S(line.Font.ToString("X8", CultureInfo.InvariantCulture)));
		}

		return new Engine_UiModel.GuiNativeCall("@LoadingScreen.Text", arguments);
	}

	[BeforeTest]
	public void Reset()
	{
		_log.Clear();
		Fable3LoadingText.Log = _log.Add;
		Fable3LoadingText.Keep(0u);
	}

	[TestCase]
	public void AStatementIsTheGroupsLinesAsStated()
	{
		// The tip header's bytes {111, 202, 239} and an alpha of 0x80: R 239, G 202, B 111.
		Fable3LoadingText.Stated(Text(0x40001000u, 0x118,
			("Tip", 65f, 582f, 0x6FCAEF80u, 1, 0, false, Fable3LoadingText.FontNormal),
			("Rest of the tip", 65f, 612f, 0xFFFFFFFFu, 1, 0, true, Fable3LoadingText.FontSmall)));

		List<Fable3LoadingText.Line> lines = Fable3LoadingText.For(0x40001000u);
		AssertThat(lines.Count).IsEqual(2);
		AssertThat(lines[0].Text).IsEqual("Tip");
		AssertThat(lines[0].X).IsEqual(65f);
		AssertThat(lines[0].Y).IsEqual(582f);
		AssertThat(lines[0].Horizontal).IsEqual(1);
		AssertThat(lines[0].Vertical).IsEqual(0);
		AssertThat(lines[0].Outline).IsFalse();
		AssertThat(lines[0].Small).IsFalse();
		(float r, float g, float b, float a) = lines[0].Colour;
		AssertThat(r).IsEqual(239f / 255f);
		AssertThat(g).IsEqual(202f / 255f);
		AssertThat(b).IsEqual(111f / 255f);
		AssertThat(a).IsEqual(128f / 255f);
		AssertThat(lines[1].Outline).IsTrue();
		AssertThat(lines[1].Small).IsTrue();
	}

	[TestCase]
	public void AStatementReplacesItsGroupAndLeavesTheOthers()
	{
		Fable3LoadingText.Stated(Text(0x40001000u, 0x108, ("Loading", 640f, 360f, 0xFFFFFFFFu, 0, 0, false, Fable3LoadingText.FontNormal)));
		Fable3LoadingText.Stated(Text(0x40001000u, 0x118, ("Old tip", 65f, 582f, 0xFFFFFFFFu, 1, 0, false, Fable3LoadingText.FontNormal)));
		Fable3LoadingText.Stated(Text(0x40001000u, 0x118, ("New tip", 65f, 582f, 0xFFFFFFFFu, 1, 0, false, Fable3LoadingText.FontNormal)));

		List<Fable3LoadingText.Line> lines = Fable3LoadingText.For(0x40001000u);
		AssertThat(lines.Count).IsEqual(2);
		AssertThat(lines[0].Text).IsEqual("Loading");
		AssertThat(lines[1].Text).IsEqual("New tip");
	}

	[TestCase]
	public void ACountOfZeroEmptiesTheGroup()
	{
		Fable3LoadingText.Stated(Text(0x40001000u, 0x118, ("Tip", 65f, 582f, 0xFFFFFFFFu, 1, 0, false, Fable3LoadingText.FontNormal)));
		int version = Fable3LoadingText.Version;
		Fable3LoadingText.Stated(Text(0x40001000u, 0x118));

		AssertThat(Fable3LoadingText.For(0x40001000u).Count).IsEqual(0);
		AssertThat(Fable3LoadingText.Version).IsNotEqual(version);
	}

	[TestCase]
	public void TheLogSpeaksOncePerChangeOfWords()
	{
		// The guest ramps the tip's alpha every update: each step is a statement, one log line in all.
		for (uint alpha = 0x10u; alpha <= 0xF0u; alpha += 0x20u)
		{
			Fable3LoadingText.Stated(Text(0x40001000u, 0x118, ("Tip", 65f, 582f, 0xFFFFFF00u | alpha, 1, 0, false, Fable3LoadingText.FontNormal)));
		}

		AssertThat(_log.Count).IsEqual(1);
		AssertThat(_log[0]).Contains("'Tip'");
		AssertThat(Fable3LoadingText.For(0x40001000u)[0].Colour.A).IsEqual(0xF0u / 255f);

		Fable3LoadingText.Stated(Text(0x40001000u, 0x118));
		AssertThat(_log.Count).IsEqual(2);
		AssertThat(_log[1]).Contains("0 line(s)");
	}

	[TestCase]
	public void AnotherScreenForgetsTheOld()
	{
		Fable3LoadingText.Stated(Text(0x40001000u, 0x118, ("Tip", 65f, 582f, 0xFFFFFFFFu, 1, 0, false, Fable3LoadingText.FontNormal)));
		Fable3LoadingText.Stated(Text(0x40002000u, 0x118, ("Other", 65f, 582f, 0xFFFFFFFFu, 1, 0, false, Fable3LoadingText.FontNormal)));
		AssertThat(Fable3LoadingText.For(0x40001000u).Count).IsEqual(1);

		Fable3LoadingText.Keep(0x40002000u);
		AssertThat(Fable3LoadingText.For(0x40001000u).Count).IsEqual(0);
		AssertThat(Fable3LoadingText.For(0x40002000u).Count).IsEqual(1);

		Fable3LoadingText.Keep(0u);
		AssertThat(Fable3LoadingText.For(0x40002000u).Count).IsEqual(0);
	}

	[TestCase]
	public void AShortStatementKeepsOnlyWholeLines()
	{
		Engine_UiModel.GuiNativeCall call = Text(0x40001000u, 0x128, ("Whole", 1f, 2f, 0xFFFFFFFFu, 1, 0, false, Fable3LoadingText.FontNormal));
		var cut = new List<Engine_UiModel.GuiNativeArgument>(call.Arguments);
		cut[2] = N(2f);
		cut.Add(S("Half"));
		Fable3LoadingText.Stated(new Engine_UiModel.GuiNativeCall(call.Name, cut));

		AssertThat(Fable3LoadingText.For(0x40001000u).Count).IsEqual(1);
	}
}
