namespace Refii.Tests.Titles;

using System.Collections.Generic;
using System.Globalization;
using GdUnit4;
using static GdUnit4.Assertions;
using Refii.Titles.Fable3;
using Refii.Ui;

/// <summary>
/// Fable 3's loading-screen animated quads (Fable3LoadingQuads): `@LoadingScreen.Quads` replaces one
/// group's quads, a count of 0 empties it, they come back largest depth first, and a screen change
/// forgets the old screen.
/// </summary>
[TestSuite]
public class Fable3LoadingQuadsTests
{
	private const string Animation = "Art\\GUI\\LoadingScreens\\Miscellaneous\\loading_animation_texture.tex";
	private const string Cog = "Art\\GUI\\LoadingScreens\\Miscellaneous\\saving_cog.tex";

	private static Engine_UiModel.GuiNativeArgument S(string text) =>
		new(Engine_UiModel.GuiNativeArgumentKind.String, text);

	private static Engine_UiModel.GuiNativeArgument N(float value) =>
		new(Engine_UiModel.GuiNativeArgumentKind.Number, value.ToString(CultureInfo.InvariantCulture));

	private static Engine_UiModel.GuiNativeCall Quads(uint screen, int group, params (string Sheet, float[] Rect, float[] Uv, int Depth)[] quads)
	{
		var arguments = new List<Engine_UiModel.GuiNativeArgument>
		{
			S(screen.ToString("X8", CultureInfo.InvariantCulture)), N(group), N(quads.Length),
		};
		foreach (var quad in quads)
		{
			arguments.Add(S(quad.Sheet));
			foreach (float value in quad.Rect)
			{
				arguments.Add(N(value));
			}

			foreach (float value in quad.Uv)
			{
				arguments.Add(N(value));
			}

			foreach (float value in new[] { 1f, 0.5f, 0.25f, 0.75f })
			{
				arguments.Add(N(value));
			}

			arguments.Add(N(quad.Depth));
		}

		return new Engine_UiModel.GuiNativeCall("@LoadingScreen.Quads", arguments);
	}

	private static double _now;

	[BeforeTest]
	public void Reset()
	{
		_now = 1000.0;
		Fable3LoadingQuads.Clock = () => _now;
		Fable3LoadingQuads.Keep(0u);
	}

	[TestCase]
	public void AStatementIsTheGroupsQuadsAsStated()
	{
		// The save icon's frame 3: 32x32 at x 65 + the prefix's width, cell 3 of the 32-texel row at v 684.
		Fable3LoadingQuads.Stated(Quads(0x40001000u, 0x108,
			(Animation, new[] { 400f, 596f, 432f, 628f }, new[] { 96f / 1024f, 684f / 1024f, 128f / 1024f, 716f / 1024f }, -1)));

		List<Fable3LoadingQuads.Quad> quads = Fable3LoadingQuads.For(0x40001000u);
		AssertThat(quads.Count).IsEqual(1);
		AssertThat(quads[0].Sheet).IsEqual(Animation);
		AssertThat(quads[0].X0).IsEqual(400f);
		AssertThat(quads[0].Y1).IsEqual(628f);
		AssertThat(quads[0].U0).IsEqual(96f / 1024f);
		AssertThat(quads[0].V1).IsEqual(716f / 1024f);
		AssertThat(quads[0].R).IsEqual(1f);
		AssertThat(quads[0].G).IsEqual(0.5f);
		AssertThat(quads[0].B).IsEqual(0.25f);
		AssertThat(quads[0].A).IsEqual(0.75f);
		AssertThat(quads[0].Depth).IsEqual(-1);
	}

