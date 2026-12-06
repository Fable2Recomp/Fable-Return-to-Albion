namespace Refii.Titles.Fable3;

using System.Collections.Generic;
using System.Globalization;
using Refii.Ui;

/// <summary>
/// Fable 3's loading-screen animated quads as the guest states them: one per call to the screen's
/// one-quad builder sub_82307800 (disc sub_82302EB8) that joins its spinner vector ls+0xF8 or its
/// icon vector ls+0x108 with one of its two animated sheets, or its picture vector ls+0xE8 with the
/// animation sheet (the summary panel behind text group 0x138, sub_82309378 / disc sub_823049A8).
/// </summary>
/// <remarks>
/// `@LoadingScreen.Quads(screen, group, count, then per quad: sheet, x0, y0, x1, y1, u0, v0, u1, v1,
/// r, g, b, a, depth)` (Fable3/src/hooks/src/loading_screen_scene.cpp) is a group's whole content as
/// the screen's update left it, posted only when it changed; a count of 0 is the group released.
/// - sheet: the texture path the handle was loaded from (`loading_animation_texture.tex`, dword_83597BBC;
///   `saving_cog.tex`, dword_83597BC0);
/// - x0, y0, x1, y1 on the screen's 1280x720 canvas; u0, v0 the quad's top-left and u1, v1 its
///   bottom-right as fractions of the sheet (the builder's four pairs read through ls+0x164,
///   0x82307864..0x82307878);
/// - r, g, b, a the colour vector the builder was handed (sub_82308D10 builds it as the text
///   builder does, (b2, b1, b0, b3) / 255, 0x82308DC0..0x82308E5C);
/// - depth: the builder's r7 (summary panel 3, 3, 1, 2, 1, 2, spinner 0, save icon -1, saving cog plate -2);
///   a larger depth is further back.
///
/// THE SPINNER'S CLOCK. Its cell is ls+0xCC % 40 (sub_82308628, disc sub_82303C78: column f % 7, row f / 7, 99
/// texels of the 1024 sheet), and the counter steps once per update when 0.5 / 30 s of the time base has passed
/// (TU3 0x82307450..0x82307490, disc 0x82302B28..0x82302B68; the 30 is dbl_832DF4D8, disc dbl_8329EA50). The update
/// runs on the renderer thread (lhRenderer_ThreadFunc -> sub_822E1978 -> sub_8230CBC0 -> LoadingScreen_Update), so
/// on the console it turns while the loader holds the game thread. Here that thread can stand for seconds; while no
/// new spinner is stated for <see cref="SpinnerStaleSeconds"/>, the cell steps on at the screen's own 30 a second
/// from the last one stated, and the steps taken stay added once the guest states again, so it never turns back.
/// </remarks>
public static class Fable3LoadingQuads
{
	private const int FieldsPerQuad = 14;

	/// <summary>One stated quad.</summary>
	public readonly record struct Quad(string Sheet, float X0, float Y0, float X1, float Y1, float U0, float V0,
		float U1, float V1, float R, float G, float B, float A, int Depth);

	private static readonly SortedDictionary<(uint Screen, int Group), Quad[]> Groups = new();

	/// <summary>The spinner's group (vector ls+0xF8).</summary>
	public const int SpinnerGroup = 0xF8;

	private const int SpinnerFrames = 40;
	private const int SpinnerColumns = 7;
	private const float SpinnerCell = 99f / 1024f;

	/// <summary>How long the spinner may go unstated before it steps on the host clock (a few of the screen's updates).</summary>
	public const double SpinnerStaleSeconds = 0.25;

	/// <summary>The screen's update rate the counter is built for (dbl_832DF4D8 = 30).</summary>
	public const double SpinnerStepsPerSecond = 30.0;

	/// <summary>Seconds on a monotonic clock; a test sets its own.</summary>
	public static System.Func<double> Clock { get; set; } =
		() => System.Diagnostics.Stopwatch.GetTimestamp() / (double)System.Diagnostics.Stopwatch.Frequency;

	private static uint _spinnerScreen;
	private static double _spinnerStatedAt;
	private static int _spinnerSteps;
	private static int _spinnerStepsThisStall;

	/// <summary>Bumped whenever what <see cref="For"/> answers may have changed.</summary>
	public static int Version { get; private set; }

