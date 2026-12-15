using System.Collections.Generic;
using Godot;

namespace Refii.Ui;

/// <summary>
/// A TEMPLATE PAGE — the right-hand page of a host book (achievements, multiplayer, Active Mods, the
/// host page question), drawn by Godot from its record (<see cref="Engine_UiPageLayout"/>): each
/// piece of the presentation's art cloned by path and stood where the record places it, a title and
/// a body re-meshed in the art's own fonts and styles, an optional picture, and the body scrolled in
/// its window with the art's own scroll bar. The presentation is an ASSET SOURCE only; nothing of
/// its placement, slides or element tree decides where anything stands.
/// </summary>
/// <remarks>
/// <para>The provider fills it through the same channels a book takes, keyed by role:
/// <c>values[title]</c>, <c>values[body]</c>, <c>textures[icon]</c>. No picture, no icon.</para>
/// <para>THE RIGHT STICK, THE WHEEL AND THE BAR ARE THE PAGE'S, at the rate every text region
/// shares (<see cref="Engine_UiScrollRegion"/>); the list beside it is walked with the d-pad and
/// left stick. A new title or body starts at the top.</para>
/// <para>A single-line title is kept inside the record's text span
/// (<see cref="Engine_UiScreenTemplate.PageSpan"/>), drawn smaller about its anchor.</para>
/// </remarks>
public sealed class Engine_UiTemplatePage
{
	/// <summary>The page, parented by its screen in front of the book's plane.</summary>
	public Node3D Root { get; }

	/// <summary>The title piece's authored text (its `TextID` resolved), empty when the page has no title.</summary>
	public string AuthoredTitle { get; private set; } = string.Empty;

	private readonly Engine_UiTheme _art;

	private readonly Engine_UiPageLayout _layout;

	private readonly Vector2? _span;

	/// <summary>What scrolls: the body and the picture.</summary>
	private readonly Node3D _contents;

	private readonly Engine_UiScrollRegion _scroll = new();

	private readonly List<string> _missing = new();

	private MeshInstance3D? _title;

	private Transform3D _titleRest;

	private MeshInstance3D? _body;

	private Node3D? _iconPiece;

	private MeshInstance3D? _icon;

	private Node3D? _bar;

	private Node3D? _up;

	private Node3D? _down;

	private Node3D? _thumb;

	private string? _titleText;

	private string? _bodyText;

	private uint _iconKey = uint.MaxValue;

	private string _key = string.Empty;

	private bool _drag;

	private Engine_UiTemplatePage(Engine_UiTheme art, Engine_UiPageLayout layout, Vector2? span, string name)
	{
		_art = art;
		_layout = layout;
		_span = span;
		Root = new Node3D { Name = name };
		_contents = new Node3D { Name = "Contents" };
		Root.AddChild(_contents);

		foreach (Engine_UiPageLayout.Piece piece in layout.Pieces)
		{
			if (Stand(piece) is not { } clone)
			{
				_missing.Add($"{piece.Role} '{piece.Art}'");
				continue;
			}

			switch (piece.Role)
			{
				case Engine_UiPageLayout.TitleRole:
					_title = clone as MeshInstance3D;
					_titleRest = clone.Transform;
					AuthoredTitle = clone.HasMeta("text") ? (string)clone.GetMeta("text") : string.Empty;
					Root.AddChild(clone);
					break;
				case Engine_UiPageLayout.BodyRole:
					_body = clone as MeshInstance3D;
					_contents.AddChild(clone);
					break;
				case Engine_UiPageLayout.IconRole:
					_iconPiece = clone;
					_icon = clone as MeshInstance3D ?? FirstMesh(clone);
					clone.Visible = false;
					_contents.AddChild(clone);
					break;
				case Engine_UiPageLayout.ScrollBarRole:
					_bar = clone;
					_up = Engine_UiTheme.FindByName(clone, "UpArrow") as Node3D;
					_down = Engine_UiTheme.FindByName(clone, "DownArrow") as Node3D;
					_thumb = Engine_UiTheme.FindByName(clone, "Icon") as Node3D;
					clone.Visible = false;
					Root.AddChild(clone);
					break;
				default:
					Root.AddChild(clone);
					break;
			}
		}

		GD.Print($"[template-page] {name} built from '{art.ArtSource}' — {layout.Pieces.Count - _missing.Count} of " +
			$"{layout.Pieces.Count} piece(s)" + (_missing.Count == 0 ? string.Empty : $"; NOT FOUND: {string.Join(", ", _missing)}"));
	}

