namespace Refii.Titles.Fable3;

using System.Collections.Generic;
using Godot;
using Refii.Ui;

/// <summary>
/// THE ONE BOX TEMPLATE every Fable 3 question and message is drawn with — the queued boxes and host
/// boxes (<see cref="Fable3Boxes"/>) and a screen's own question (<see cref="Fable3ListScreen"/>): the
/// frame (<see cref="Fable3BoxFrame"/>) fitted to its text in a spot, its art read in place from the
/// banks (<see cref="Fable3Art"/>), the gold title above the top line, the text centred in the band,
/// the prompts under the bottom line where the documents stand their buttons. One per drawing surface:
/// it holds the art that surface has loaded.
/// </summary>
public sealed class Fable3BoxPainter
{
	/// <summary>Where a box stands: its band's middle in the surface's space, pixels per canvas unit, and the room it has in canvas units.</summary>
	public readonly record struct Spot(Vector2 Centre, float Scale, float Width, float Height)
	{
		/// <summary>A canvas point (y up, about the band's middle) in the surface's space.</summary>
		public Vector2 At(float x, float y) => Centre + (new Vector2(x, -y) * Scale);

		/// <summary>The whole of a surface <paramref name="size"/> pixels: its centre, at its height's scale.</summary>
		public static Spot Whole(Vector2 size)
		{
			float scale = Fable3BoxFrame.SeatScale(size.Y, size.Y);
			return new Spot(size * 0.5f, scale, size.X / scale, size.Y / scale);
		}
	}

	/// <summary>`QueryBox.Title`'s gold.</summary>
	public static readonly Color TitleColour = new(Fable3BoxFrame.TitleColour.R, Fable3BoxFrame.TitleColour.G, Fable3BoxFrame.TitleColour.B);

	/// <summary>The band where the box art is not in the banks.</summary>
	private static readonly Color Panel = new(0f, 0f, 0f, 0.7f);

	private readonly string _logTag;

	/// <summary>The textures the box art asks for, as loaded; a missing one is asked again on the next draw (the mount may come later).</summary>
	private readonly Dictionary<string, Texture2D> _art = new();
	private string _artSaid = string.Empty;

	/// <param name="logTag">The surface's log tag: which art a box drew with is said once per change under it.</param>
	public Fable3BoxPainter(string logTag) => _logTag = logTag;

	/// <summary>
	/// A message or a question: the frame of its <paramref name="kind"/> fitted to its text in
	/// <paramref name="spot"/>, its title, body and prompts. A held A's fill is <paramref name="hold"/>
	/// (-1 for none); each prompt's rect goes to <paramref name="rects"/> for the pointer.
	/// </summary>
	public void Box(CanvasItem into, UiFont font, Spot spot, Fable3BoxFrame.Kind kind, string title, string body,
		IReadOnlyList<(string Button, string Label)> buttons, float hold, List<(Rect2 Rect, string Button)>? rects)
	{
		float line = font.Font.LineHeight;
		float column = Fable3BoxFrame.Across(spot.Width).Column;
		float titleHeight = TitleHeight(font, title, column);
		float bodyHeight = body.Length == 0 ? 0f : Engine_UiCanvasText.MeasureWrappedLines(font, body, column, 1f) * line;
		int rows = Fable3BoxFrame.Rows(Buttons(buttons));
		Fable3BoxFrame.Fit fit = Fable3BoxFrame.FitFor(kind, bodyHeight, titleHeight, rows, PromptPitch(font), spot.Width, spot.Height);
		(float above, float below) = Outside(font, titleHeight, rows);
		Frame(into, spot, fit, above, below);
		Title(into, font, spot, fit, title, titleHeight);
		if (bodyHeight > 0f)
		{
			// The body on the band's middle; a text the band cannot hold whole is drawn smaller (the fit's scale).
			float textScale = fit.TextScale;
			float height = textScale < 1f ? Engine_UiCanvasText.MeasureWrappedLines(font, body, column, textScale) * line * textScale : bodyHeight;
			Engine_UiCanvasText.DrawWrappedCentred(into, font, body, spot.At(-column * 0.5f, height * 0.5f), column * spot.Scale,
				spot.Scale * textScale, Colors.White);
		}

		Prompts(into, font, spot, fit, buttons, hold, rects);
	}

	/// <summary>The frame of <paramref name="fit"/> at <paramref name="spot"/>: its art back to front, or the plain panel over the box's whole extent.</summary>
	public void Frame(CanvasItem into, Spot spot, Fable3BoxFrame.Fit fit, float above, float below)
	{
		if (!LoadArt(fit.Size))
		{
			float half = fit.Span * 0.5f;
			Vector2 topLeft = spot.At(-fit.Width * 0.5f, half + above);
			into.DrawRect(new Rect2(topLeft, spot.At(fit.Width * 0.5f, -half - below) - topLeft), Panel);
			return;
		}

		foreach (Fable3BoxFrame.Placed piece in Fable3BoxFrame.Place(fit))
		{
			var extent = new Vector2(piece.Width, piece.Height) * spot.Scale;
			var modulate = new Color(1f, 1f, 1f, piece.Opacity);
			if (piece.Turned)
			{
				// Turned half a revolution about its own centre, as the document's rotation.z turns it.
				into.DrawSetTransform(spot.At(piece.X, piece.Y), Mathf.Pi, Vector2.One);
				into.DrawTextureRect(_art[piece.Art], new Rect2(-extent * 0.5f, extent), false, modulate);
				into.DrawSetTransform(Vector2.Zero, 0f, Vector2.One);
				continue;
			}

			into.DrawTextureRect(_art[piece.Art], new Rect2(spot.At(piece.X, piece.Y) - (extent * 0.5f), extent), false, modulate);
		}
	}