	[TestCase]
	public void QuadsComeBackToFront()
	{
		Fable3LoadingQuads.Stated(Quads(0x40001000u, 0x108,
			(Cog, new[] { 0f, 0f, 1f, 1f }, new[] { 0f, 0f, 1f, 1f }, -2),
			(Animation, new[] { 0f, 0f, 1f, 1f }, new[] { 0f, 0f, 1f, 1f }, -1)));
		Fable3LoadingQuads.Stated(Quads(0x40001000u, 0xF8,
			(Animation, new[] { 1120f, 464f, 1213f, 563f }, new[] { 0f, 0f, 99f / 1024f, 99f / 1024f }, 0)));

		List<Fable3LoadingQuads.Quad> quads = Fable3LoadingQuads.For(0x40001000u);
		AssertThat(quads.Count).IsEqual(3);
		AssertThat(quads[0].Depth).IsEqual(0);
		AssertThat(quads[1].Depth).IsEqual(-1);
		AssertThat(quads[2].Depth).IsEqual(-2);
	}

	[TestCase]
	public void TheSummaryPanelStandsBehindTheSpinnerItsPiecesByDepth()
	{
		// sub_82309378's six calls in order: rect flt_832E175C/174C/176C/177C/178C/179C, depth 3,3,1,2,1,2.
		Fable3LoadingQuads.Stated(Quads(0x40001000u, 0xE8,
			(Animation, new[] { 291f, 96f, 989f, 164f }, new[] { 0f, 0.771484375f, 0.681640625f, 0.837890625f }, 3),
			(Animation, new[] { 291f, 51f, 989f, 96f }, new[] { 0f, 0.697265625f, 0.681640625f, 0.7412109375f }, 3),
			(Animation, new[] { 291f, 90f, 989f, 102f }, new[] { 0f, 0.744140625f, 0.681640625f, 0.755859375f }, 1),
			(Animation, new[] { 291f, 90f, 989f, 102f }, new[] { 0f, 0.7578125f, 0.681640625f, 0.76953125f }, 2),
			(Animation, new[] { 291f, 161f, 989f, 167f }, new[] { 0f, 0.8388671875f, 0.681640625f, 0.845703125f }, 1),
			(Animation, new[] { 291f, 161f, 989f, 167f }, new[] { 0f, 0.8466796875f, 0.681640625f, 0.853515625f }, 2)));
		Fable3LoadingQuads.Stated(Quads(0x40001000u, 0xF8,
			(Animation, new[] { 1120f, 464f, 1213f, 563f }, new[] { 0f, 0f, 99f / 1024f, 99f / 1024f }, 0)));

		List<Fable3LoadingQuads.Quad> quads = Fable3LoadingQuads.For(0x40001000u);
		AssertThat(quads.Count).IsEqual(7);
		AssertThat(quads.ConvertAll(quad => quad.Depth).ToArray()).ContainsExactly(3, 3, 2, 2, 1, 1, 0);
		AssertThat(quads[0].Y0).IsEqual(96f);
		AssertThat(quads[1].Y0).IsEqual(51f);
		AssertThat(quads[2].V0).IsEqual(0.7578125f);
		AssertThat(quads[4].V0).IsEqual(0.744140625f);

		Fable3LoadingQuads.Stated(Quads(0x40001000u, 0xE8));
		AssertThat(Fable3LoadingQuads.For(0x40001000u).Count).IsEqual(1);
	}

	[TestCase]
	public void ACountOfZeroEmptiesTheGroup()
	{
		Fable3LoadingQuads.Stated(Quads(0x40001000u, 0xF8,
			(Animation, new[] { 1120f, 464f, 1213f, 563f }, new[] { 0f, 0f, 99f / 1024f, 99f / 1024f }, 0)));
		int version = Fable3LoadingQuads.Version;
		Fable3LoadingQuads.Stated(Quads(0x40001000u, 0xF8));

		AssertThat(Fable3LoadingQuads.For(0x40001000u).Count).IsEqual(0);
		AssertThat(Fable3LoadingQuads.Version).IsNotEqual(version);
	}