	/// <summary>The page <paramref name="layout"/> states, cloned from <paramref name="art"/>; a piece the art lacks is left out and logged.</summary>
	public static Engine_UiTemplatePage Build(Engine_UiTheme art, Engine_UiPageLayout layout, Vector2? span, string name) =>
		new(art, layout, span, name);

	/// <summary>
	/// The page's contents for this frame: the title, the body and the picture by role. Only a
	/// change re-meshes; a new title or body starts the scroll at the top.
	/// </summary>
	public void Fill(IReadOnlyDictionary<string, string> values, IReadOnlyDictionary<string, uint> textures)
	{
		string title = values.TryGetValue(Engine_UiPageLayout.TitleRole, out string? t) ? t : string.Empty;
		string body = values.TryGetValue(Engine_UiPageLayout.BodyRole, out string? b) ? b : string.Empty;
		uint icon = textures.TryGetValue(Engine_UiPageLayout.IconRole, out uint k) ? k : 0u;

		if (title != _titleText)
		{
			_titleText = title;
			if (_title is not null)
			{
				_title.Transform = _titleRest;
				_art.SetMeshText(_title, title);
				FitTitle();
			}
		}

		if (body != _bodyText)
		{
			_bodyText = body;
			if (_body is not null)
			{
				_art.SetMeshText(_body, body);
			}
		}

		if (icon != _iconKey)
		{
			_iconKey = icon;
			Texture2D? picture = icon == 0u ? null : Engine_UiHostTextures.TryGet(icon);
			if (_iconPiece is not null)
			{
				_iconPiece.Visible = picture is not null && _icon is not null;
				if (picture is not null && _icon is not null)
				{
					Engine_UiSceneBuilder.SetQuadTexture(_icon, picture);
				}
			}
		}

		string key = title + "\u0001" + body;
		if (key != _key)
		{
			_key = key;
			_scroll.Rewind();
		}
	}

	/// <summary>
	/// One frame: the page rides the wide layout, the contents scroll by the held input over
	/// <paramref name="delta"/> seconds, the window clips them and the bar shows the place.
	/// </summary>
	public void Drive(double delta)
	{
		Root.Position = new Vector3(_layout.Ride * Engine_UiSceneBuilder.WideShift, 0f, 0f);

		_contents.Position = Vector3.Zero;
		float top = float.MinValue;
		float bottom = float.MaxValue;
		Extent(_contents, Transform3D.Identity, ref top, ref bottom);
		(float lead, float range) = Engine_UiPageLayout.ScrollOf(_layout.Window.W, _layout.Window.Y, top, bottom);
		float offset = _scroll.Step(Refii.Game.GameInput.RightStickY, delta, range);
		_contents.Position = new Vector3(0f, offset - lead, 0f);

		var window = new Rect2(_layout.Window.X, _layout.Window.Y,
			_layout.Window.Z - _layout.Window.X, _layout.Window.W - _layout.Window.Y);
		ClipUnder(_contents, window);
		PlaceBar();
	}

