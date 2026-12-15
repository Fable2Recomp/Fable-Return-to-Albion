namespace Refii.Ui;

using Godot;

/// <summary>
/// The loading screen's painted sheet and its corner vignette, as both titles' guests draw them:
/// a 1280x720 picture folded into a square sheet as an upright main quad plus the remaining columns
/// stored on their side below it, and one 256-unit corner shape mirrored into each window corner,
/// placed on a window of any size by two rules: the picture COVERS the window, the furniture over it
/// is fitted by height.
/// </summary>
/// <remarks>
/// The title states its own tables as a <see cref="Fold"/> (canvas rects in its 1280x720 canvas,
/// texture rects as FRACTIONS of the sheet) and its own canvas-to-window rule as a scale and offset.
/// Every texel rect is computed from the sheet's size on the frame it is drawn, because the texture
/// pipeline swaps a sheet for an upscaled one under the same name: a region fixed in texels when the
/// art loaded addresses a quarter of the picture after the swap.
///
/// The strip's texture rect is in the strip's OWN orientation: x runs along the picture's height
/// (its u, 0 at the screen's bottom edge, rising up the screen) and y across the strip's width (its
/// v, left to right). Drawn rotated -90 degrees about the destination's bottom-left corner, local
/// (x, y) lands at screen (y, -x) from there, which is that mapping.
/// </remarks>
public static class Engine_UiLoadingArt
{
	/// <summary>The canvas both guests lay the screen out on: their 1280x720 backbuffer.</summary>
	public const float CanvasWidth = 1280f;
	public const float CanvasHeight = 720f;

	/// <summary>How far from square a sheet may be and still hold a fold (width / height within 1 ± this).</summary>
	public const float SquareTolerance = 0.2f;

	/// <summary>The whole canvas, where an unfolded picture is drawn.</summary>
	public static readonly Rect2 WholeCanvas = new(0f, 0f, CanvasWidth, CanvasHeight);

	/// <summary>
	/// The picture's rule: one uniform scale max(W/1280, H/720), centred, so the picture fills the
	/// window and what does not fit is cropped. At 960x720 it puts canvas x=160 at screen x=0, the
	/// guests' own 4:3 window (160,0)-(1120,720).
	/// </summary>
	public static (float Scale, Vector2 Offset) Cover(Vector2 window)
	{
		float scale = Mathf.Max(window.X / CanvasWidth, window.Y / CanvasHeight);
		return (scale, new Vector2(
			(window.X - CanvasWidth * scale) * 0.5f,
			(window.Y - CanvasHeight * scale) * 0.5f));
	}

	/// <summary>
	/// Cover rule constrained to <see cref="Engine_UiAspectLock.MenuMaxAspect"/> so ultrawide
	/// loading screens show the full painting inside the menu aspect frame instead of zoom-cropping.
	/// </summary>
	public static (float Scale, Vector2 Offset) CoverForMenuAspect(Vector2 window) =>
		CoverForMenuAspect(window, Engine_UiAspectLock.MenuMaxAspect);

	/// <summary>Pure overload of <see cref="CoverForMenuAspect(Vector2)"/> for unit tests.</summary>
	public static (float Scale, Vector2 Offset) CoverForMenuAspect(Vector2 window, float maxAspect)
	{
		if (window.X <= 0f || window.Y <= 0f)
		{
			return Cover(window);
		}

		float clampedWidth = float.IsFinite(maxAspect) && maxAspect > 0f
			? Mathf.Min(window.X, window.Y * maxAspect)
			: window.X;
		float scale = Mathf.Max(clampedWidth / CanvasWidth, window.Y / CanvasHeight);
		return (scale, new Vector2(
			(window.X - CanvasWidth * scale) * 0.5f,
			(window.Y - CanvasHeight * scale) * 0.5f));
	}

