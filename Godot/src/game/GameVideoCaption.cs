using Godot;
using Refii.Ui;

namespace Refii.Game;

/// <summary>
/// The caption the guest draws over a story movie, in the font it draws it with.
///
/// The guest breaks each line itself: `sub_824F83B0` measures it in `gui_normal` and, past 0.8 of
/// the 1280 pixel screen, wraps it to that width. The breaks only hold at that font's own size, so
/// a larger face runs off both sides of the screen.
/// </summary>
public sealed partial class GameVideoCaption : Control
{
	private const float GuestWidth = 1280f;
	private const float GuestHeight = 720f;

	/// <summary>The block's foot, as a share of the screen height (`sub_823C1EC0`: y = 7h/8 − text h).</summary>
	private const float Foot = 7f / 8f;

	private static readonly Vector2[] OutlineSteps = { new(-1f, -1f), new(1f, -1f), new(-1f, 1f), new(1f, 1f) };

	private string _text = string.Empty;
	private UiFont? _font;

	/// <summary>States the caption to draw, empty for none, and the font to draw it in, null until it is loaded.</summary>
	public void SetCaption(string text, UiFont? font)
	{
		Visible = text.Length != 0;
		if (_text != text || !ReferenceEquals(_font, font))
		{
			_text = text;
			_font = font;
			QueueRedraw();
		}
	}

	/// <summary>How large a guest pixel stands on a view, whole screen in sight.</summary>
	public static float ScaleOn(Vector2 view) => Mathf.Min(view.X / GuestWidth, view.Y / GuestHeight);

	/// <summary>Where a line starts: centred, its block's last line standing on <see cref="Foot"/>.</summary>
	/// <param name="view">The view's size.</param>
	/// <param name="lineWidth">The line's width in guest pixels.</param>
	/// <param name="lineAdvance">The height of a line in guest pixels.</param>
	/// <param name="linesFromFoot">1 for the block's last line, its count of lines for the first.</param>
	public static Vector2 LineOrigin(Vector2 view, float lineWidth, float lineAdvance, int linesFromFoot)
	{
		float scale = ScaleOn(view);
		return new Vector2(
			(view.X - (lineWidth * scale)) * 0.5f,
			(view.Y * Foot) - (linesFromFoot * lineAdvance * scale));
	}

	public override void _Draw()
	{
		if (_text.Length == 0 || _font is not { } font)
		{
			return;
		}

		float scale = ScaleOn(Size);
		string[] lines = _text.Split('\n');
		for (int i = 0; i < lines.Length; i++)
		{
			string line = lines[i].Trim();
			Vector2 origin = LineOrigin(
				Size, Engine_UiCanvasText.Measure(font, line), font.Font.LineHeight + 1, lines.Length - i);
			foreach (Vector2 step in OutlineSteps)
			{
				Engine_UiCanvasText.DrawLine(this, font, line, origin + (step * scale), scale, Colors.Black);
			}

			Engine_UiCanvasText.DrawLine(this, font, line, origin, scale, Colors.White);
		}
	}
}