	/// <summary>
	/// The pointer's frame, before <see cref="Drive"/>: a press on the bar jumps there and drags
	/// while held; the wheel over the bar or the window scrolls, every notch taken.
	/// </summary>
	public void Pointer()
	{
		if (Engine_UiPointer.Canvas is not { } at || !Root.IsInsideTree() || !Root.IsVisibleInTree())
		{
			_drag = false;
			return;
		}

		if (_drag)
		{
			if (Input.IsMouseButtonPressed(MouseButton.Left))
			{
				_scroll.ScrollTo(BarAt(at, anyHeight: true) ?? 0f);
				return;
			}

			_drag = false;
		}

		if (BarAt(at) is { } fraction)
		{
			if (Engine_UiPointer.TakeLeft())
			{
				_drag = true;
				_scroll.ScrollTo(fraction);
			}

			if (Engine_UiPointer.WheelSteps != 0)
			{
				_scroll.AddWheel(Engine_UiPointer.TakeWheel());
			}

			return;
		}

		if (_scroll.Scrollable && Engine_UiPointer.WheelSteps != 0 && WindowOnScreen().HasPoint(at))
		{
			_scroll.AddWheel(Engine_UiPointer.TakeWheel());
		}
	}

	/// <summary>The page taken down: the next showing starts at the top.</summary>
	public void Release()
	{
		_scroll.Reset();
		_drag = false;
	}

	/// <summary>A clone of the piece's art, stood at the record's place at the art's own depth.</summary>
	private Node3D? Stand(Engine_UiPageLayout.Piece piece)
	{
		int dot = piece.Art.LastIndexOf('.');
		string name = dot < 0 ? piece.Art : piece.Art[(dot + 1)..];
		IReadOnlyList<Node3D> bearers = _art.ArtSourceNodes(name);
		for (int variant = 0; variant < bearers.Count; ++variant)
		{
			if (!Under(bearers[variant], piece.Art, dot) || _art.Art(name, variant) is not { } clone)
			{
				continue;
			}

			Node3D source = bearers[variant];
			Engine_UiTheme.StandAtSource(clone, source);
			clone.Position = new Vector3(piece.At.X, piece.At.Y, clone.Position.Z);
			clone.Name = piece.Role;

			// Every part of the piece draws at its authored opacity: the art is the file's, and a
			// pattern book parks what the master slide switches off.
			Engine_UiSceneBuilder.RestateOpacity(clone, clone.HasMeta("opacity") ? (float)clone.GetMeta("opacity") : 1f);
			Engine_UiSceneBuilder.OwnSubtreeMaterials(clone);
			Show(clone);
			return clone;
		}

		return null;
	}

	/// <summary>Whether <paramref name="node"/>'s ancestors carry the path's leading segments, open at the top.</summary>
	private static bool Under(Node node, string path, int dot)
	{
		Node? at = node.GetParent();
		int cut = dot;
		while (cut > 0)
		{
			int previous = path.LastIndexOf('.', cut - 1);
			if (at is null || at.Name.ToString() != path[(previous + 1)..cut])
			{
				return false;
			}

			at = at.GetParent();
			cut = previous;
		}

		return true;
	}

	private static void Show(Node node)
	{
		if (node is Node3D spatial)
		{
			spatial.Visible = true;
		}

		for (int i = 0, count = node.GetChildCount(); i < count; ++i)
		{
			Show(node.GetChild(i));
		}
	}

	private static MeshInstance3D? FirstMesh(Node node)
	{
		for (int i = 0, count = node.GetChildCount(); i < count; ++i)
		{
			Node child = node.GetChild(i);
			if (child is MeshInstance3D mesh)
			{
				return mesh;
			}

			if (FirstMesh(child) is { } deeper)
			{
				return deeper;
			}
		}

		return null;
	}

	/// <summary>The title kept inside the text span, about its anchor.</summary>
	private void FitTitle()
	{
		if (_title is not { Mesh: not null } title || _span is not { } span)
		{
			return;
		}

		Aabb box = _titleRest * title.GetAabb();
		int align = title.HasMeta("text_halign") ? (int)title.GetMeta("text_halign") : 0;
		float fit = Engine_UiPageLayout.FitOf(_titleRest.Origin.X, box.Position.X, box.End.X, span.X, span.Y, align);
		if (fit < 1f)
		{
			title.Transform = new Transform3D(_titleRest.Basis * Basis.FromScale(new Vector3(fit, fit, 1f)), _titleRest.Origin);
		}
	}