	/// <summary>`@LoadingScreen.Quads`: replaces the group's quads.</summary>
	public static void Stated(Engine_UiModel.GuiNativeCall call)
	{
		if (!uint.TryParse(call.Argument(0).Text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint screen) ||
			screen == 0u)
		{
			return;
		}

		int group = (int)call.Argument(1).Number;
		int count = System.Math.Max(0, (int)call.Argument(2).Number);
		var quads = new List<Quad>(count);
		for (int i = 0; i < count; ++i)
		{
			int at = 3 + (i * FieldsPerQuad);
			if (at + FieldsPerQuad > call.Arguments.Count)
			{
				break;
			}

			quads.Add(new Quad(
				call.Argument(at).Text,
				call.Argument(at + 1).Number,
				call.Argument(at + 2).Number,
				call.Argument(at + 3).Number,
				call.Argument(at + 4).Number,
				call.Argument(at + 5).Number,
				call.Argument(at + 6).Number,
				call.Argument(at + 7).Number,
				call.Argument(at + 8).Number,
				call.Argument(at + 9).Number,
				call.Argument(at + 10).Number,
				call.Argument(at + 11).Number,
				call.Argument(at + 12).Number,
				(int)call.Argument(at + 13).Number));
		}

		if (quads.Count == 0)
		{
			Groups.Remove((screen, group));
		}
		else
		{
			Groups[(screen, group)] = quads.ToArray();
		}

		if (group == SpinnerGroup)
		{
			if (screen != _spinnerScreen)
			{
				_spinnerScreen = screen;
				_spinnerSteps = 0;
			}

			_spinnerStatedAt = Clock();
			_spinnerStepsThisStall = 0;
		}

		++Version;
	}

	/// <summary>
	/// <paramref name="stated"/> moved <paramref name="steps"/> cells on along the counter's 40 (its size kept);
	/// a quad off the grid is answered as stated.
	/// </summary>
	public static Quad SpinnerAdvanced(Quad stated, int steps)
	{
		int column = (int)System.MathF.Round(stated.U0 / SpinnerCell);
		int row = (int)System.MathF.Round(stated.V0 / SpinnerCell);
		if (steps <= 0 || column < 0 || column >= SpinnerColumns || row < 0 || (row * SpinnerColumns) + column >= SpinnerFrames)
		{
			return stated;
		}

		int frame = ((row * SpinnerColumns) + column + steps) % SpinnerFrames;
		float du = ((frame % SpinnerColumns) - column) * SpinnerCell;
		float dv = ((frame / SpinnerColumns) - row) * SpinnerCell;
		return stated with { U0 = stated.U0 + du, U1 = stated.U1 + du, V0 = stated.V0 + dv, V1 = stated.V1 + dv };
	}

	/// <summary>The steps the spinner of <paramref name="screen"/> has taken on the host clock (see the remarks).</summary>
	private static int SpinnerSteps(uint screen)
	{
		if (screen != _spinnerScreen)
		{
			return 0;
		}

		double since = Clock() - _spinnerStatedAt;
		if (since > SpinnerStaleSeconds)
		{
			int stall = (int)((since - SpinnerStaleSeconds) * SpinnerStepsPerSecond);
			if (stall > _spinnerStepsThisStall)
			{
				_spinnerSteps += stall - _spinnerStepsThisStall;
				_spinnerStepsThisStall = stall;
			}
		}

		return _spinnerSteps;
	}

	/// <summary>The quads standing for <paramref name="screen"/>, back to front (largest depth first, then as stated).</summary>
	public static List<Quad> For(uint screen)
	{
		var quads = new List<Quad>();
		int steps = SpinnerSteps(screen);
		foreach (KeyValuePair<(uint Screen, int Group), Quad[]> entry in Groups)
		{
			if (entry.Key.Screen != screen)
			{
				continue;
			}

			foreach (Quad quad in entry.Value)
			{
				quads.Add(entry.Key.Group == SpinnerGroup ? SpinnerAdvanced(quad, steps) : quad);
			}
		}

		// List.Sort is not stable; the index keeps the stated order among equal depths.
		var order = new List<(Quad Quad, int Index)>(quads.Count);
		for (int i = 0; i < quads.Count; ++i)
		{
			order.Add((quads[i], i));
		}

		order.Sort((a, b) => a.Quad.Depth != b.Quad.Depth ? b.Quad.Depth.CompareTo(a.Quad.Depth) : a.Index.CompareTo(b.Index));
		return order.ConvertAll(entry => entry.Quad);
	}

	/// <summary>Forgets every screen but <paramref name="screen"/> (0: every screen).</summary>
	public static void Keep(uint screen)
	{
		var gone = new List<(uint, int)>();
		foreach ((uint Screen, int Group) key in Groups.Keys)
		{
			if (key.Screen != screen)
			{
				gone.Add(key);
			}
		}

		foreach ((uint, int) key in gone)
		{
			Groups.Remove(key);
		}

		if (gone.Count > 0)
		{
			++Version;
		}
	}
}
