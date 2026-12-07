namespace Refii.Titles.Fable3;

using System.Collections.Generic;
using System.Globalization;
using Godot;
using Refii.Ui;

/// <summary>
/// Fable 3's loading-screen text as the guest states it: one line per call to the screen's text
/// builder sub_8230A6A8 (disc sub_82305CC0), grouped by the id vector the line joins.
/// </summary>
/// <remarks>
/// `@LoadingScreen.Text(screen, group, count, then per line: text, x, y, bgra, horizontal,
/// vertical, outline, font)` (Fable3/src/hooks/src/loading_screen_scene.cpp) is a group's whole
/// content as the screen's update left it, posted only when it changed; a count of 0 is the group
/// released. A line is drawn by <see cref="Fable3LoadingScreen"/>:
/// - x, y on the screen's 1280x720 canvas; horizontal 0 centres the text on x, 2 ends it at x, any
///   other value starts it there; vertical 0 centres it on y, any other value hangs it from y
///   (the builder, TU3 0x8230A890 / 0x8230A8EC / 0x8230A91C);
/// - colour from the four stated bytes b0..b3 as (b2, b1, b0, b3) / 255 (0x8230ACBC..0x8230AD38,
///   disc 0x82306274..0x823062F0), the alpha the guest ramps included;
/// - outline: four extra draws one canvas pixel left, right, up and down, in dword_832E5AD8's
///   colour (black) at the line's alpha (0x8230A974..);
/// - font: the key's TU3 address, dword_83597E08 = GUI_Normal.bft (sub_831D5988) or
///   dword_83597E04 = GUI_Small.bft (sub_831D5948);
/// - wrapped by our own layout at the builder's 700-wide box (flt_832E1644 / disc flt_832A0BC0).
/// </remarks>
public static class Fable3LoadingText
{
	/// <summary>The canvas the builder places lines on.</summary>
	public const float CanvasWidth = 1280f;
	public const float CanvasHeight = 720f;

	/// <summary>The width of the box the builder lays its text out in (flt_832E1644 = 700).</summary>
	public const float WrapWidth = 700f;

	/// <summary>The font keys, by TU3 address.</summary>
	public const uint FontNormal = 0x83597E08u;
	public const uint FontSmall = 0x83597E04u;

	private const int FieldsPerLine = 8;

	/// <summary>One stated line.</summary>
	public readonly record struct Line(string Text, float X, float Y, uint Bgra, int Horizontal, int Vertical,
		bool Outline, uint Font)
	{
		/// <summary>The builder's colour vector: (b2, b1, b0, b3) / 255, b0 the first stated byte.</summary>
		public (float R, float G, float B, float A) Colour =>
			(((Bgra >> 8) & 0xFFu) / 255f, ((Bgra >> 16) & 0xFFu) / 255f, ((Bgra >> 24) & 0xFFu) / 255f,
				(Bgra & 0xFFu) / 255f);

		/// <summary>GUI_Small.bft; anything else is drawn in GUI_Normal.bft.</summary>
		public bool Small => Font == FontSmall;
	}

	private static readonly SortedDictionary<(uint Screen, int Group), Line[]> Groups = new();

	/// <summary>Bumped whenever what <see cref="For"/> answers may have changed.</summary>
	public static int Version { get; private set; }

	public static System.Action<string> Log { get; set; } = message => GD.Print(message);

	/// <summary>`@LoadingScreen.Text`: replaces the group's lines.</summary>
	public static void Stated(Engine_UiModel.GuiNativeCall call)
	{
		if (!uint.TryParse(call.Argument(0).Text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint screen) ||
			screen == 0u)
		{
			return;
		}

		int group = (int)call.Argument(1).Number;
		int count = System.Math.Max(0, (int)call.Argument(2).Number);
		var lines = new List<Line>(count);
		for (int i = 0; i < count; ++i)
		{
			int at = 3 + (i * FieldsPerLine);
			if (at + FieldsPerLine > call.Arguments.Count)
			{
				break;
			}

			lines.Add(new Line(
				call.Argument(at).Text,
				call.Argument(at + 1).Number,
				call.Argument(at + 2).Number,
				Hex(call.Argument(at + 3).Text),
				(int)call.Argument(at + 4).Number,
				(int)call.Argument(at + 5).Number,
				call.Argument(at + 6).Boolean,
				Hex(call.Argument(at + 7).Text)));
		}

		var key = (screen, group);
		Groups.TryGetValue(key, out Line[]? before);
		if (lines.Count == 0)
		{
			Groups.Remove(key);
		}
		else
		{
			Groups[key] = lines.ToArray();
		}

		++Version;

		// One line per change of WORDS, not per alpha step of the guest's fade.
		string words = Words(lines);
		if (words != Words(before))
		{
			Log($"[fable3-loading] screen {screen:X8} text group 0x{group:X}: {lines.Count} line(s){(lines.Count > 0 ? " " + words : string.Empty)}");
		}
	}

	/// <summary>The lines standing for <paramref name="screen"/>, by group, in the order stated.</summary>
	public static List<Line> For(uint screen)
	{
		var lines = new List<Line>();
		foreach (KeyValuePair<(uint Screen, int Group), Line[]> entry in Groups)
		{
			if (entry.Key.Screen == screen)
			{
				lines.AddRange(entry.Value);
			}
		}

		return lines;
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

	private static uint Hex(string text) =>
		uint.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint value) ? value : 0u;

	private static string Words(IReadOnlyList<Line>? lines)
	{
		if (lines is null || lines.Count == 0)
		{
			return string.Empty;
		}

		var words = new List<string>(lines.Count);
		foreach (Line line in lines)
		{
			words.Add("'" + line.Text + "'");
		}

		return string.Join(" | ", words);
	}
}
