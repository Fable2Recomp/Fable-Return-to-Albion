using System.Collections.Generic;
using System.Text.Json.Nodes;
using Godot;

namespace Refii.Ui;

/// <summary>
/// A TEMPLATE PAGE's record (<see cref="Engine_UiScreenTemplate.Page"/>), drawn by
/// <see cref="Engine_UiTemplatePage"/>: the pieces of the screen's presentation it clones as art,
/// each by its dotted element path, and where each stands — the template's placement, never the
/// file's. A piece's ROLE says what the page does with it: <see cref="TitleRole"/> and
/// <see cref="BodyRole"/> are texts written from the provider, <see cref="IconRole"/> a quad the
/// provider textures, <see cref="ScrollBarRole"/> the body's bar; any other role is furniture,
/// cloned and stood as it is.
/// </summary>
/// <remarks>
/// Positions are canvas units in the page's own space (+Y up), x and y only: depth is the art's,
/// its authored stacking. The body and the icon scroll together inside <see cref="Window"/>; the
/// whole page rides the wide layout by <see cref="Ride"/>. Pure data and arithmetic — no Godot
/// object — so the tests hold it.
/// </remarks>
public sealed class Engine_UiPageLayout
{
	public const string TitleRole = "title";

	public const string BodyRole = "body";

	public const string IconRole = "icon";

	public const string ScrollBarRole = "scrollbar";

	/// <summary>One piece of art: its role, its element path in the presentation, where it stands.</summary>
	public sealed class Piece
	{
		public string Role = string.Empty;

		public string Art = string.Empty;

		public Vector2 At;
	}

	public List<Piece> Pieces = new();

	/// <summary>The body's window — left, bottom, right, top in canvas units; what scrolls is clipped to it.</summary>
	public Vector4 Window;

	/// <summary>Which edge the page rides on a window wider than 16:9: -1 left, 1 right, 0 stays.</summary>
	public int Ride;

	/// <summary>The piece in <paramref name="role"/>, or null.</summary>
	public Piece? Of(string role)
	{
		foreach (Piece piece in Pieces)
		{
			if (piece.Role == role)
			{
				return piece;
			}
		}

		return null;
	}

	public Engine_UiPageLayout Clone()
	{
		var copy = new Engine_UiPageLayout { Window = Window, Ride = Ride };
		foreach (Piece piece in Pieces)
		{
			copy.Pieces.Add(new Piece { Role = piece.Role, Art = piece.Art, At = piece.At });
		}

		return copy;
	}

	/// <summary>
	/// The scroll of content standing between <paramref name="contentTop"/> and
	/// <paramref name="contentBottom"/> in a window <paramref name="windowTop"/> to
	/// <paramref name="windowBottom"/>: the lead (how far the content's top stands above the
	/// window's, taken off so the first line starts at the window's top) and the range (what then
	/// hangs below the window's bottom).
	/// </summary>
	public static (float Lead, float Range) ScrollOf(float windowTop, float windowBottom, float contentTop, float contentBottom)
	{
		if (contentTop <= contentBottom)
		{
			return (0f, 0f);
		}

		float lead = System.Math.Max(0f, contentTop - windowTop);
		return (lead, System.Math.Max(0f, windowBottom - contentBottom + lead));
	}

	/// <summary>The smallest a too-long single line is drawn, as a fraction of its authored size.</summary>
	public const float MinimumFit = 0.6f;

	/// <summary>
	/// The scale that keeps a single line anchored at <paramref name="origin"/> and drawn from
	/// <paramref name="start"/> to <paramref name="end"/> inside the text span
	/// <paramref name="inner"/>..<paramref name="outer"/>, shrinking about the anchor on the side its
	/// alignment leaves free (<paramref name="align"/> 0 left, 1 centre, 2 right); never below
	/// <see cref="MinimumFit"/>, 1 when it fits.
	/// </summary>
	public static float FitOf(float origin, float start, float end, float inner, float outer, int align)
	{
		float fit = 1f;
		if (align != 2 && end > outer && end - origin > 1f)
		{
			fit = System.Math.Min(fit, (outer - origin) / (end - origin));
		}

		if (align != 0 && start < inner && origin - start > 1f)
		{
			fit = System.Math.Min(fit, (origin - inner) / (origin - start));
		}

		return fit < 0.999f ? System.Math.Max(fit, MinimumFit) : 1f;
	}

	/// <summary>The record from its JSON (<c>page</c> on a screen record); null for anything else.</summary>
	public static Engine_UiPageLayout? FromJson(JsonNode? node)
	{
		if (node is not JsonObject record)
		{
			return null;
		}

		var layout = new Engine_UiPageLayout();
		if (record.TryGetPropertyValue("pieces", out JsonNode? piecesNode) && piecesNode is JsonArray pieces)
		{
			foreach (JsonNode? pieceNode in pieces)
			{
				if (pieceNode is not JsonObject piece)
				{
					continue;
				}

				var at = Vector2.Zero;
				if (piece.TryGetPropertyValue("at", out JsonNode? atNode) && atNode is JsonArray { Count: 2 } pair)
				{
					at = new Vector2(Engine_UiTemplateJson.Single(pair[0]), Engine_UiTemplateJson.Single(pair[1]));
				}

				layout.Pieces.Add(new Piece
				{
					Role = piece.TryGetPropertyValue("role", out JsonNode? role) ? Engine_UiTemplateJson.Text(role) : string.Empty,
					Art = piece.TryGetPropertyValue("art", out JsonNode? art) ? Engine_UiTemplateJson.Text(art) : string.Empty,
					At = at,
				});
			}
		}

		if (record.TryGetPropertyValue("window", out JsonNode? windowNode) && windowNode is JsonArray { Count: 4 } window)
		{
			layout.Window = new Vector4(
				Engine_UiTemplateJson.Single(window[0]), Engine_UiTemplateJson.Single(window[1]),
				Engine_UiTemplateJson.Single(window[2]), Engine_UiTemplateJson.Single(window[3]));
		}

		if (record.TryGetPropertyValue("ride", out JsonNode? ride))
		{
			layout.Ride = System.Math.Sign(Engine_UiTemplateJson.Integer(ride));
		}

		return layout;
	}

	/// <summary>The record as JSON, read back by <see cref="FromJson"/> to the same record.</summary>
	public JsonObject ToJson()
	{
		var pieces = new JsonArray();
		foreach (Piece piece in Pieces)
		{
			pieces.Add(new JsonObject
			{
				["role"] = piece.Role,
				["art"] = piece.Art,
				["at"] = new JsonArray { piece.At.X, piece.At.Y },
			});
		}

		return new JsonObject
		{
			["pieces"] = pieces,
			["window"] = new JsonArray { Window.X, Window.Y, Window.Z, Window.W },
			["ride"] = Ride,
		};
	}
}