	[TestCase]
	public void AnotherScreenForgetsTheOld()
	{
		Fable3LoadingQuads.Stated(Quads(0x40001000u, 0xF8, (Animation, new[] { 0f, 0f, 1f, 1f }, new[] { 0f, 0f, 1f, 1f }, 0)));
		Fable3LoadingQuads.Stated(Quads(0x40002000u, 0xF8, (Animation, new[] { 0f, 0f, 1f, 1f }, new[] { 0f, 0f, 1f, 1f }, 0)));

		Fable3LoadingQuads.Keep(0x40002000u);
		AssertThat(Fable3LoadingQuads.For(0x40001000u).Count).IsEqual(0);
		AssertThat(Fable3LoadingQuads.For(0x40002000u).Count).IsEqual(1);

		Fable3LoadingQuads.Keep(0u);
		AssertThat(Fable3LoadingQuads.For(0x40002000u).Count).IsEqual(0);
	}

	private const float Cell = 99f / 1024f;

	private static Engine_UiModel.GuiNativeCall Spinner(uint screen, int frame) =>
		Quads(screen, Fable3LoadingQuads.SpinnerGroup,
			(Animation, new[] { 1120f, 464f, 1213f, 563f },
				new[] { frame % 7 * Cell, frame / 7 * Cell, (frame % 7 + 1) * Cell, (frame / 7 + 1) * Cell }, 0));

	[TestCase]
	public void AFreshSpinnerIsDrawnAsStated()
	{
		Fable3LoadingQuads.Stated(Spinner(0x40001000u, 9));
		_now += Fable3LoadingQuads.SpinnerStaleSeconds;
		Fable3LoadingQuads.Quad quad = Fable3LoadingQuads.For(0x40001000u)[0];
		AssertThat(quad.U0).IsEqual(2 * Cell);
		AssertThat(quad.V0).IsEqual(1 * Cell);
	}

	[TestCase]
	public void AStaleSpinnerStepsOnAtThirtyASecondAndNeverTurnsBack()
	{
		Fable3LoadingQuads.Stated(Spinner(0x40001000u, 0));
		_now += Fable3LoadingQuads.SpinnerStaleSeconds + 1.0;
		Fable3LoadingQuads.Quad quad = Fable3LoadingQuads.For(0x40001000u)[0];
		// 30 steps: frame 30 = column 2, row 4.
		AssertThat(quad.U0).IsEqualApprox(2 * Cell, 1e-6f);
		AssertThat(quad.V0).IsEqualApprox(4 * Cell, 1e-6f);
		AssertThat(quad.U1 - quad.U0).IsEqualApprox(Cell, 1e-6f);

		// The guest steps once from where it stood: 1 + the 30 taken = 31 (column 3, row 4).
		Fable3LoadingQuads.Stated(Spinner(0x40001000u, 1));
		quad = Fable3LoadingQuads.For(0x40001000u)[0];
		AssertThat(quad.U0).IsEqualApprox(3 * Cell, 1e-6f);
		AssertThat(quad.V0).IsEqualApprox(4 * Cell, 1e-6f);

		// Wraps at 40.
		_now += Fable3LoadingQuads.SpinnerStaleSeconds + (10.0 / 30.0) + 0.001;
		quad = Fable3LoadingQuads.For(0x40001000u)[0];
		AssertThat(quad.U0).IsEqualApprox(1 * Cell, 1e-6f);
		AssertThat(quad.V0).IsEqualApprox(0f, 1e-6f);
	}

	[TestCase]
	public void TheSpinnersStepsBelongToItsScreen()
	{
		Fable3LoadingQuads.Stated(Spinner(0x40001000u, 0));
		_now += Fable3LoadingQuads.SpinnerStaleSeconds + 1.0;
		_ = Fable3LoadingQuads.For(0x40001000u);
		Fable3LoadingQuads.Stated(Spinner(0x40002000u, 5));
		AssertThat(Fable3LoadingQuads.For(0x40002000u)[0].U0).IsEqualApprox(5 * Cell, 1e-6f);
	}
}