	/// <summary>
	/// The furniture's rule (text, spinner, icons): scale H/720, centred across, top at the window's
	/// top. Equal to <see cref="Cover"/> up to 16:9; wider than that it keeps every row on screen.
	/// </summary>
	public static (float Scale, Vector2 Offset) Furniture(Vector2 window)
	{
		float scale = window.Y / CanvasHeight;
		return (scale, new Vector2((window.X - CanvasWidth * scale) * 0.5f, 0f));
	}

	/// <summary>
	/// The furniture's rule for a title whose furniture spans canvas x <paramref name="left"/>..<paramref name="right"/>:
	/// <see cref="Furniture(Vector2)"/> while that span fits the window, and fitted by the span's width
	/// (centred both ways) on a narrower window, so no line or icon leaves the screen.
	/// </summary>
	public static (float Scale, Vector2 Offset) Furniture(Vector2 window, float left, float right)
	{
		float scale = Mathf.Min(window.Y / CanvasHeight, window.X / (right - left));
		return (scale, new Vector2(
			(window.X - (left + right) * scale) * 0.5f,
			(window.Y - CanvasHeight * scale) * 0.5f));
	}

	/// <summary>
	/// Whether the furniture spanning canvas x <paramref name="left"/>..<paramref name="right"/> lands on the picture
	/// where the guest placed it: <see cref="Cover"/> and <see cref="Furniture(Vector2, float, float)"/> give the same
	/// scale and offset (a 16:9 window). On any other window the two rules part, and a line lands on a part of the
	/// picture the guest never put text on.
	/// </summary>
	public static bool FurnitureOnThePicture(Vector2 window, float left, float right)
	{
		(float coverScale, Vector2 coverOffset) = Cover(window);
		(float scale, Vector2 offset) = Furniture(window, left, right);
		return Mathf.IsEqualApprox(coverScale, scale) && coverOffset.IsEqualApprox(offset);
	}

	/// <summary>
	/// The black under the picture: it fades with the guest's cover while a world is drawn under the screen (the
	/// guest's own fade in and out over its last frame), and is opaque from the screen's first frame while none is,
	/// where the window under it would show only its clear colour.
	/// </summary>
	public static float BackdropAlpha(float cover, bool worldUnder) => worldUnder ? Mathf.Clamp(cover, 0f, 1f) : 1f;

	/// <summary>
	/// Whether a sheet of <paramref name="sheet"/> size can hold a fold: only a square one can, so a
	/// replacement authored at the screen's aspect is drawn whole instead.
	/// </summary>
	public static bool IsFoldable(Vector2 sheet) =>
		sheet.X > 0f && sheet.Y > 0f && System.Math.Abs(sheet.X / sheet.Y - 1f) <= SquareTolerance;

	/// <summary>The fold: each quad's canvas rect and texture rect (fractions of the sheet).</summary>
	public readonly record struct Fold(Rect2 MainCanvas, Rect2 MainUv, Rect2 StripCanvas, Rect2 StripUv);

	/// <summary>One upright piece: where it lands on the window and the texels it takes.</summary>
	public readonly record struct Piece(Rect2 Screen, Rect2 Source);

	/// <summary>The strip: drawn under a -90 degree turn about <see cref="Origin"/>, at <see cref="Local"/> in the turned frame.</summary>
	public readonly record struct TurnedPiece(Vector2 Origin, Rect2 Local, Rect2 Source);

	/// <summary>A texture rect in fractions, in texels of a sheet of <paramref name="sheet"/> size. A negative extent mirrors.</summary>
	public static Rect2 Texels(Rect2 uv, Vector2 sheet) => new(uv.Position * sheet, uv.Size * sheet);

	/// <summary>A canvas rect on the window under <paramref name="scale"/> and <paramref name="offset"/>.</summary>
	public static Rect2 ToWindow(Rect2 canvas, float scale, Vector2 offset) =>
		new(offset + (canvas.Position * scale), canvas.Size * scale);