	/// <summary>The rows' cursor art, or null where it is not in the banks (the row is then lit plain).</summary>
	public Texture2D?[] CursorArt()
	{
		var art = new Texture2D?[Fable3BoxFrame.Cursor.Length];
		for (int i = 0; i < art.Length; ++i)
		{
			string path = Fable3BoxFrame.Cursor[i].Art;
			if (!_art.TryGetValue(path, out Texture2D? texture) && Fable3Art.Load(path) is { } loaded)
			{
				_art[path] = texture = loaded;
			}

			art[i] = texture;
		}

		return art;
	}

	/// <summary>The title's height in canvas units, wrapped to <paramref name="column"/>; 0 for none.</summary>
	public static float TitleHeight(UiFont font, string title, float column) =>
		title.Length == 0 ? 0f
			: Engine_UiCanvasText.MeasureWrappedLines(font, title, column, Fable3BoxFrame.TitleScale) * font.Font.LineHeight * Fable3BoxFrame.TitleScale;

	/// <summary>The title, centred and gold, its last line <see cref="Fable3BoxFrame.TitleRise"/> above the top line.</summary>
	public static void Title(CanvasItem into, UiFont font, Spot spot, Fable3BoxFrame.Fit fit, string title, float titleHeight)
	{
		if (titleHeight <= 0f)
		{
			return;
		}

		float line = font.Font.LineHeight * Fable3BoxFrame.TitleScale;
		float top = (fit.Span * 0.5f) + Fable3BoxFrame.TitleRise + titleHeight - (line * 0.5f);
		Engine_UiCanvasText.DrawWrappedCentred(into, font, title, spot.At(-fit.Column * 0.5f, top), fit.Column * spot.Scale,
			spot.Scale * Fable3BoxFrame.TitleScale, TitleColour);
	}

	/// <summary>The prompt rows' pitch: the documents' 25, or a keycap's line where the font's is taller.</summary>
	public static float PromptPitch(UiFont font) => Mathf.Max(Fable3BoxFrame.PromptPitch, font.Font.LineHeight * 1.2f);

	/// <summary>The space a title and prompt rows take above and below the band, in canvas units.</summary>
	public static (float Above, float Below) Outside(UiFont font, float titleHeight, int rows) =>
		(titleHeight > 0f ? Fable3BoxFrame.TitleRise + titleHeight : 0f, rows > 0 ? Fable3BoxFrame.PromptDrop + (rows * PromptPitch(font)) : 0f);

	/// <summary>
	/// The prompts under the bottom line, each where the documents stand its button
	/// (<see cref="Fable3BoxFrame.Slot"/>); a held A's <paramref name="hold"/> fill under it (-1 for none).
	/// </summary>
	public static void Prompts(CanvasItem into, UiFont font, Spot spot, Fable3BoxFrame.Fit fit,
		IReadOnlyList<(string Button, string Label)> buttons, float hold, List<(Rect2 Rect, string Button)>? rects)
	{
		List<string> names = Buttons(buttons);
		float line = font.Font.LineHeight * spot.Scale;
		foreach ((string button, string label) in buttons)
		{
			(bool right, int row) = Fable3BoxFrame.Slot(button, names);
			float middle = -(fit.Span * 0.5f) - Fable3BoxFrame.PromptDrop - (row * PromptPitch(font));
			float width = Fable3Prompts.Measure(font, label, spot.Scale);
			Vector2 at = spot.At(right ? fit.SlotX : -fit.SlotX, middle) - new Vector2(right ? width : 0f, line * 0.5f);
			Fable3Prompts.Draw(into, font, button, label, at, spot.Scale, Colors.White);
			rects?.Add((new Rect2(at, new Vector2(width, line)), button));
			if (button == "A" && hold >= 0f)
			{
				// The hold's fill under its prompt, Fable 3's gold on the band's dark.
				var track = new Rect2(new Vector2(at.X, at.Y + line + (2f * spot.Scale)), new Vector2(width, 3f * spot.Scale));
				into.DrawRect(track, new Color(1f, 1f, 1f, 0.2f));
				into.DrawRect(new Rect2(track.Position, new Vector2(width * hold, track.Size.Y)), TitleColour);
			}
		}
	}

	/// <summary>The buttons of <paramref name="buttons"/>, in order.</summary>
	public static List<string> Buttons(IReadOnlyList<(string Button, string Label)> buttons)
	{
		var names = new List<string>(buttons.Count);
		foreach ((string button, _) in buttons)
		{
			names.Add(button);
		}

		return names;
	}

	/// <summary>Every piece of <paramref name="size"/> from the banks, or false when any is not there.</summary>
	private bool LoadArt(Fable3BoxFrame.Size size)
	{
		int missing = 0;
		foreach (string path in Fable3BoxFrame.ArtOf(size))
		{
			if (!_art.ContainsKey(path))
			{
				if (Fable3Art.Load(path) is { } texture)
				{
					_art[path] = texture;
				}
				else
				{
					++missing;
				}
			}
		}

		string said = size.Document + "." + size.Group + (missing == 0 ? " art" : $" panel ({missing} piece(s) not in the banks)");
		if (said != _artSaid)
		{
			_artSaid = said;
			GD.Print($"[{_logTag}] box: {said}");
		}

		return missing == 0;
	}
}