	/// <summary>The drawn vertical extent under <paramref name="node"/>, in the page's space.</summary>
	private static void Extent(Node node, Transform3D above, ref float top, ref float bottom)
	{
		if (node is Node3D { Visible: false })
		{
			return;
		}

		Transform3D at = node is Node3D spatial ? above * spatial.Transform : above;
		if (node is MeshInstance3D { Mesh: not null } mesh)
		{
			Aabb box = at * mesh.GetAabb();
			top = Mathf.Max(top, box.End.Y);
			bottom = Mathf.Min(bottom, box.Position.Y);
		}

		for (int i = 0, count = node.GetChildCount(); i < count; ++i)
		{
			Extent(node.GetChild(i), at, ref top, ref bottom);
		}
	}

	private void ClipUnder(Node node, Rect2 window)
	{
		if (node is MeshInstance3D { Mesh: not null } mesh && !Engine_UiTheme.IsInlineIcon(mesh))
		{
			Engine_UiClipBand.Paint(mesh, Root, window);
		}

		for (int i = 0, count = node.GetChildCount(); i < count; ++i)
		{
			ClipUnder(node.GetChild(i), window);
		}
	}

	/// <summary>
	/// The bar while the contents overflow: the whole bar back at its authored alpha, the arrows
	/// dimmed at their limit (slide 1 of 2, `sub_828C3488`, as a fade), the thumb riding the
	/// fraction between them.
	/// </summary>
	private void PlaceBar()
	{
		if (_bar is null)
		{
			return;
		}

		_bar.Visible = _scroll.Scrollable;
		if (!_scroll.Scrollable)
		{
			return;
		}

		Engine_UiSceneBuilder.FadeSubtree(_bar, 1f);
		float fraction = _scroll.Fraction;
		if (_up is not null)
		{
			Engine_UiSceneBuilder.FadeSubtree(_up, fraction > 0.01f ? 1f : 0.35f);
		}

		if (_down is not null)
		{
			Engine_UiSceneBuilder.FadeSubtree(_down, fraction < 0.99f ? 1f : 0.35f);
		}

		if (_thumb is not null && _up is not null && _down is not null)
		{
			_thumb.Position = new Vector3(
				_thumb.Position.X, Mathf.Lerp(_up.Position.Y, _down.Position.Y, fraction), _thumb.Position.Z);
		}
	}

	/// <summary>
	/// The 0..1 place a canvas point on the bar stands for — top arrow 0, bottom arrow 1 — or null
	/// off it; <paramref name="anyHeight"/> clamps a drag that has left the bar.
	/// </summary>
	private float? BarAt(Vector2 at, bool anyHeight = false)
	{
		if (_bar is not { Visible: true } || _up is null || _down is null || _thumb is null)
		{
			return null;
		}

		float top = _up.GlobalPosition.Y;
		float bottom = _down.GlobalPosition.Y;
		if (!anyHeight &&
			(Mathf.Abs(at.X - _thumb.GlobalPosition.X) > 20f || at.Y > Mathf.Max(top, bottom) + 10f ||
				at.Y < Mathf.Min(top, bottom) - 10f))
		{
			return null;
		}

		float length = top - bottom;
		return Mathf.Abs(length) <= 0.001f ? 0f : Mathf.Clamp((top - at.Y) / length, 0f, 1f);
	}

	/// <summary>The body's window where it stands on the window.</summary>
	private Rect2 WindowOnScreen()
	{
		Transform3D layout = Engine_UiSeats.LayoutTransform(Root);
		Vector3 a = layout * new Vector3(_layout.Window.X, _layout.Window.Y, 0f);
		Vector3 b = layout * new Vector3(_layout.Window.Z, _layout.Window.W, 0f);
		return Engine_UiSeats.RectToWindow(Root, new Rect2(
			Mathf.Min(a.X, b.X), Mathf.Min(a.Y, b.Y), Mathf.Abs(b.X - a.X), Mathf.Abs(b.Y - a.Y)));
	}
}