	/// <summary>The upright main quad.</summary>
	public static Piece Main(Fold fold, Vector2 sheet, float scale, Vector2 offset) =>
		new(ToWindow(fold.MainCanvas, scale, offset), Texels(fold.MainUv, sheet));

	/// <summary>A sheet drawn whole over the whole canvas.</summary>
	public static Piece Whole(Vector2 sheet, float scale, Vector2 offset) =>
		new(ToWindow(WholeCanvas, scale, offset), new Rect2(Vector2.Zero, sheet));

	/// <summary>The strip stored on its side.</summary>
	public static TurnedPiece Strip(Fold fold, Vector2 sheet, float scale, Vector2 offset)
	{
		Rect2 destination = ToWindow(fold.StripCanvas, scale, offset);
		return new TurnedPiece(
			new Vector2(destination.Position.X, destination.End.Y),
			new Rect2(0f, 0f, destination.Size.Y, destination.Size.X),
			Texels(fold.StripUv, sheet));
	}

	/// <summary>
	/// The four corners, each <paramref name="size"/> square at a window corner: the sheet as it is
	/// top-left, mirrored across x top-right, across y bottom-left, across both bottom-right.
	/// </summary>
	public static Piece[] VignetteCorners(Vector2 window, float size, Vector2 sheet)
	{
		(Vector2 At, bool FlipX, bool FlipY)[] corners =
		{
			(Vector2.Zero, false, false),
			(new Vector2(window.X - size, 0f), true, false),
			(new Vector2(0f, window.Y - size), false, true),
			(new Vector2(window.X - size, window.Y - size), true, true),
		};

		var pieces = new Piece[corners.Length];
		for (int i = 0; i < corners.Length; ++i)
		{
			(Vector2 at, bool flipX, bool flipY) = corners[i];
			pieces[i] = new Piece(
				new Rect2(at, new Vector2(size, size)),
				new Rect2(
					flipX ? sheet.X : 0f,
					flipY ? sheet.Y : 0f,
					flipX ? -sheet.X : sheet.X,
					flipY ? -sheet.Y : sheet.Y));
		}

		return pieces;
	}

	/// <summary>Draws the folded picture, its regions taken from <paramref name="sheet"/>'s size now.</summary>
	public static void DrawFold(CanvasItem into, Texture2D sheet, Fold fold, float scale, Vector2 offset)
	{
		var size = new Vector2(sheet.GetWidth(), sheet.GetHeight());
		if (size.X <= 0f || size.Y <= 0f)
		{
			return;
		}

		Piece main = Main(fold, size, scale, offset);
		into.DrawTextureRectRegion(sheet, main.Screen, main.Source);

		TurnedPiece strip = Strip(fold, size, scale, offset);
		into.DrawSetTransform(strip.Origin, -Mathf.Pi / 2f, Vector2.One);
		into.DrawTextureRectRegion(sheet, strip.Local, strip.Source);
		into.DrawSetTransform(Vector2.Zero, 0f, Vector2.One);
	}

	/// <summary>Draws a sheet whole over the whole canvas.</summary>
	public static void DrawWhole(CanvasItem into, Texture2D sheet, float scale, Vector2 offset)
	{
		var size = new Vector2(sheet.GetWidth(), sheet.GetHeight());
		if (size.X <= 0f || size.Y <= 0f)
		{
			return;
		}

		Piece whole = Whole(size, scale, offset);
		into.DrawTextureRectRegion(sheet, whole.Screen, whole.Source);
	}

	/// <summary>Draws the four corner vignettes.</summary>
	public static void DrawVignette(CanvasItem into, Texture2D corner, Vector2 window, float size)
	{
		foreach (Piece piece in VignetteCorners(window, size, new Vector2(corner.GetWidth(), corner.GetHeight())))
		{
			into.DrawTextureRectRegion(corner, piece.Screen, piece.Source);
		}
	}
}
