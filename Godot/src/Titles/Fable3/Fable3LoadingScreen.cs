namespace Refii.Titles.Fable3;

using System.Collections.Generic;
using Godot;
using Refii.Host;
using Refii.Text;
using Refii.Ui;

/// <summary>
/// Fable 3's loading screen: the art the guest chose, at the guest's own cover opacity.
/// </summary>
/// <remarks>
/// A C++ quad screen in the guest, not a presentation, so the two statements its bridge reads are
/// the whole interface (Fable3/src/hostbridge/src/level_feed.cpp, from the table
/// Fable3/src/hooks/src/loading_screen_scene.cpp states at the screen's create, destroy, update
/// and close): the screen and its fade (+0xD0 as its update leaves it, rising as it comes up and
/// falling after the close), and the art name the guest picked (stated at its decision
/// sub_82307A30, e.g. `qc010_opening.tex`). The art lives under
/// `art/gui/loadingscreens/`; a bare name is looked up there, any other spelling as stated.
///
/// THE PICTURE (sub_82308120, disc sub_823037A0) is the named sheet folded as Fable 2 folds its own
/// (<see cref="Engine_UiLoadingArt"/>): a 1280x720 picture in a 1024x1024 sheet, the main quad at
/// canvas (0,0)-(1000,720) from (0,0)-(0.9765625,0.703125) upright (0x832E15AC / 0x832E15CC, disc
/// 0x832A0B28 / 0x832A0B48), the strip at (1000,0)-(1280,720) from u 0..0.703125, v 0.7265625..1 stored
/// on its side, u rising up the screen (0x832E15EC / 0x832E160C, disc 0x832A0B68 / 0x832A0B88), both at
/// depth 10, under the four corner vignettes `Art\GUI\Frames\vignette256.tex` (256 backbuffer pixels at
/// each backbuffer corner, depth 9: the lower two mirrored by their rects and the corner turn ls+0x164 = 2,
/// 0x82308304). A kind-13 screen names no sheet (sub_8230ADF8, `cmpwi 13` at 0x8230AEBC): vignette only.
/// A sheet that is not square cannot hold the fold and is drawn whole (a replacement at the screen's aspect).
///
/// THE SCREENSHOT. Two flags make the guest draw `Art\GUI\Persistant\Screenshot.tex`, a capture of the
/// game frame, instead of the named sheet (sub_8230ADF8, disc sub_823063E8): ls+0x1A5, stated at create
/// (<see cref="Fable3LoadingStill"/>: kind 9, kind 10 under a game flag), draws it as ONE quad over the
/// whole canvas with no vignette (0x832E158C); ls+0x1A0, set by the art choice for kinds 0x11 and 0x12
/// (sub_82307A30), draws it in place of the sheet with the vignette. Godot owns the frame, so the
/// screenshot is our own frame without the UI or this screen (<see cref="Engine_UiLoadingStill"/>, Fable 2's save
/// picture too: the guest closes the asking box before the save makes the screen, and grabs from the world's
/// render scene), read back once when the screen first wants it (the named sheet when the read-back fails);
/// it is unfolded, so it is drawn whole either way.
///
/// THE BACKDROP. The black under the picture fades with the cover while a world is drawn under the screen, and is
/// opaque from the screen's first frame while none is (<see cref="Engine_UiLoadingArt.BackdropAlpha"/>): a load from
/// the splash starts with no world and rises from cover 0 over black, the window's own ground
/// (<see cref="Refii.Game.GameWindow.Ground"/>, which is also what the frames between the splash's close and this
/// screen's create show).
///
/// THE TEXT is laid out as stated (<see cref="Fable3LoadingText"/>). The guest draws its tip with no outline
/// (the tip builder sub_8230A0C0 passes the builder's outline byte 0) and no band behind it: on a 16:9 window
/// it lands on the dark lower left of the art where the guest put it. Off 16:9 the picture's rule and the
/// text's part (<see cref="Engine_UiLoadingArt.FurnitureOnThePicture"/>) and a line lands on brighter art,
/// so every line wears the builder's own outline (one canvas pixel of black at the line's alpha) there.
///
/// THE WINDOW. The guests lay out a 1280x720 backbuffer; the window is any size. The picture and the
/// vignette's size follow <see cref="Engine_UiLoadingArt.Cover"/> (uniform, centred, cropped), the
/// vignette sits at the window's corners as the guest's sits at the backbuffer's, and everything over
/// the picture (the stated quads <see cref="Fable3LoadingQuads"/>, back to front, and the lines
/// <see cref="Fable3LoadingText"/>) follows <see cref="Engine_UiLoadingArt.Furniture(Vector2, float, float)"/> over the
/// whole canvas width (the tip starts at x 65 and the spinner ends at x 1213): Fable 2's two rules, in the
/// same order, fitted by width below 16:9 so neither leaves the screen.
/// </remarks>
public partial class Fable3LoadingScreen : Control
{
	private const string ArtFolder = "art/gui/loadingscreens/";
	private const string VignetteSheet = "art/gui/frames/vignette256.tex";
	private const float VignetteSize = 256f;

	/// <summary>The kind whose screen draws no sheet (sub_8230ADF8).</summary>
	private const uint KindWithoutPicture = 13u;

	/// <summary>The kind sub_8230CB30 always answers ls+0x1A5 = 1 for (`cmpwi 9`); kind 10 is stated.</summary>
	private const uint KindStill = 9u;

	/// <summary>The kinds the art choice sets ls+0x1A0 for (sub_82307A30's switch on ls+0x170).</summary>
	private const uint KindShotA = 0x11u;
	private const uint KindShotB = 0x12u;

	/// <summary>The guest's fold, from its tables (see the remarks).</summary>
	private static readonly Engine_UiLoadingArt.Fold Fold = new(
		new Rect2(0f, 0f, 1000f, 720f),
		new Rect2(0f, 0f, 0.9765625f, 0.703125f),
		new Rect2(1000f, 0f, 280f, 720f),
		new Rect2(0f, 0.7265625f, 0.703125f, 0.2734375f));

	private ColorRect _backdrop = null!;
	private Control _picture = null!;
	private Control _text = null!;
	private Engine_UiMenuPillarbox _menuPillarbox = null!;
	private Texture2D? _art;

	/// <summary>The layers that stand out of the screenshot: the title's UI and this screen's own (Fable3Title).</summary>
	public CanvasLayer[] OutOfTheStill { get; init; } = System.Array.Empty<CanvasLayer>();

	/// <summary>Godot's frame without the UI, read back for the screen that wanted a screenshot (see the remarks).</summary>
	private Texture2D? _frame;
	private uint _frameScreen;
	private uint _kind;
	private string _loaded = string.Empty;
	private uint _screen;
	private int _drawnVersion = -1;
	private Vector2 _drawnSize;

	/// <summary>The sheets this screen has drawn, held while it stands so a collection cannot free one mid-load.</summary>
	private readonly Dictionary<string, Texture2D?> _sheets = new(System.StringComparer.OrdinalIgnoreCase);

	/// <summary>The screen and its cover in tenths over the last `[fable3-loading] cover` line; null while none stands.</summary>
	private (uint Screen, int Tenths)? _reported;

	public override void _Ready()
	{
		// Anchors AND offsets: in the tree, SetAnchorsPreset keeps the control's current rect (0x0 when new), so the
		// screen, its backdrop, art and text would all stay 0x0 and draw nothing.
		SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
		MouseFilter = MouseFilterEnum.Ignore;
		Visible = false;

		_backdrop = new ColorRect { Color = Colors.Black, MouseFilter = MouseFilterEnum.Ignore };
		_backdrop.SetAnchorsPreset(LayoutPreset.FullRect);
		AddChild(_backdrop);

		_picture = new Control { MouseFilter = MouseFilterEnum.Ignore };
		_picture.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
		_picture.Draw += DrawPicture;
		AddChild(_picture);

		_text = new Control { MouseFilter = MouseFilterEnum.Ignore };
		_text.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
		_text.Draw += DrawText;
		AddChild(_text);

		_menuPillarbox = new Engine_UiMenuPillarbox { Name = "LoadingMenuPillarbox" };
		AddChild(_menuPillarbox);
	}

	private uint _lastLoadingPollGuestFrame;

	public override void _Process(double delta)
	{
		uint guestFrame = Refii.Core.Engine_GuestFrame.Frame;
		if (!Visible && !Refii.Game.GameWorld.CoverHeld &&
			guestFrame != 0u && guestFrame == _lastLoadingPollGuestFrame)
		{
			return;
		}
		_lastLoadingPollGuestFrame = guestFrame;

		if (HostBridge.GetLoadingScreen() is not { Screen: not 0u } loading)
		{
			Visible = false;
			_menuPillarbox.UpdateBars(false, Vector2.Zero, 0f);
			Engine_UiLoadingScreen.Up = false;
			_reported = null;
			Forget();
			Fable3LoadingText.Keep(0u);
			Fable3LoadingQuads.Keep(0u);
			return;
		}

		// The art, its kind and the frame belong to one screen: the next one starts black until it chooses.
		if (loading.Screen != _screen)
		{
			Forget();
		}

		_screen = loading.Screen;
		Fable3LoadingText.Keep(_screen);
		Fable3LoadingQuads.Keep(_screen);
		if (Fable3LoadingText.Version != _drawnVersion || _text.Size != _drawnSize)
		{
			_drawnVersion = Fable3LoadingText.Version;
			_drawnSize = _text.Size;
			_text.QueueRedraw();
		}

		HostBridge.LoadingArt? art = HostBridge.GetLoadingScreenArt();
		if (art is { Name.Length: > 0 } picked &&
			!string.Equals(picked.Name, _loaded, System.StringComparison.OrdinalIgnoreCase))
		{
			_loaded = picked.Name;
			_kind = picked.Type;
			_art = Resolve(picked.Name);
			GD.Print(_art is null
				? $"[fable3-loading] the guest picked '{picked.Name}' (kind {picked.Type}) and it did not resolve"
				: $"[fable3-loading] showing '{picked.Name}' (kind {picked.Type}), sheet {_art.GetWidth()}x{_art.GetHeight()}, " +
				  (Engine_UiLoadingArt.IsFoldable(new Vector2(_art.GetWidth(), _art.GetHeight())) ? "folded" : "whole"));
		}

		// Not waited on an art name: a screen that borrows the world's scene (ls+0x1A6, the in-world save) never runs
		// the art choice (sub_823054E0 calls sub_82307A30 only for a screen with its own scene, TU3 0x82305538 /
		// 0x82305580, disc sub_82300BB0), and still draws the screenshot (sub_82308120's ls+0x1A5 branch).
		if (_frameScreen != _screen && (Still || ThroughTheFold))
		{
			_frameScreen = _screen;
			uint screen = _screen;
			string how = Still ? "ls+0x1A5: whole, no vignette" : "ls+0x1A0: with the vignette";
			Engine_UiLoadingStill.Take(this, OutOfTheStill, frame =>
			{
				if (screen != _screen)
				{
					frame?.Dispose();
					return;
				}

				_frame = frame;
				GD.Print($"[fable3-loading] screen {screen:X8} (kind {_kind}) shows a screenshot ({how}): " +
					(frame is null ? $"the frame did not read back, '{_loaded}' instead" : $"the frame without the UI, {frame.GetWidth()}x{frame.GetHeight()}"));
			});
		}

		float cover = Mathf.Clamp(loading.Fade, 0f, 1f);

		// The guest's cover (ls+0xD0) per screen, one line per tenth it crosses: the ramp is 15 updates long,
		// so a screen logs about ten lines up and ten down, and a cover that never rises logs one.
		int tenths = Mathf.RoundToInt(cover * 10f);
		if (_reported != (loading.Screen, tenths))
		{
			_reported = (loading.Screen, tenths);
			GD.Print($"[fable3-loading] screen {loading.Screen:X8} cover {cover:0.0} art '{art?.Name ?? string.Empty}' " +
				$"(kind {art?.Type ?? 0u}, picture {(_art is null ? "none" : "loaded")})");
		}

		// Every frame: the sheets' sizes are read at draw time (an upscaled swap changes them under the same name)
		// and the stated quads animate.
		_picture.QueueRedraw();

		// The picture and its furniture come and go with the cover; the black under them is Engine_UiLoadingArt.BackdropAlpha's.
		float backdrop = Engine_UiLoadingArt.BackdropAlpha(cover, Refii.Game.GameWorld.HasActiveWorld);
		bool nextVisible = cover > 0f || backdrop > 0f;
		if (backdrop != _lastAppliedBackdrop)
		{
			_lastAppliedBackdrop = backdrop;
			_backdrop.Color = new Color(0f, 0f, 0f, backdrop);
		}
		if (cover != _lastAppliedCover)
		{
			_lastAppliedCover = cover;
			Color modulate = new(1f, 1f, 1f, cover);
			_picture.Modulate = modulate;
			_text.Modulate = modulate;
		}
		if (Visible != nextVisible)
		{
			Visible = nextVisible;
		}
		if (Engine_UiLoadingScreen.Up != nextVisible)
		{
			Engine_UiLoadingScreen.Up = nextVisible;
		}
		_menuPillarbox.UpdateBars(nextVisible && (_art is not null || _frame is not null), Size, cover);
	}

	private float _lastAppliedCover = float.NaN;
	private float _lastAppliedBackdrop = float.NaN;

	public override void _ExitTree() => Engine_UiLoadingScreen.Up = false;

	/// <summary>ls+0x1A5: one whole quad of the screenshot, no vignette.</summary>
	private bool Still => _kind == KindStill || Fable3LoadingStill.For(_screen);

	/// <summary>ls+0x1A0: the screenshot in the sheet's place, under the vignette.</summary>
	private bool ThroughTheFold => _kind is KindShotA or KindShotB;

	/// <summary>The picture, the vignette and the stated quads, back to front.</summary>
	private void DrawPicture()
	{
		Vector2 window = _picture.Size;
		(float scale, Vector2 offset) = Engine_UiLoadingArt.CoverForMenuAspect(window);
		bool still = Still;
		if (_frame is not null && (still || ThroughTheFold))
		{
			Engine_UiLoadingArt.DrawWhole(_picture, _frame, scale, offset);
		}
		else if (_art is not null && _kind != KindWithoutPicture)
		{
			if (Engine_UiLoadingArt.IsFoldable(new Vector2(_art.GetWidth(), _art.GetHeight())))
			{
				Engine_UiLoadingArt.DrawFold(_picture, _art, Fold, scale, offset);
			}
			else
			{
				Engine_UiLoadingArt.DrawWhole(_picture, _art, scale, offset);
			}
		}

		if (!still && Sheet(VignetteSheet) is { } vignette)
		{
			Engine_UiLoadingArt.DrawVignette(_picture, vignette, window, VignetteSize * scale);
		}

		(scale, offset) = Engine_UiLoadingArt.Furniture(window, 0f, Engine_UiLoadingArt.CanvasWidth);
		foreach (Fable3LoadingQuads.Quad quad in Fable3LoadingQuads.For(_screen))
		{
			if (Sheet(quad.Sheet) is not { } sheet)
			{
				continue;
			}

			var size = new Vector2(sheet.GetWidth(), sheet.GetHeight());
			Rect2 screen = Engine_UiLoadingArt.ToWindow(
				new Rect2(quad.X0, quad.Y0, quad.X1 - quad.X0, quad.Y1 - quad.Y0), scale, offset);
			Rect2 source = Engine_UiLoadingArt.Texels(
				new Rect2(quad.U0, quad.V0, quad.U1 - quad.U0, quad.V1 - quad.V0), size);
			_picture.DrawTextureRectRegion(sheet, screen, source, new Color(quad.R, quad.G, quad.B, quad.A));
		}
	}

	/// <summary>The stated lines, each wrapped by our layout at the builder's box width and placed as stated.</summary>
	private void DrawText()
	{
		List<Fable3LoadingText.Line> lines = Fable3LoadingText.For(_screen);
		if (lines.Count == 0)
		{
			return;
		}

		Engine_UiFontLibrary fonts = Fable3Fonts.For(Engine_GameCulture.Current);
		(float scale, Vector2 offset) = Engine_UiLoadingArt.Furniture(_text.Size, 0f, Engine_UiLoadingArt.CanvasWidth);
		bool onItsArt = Engine_UiLoadingArt.FurnitureOnThePicture(_text.Size, 0f, Engine_UiLoadingArt.CanvasWidth);
		foreach (Fable3LoadingText.Line line in lines)
		{
			UiFont? font = fonts.Get(line.Small ? UiFontBucket.Small : UiFontBucket.Normal) ?? fonts.Get(UiFontBucket.Normal);
			if (font is null)
			{
				continue;
			}

			string[] wrapped = Engine_UiCanvasText.WrapLines(font, line.Text, Fable3LoadingText.WrapWidth * scale, scale);
			float height = font.Font.LineHeight * scale;
			float top = offset.Y + (line.Y * scale) - (line.Vertical == 0 ? wrapped.Length * height * 0.5f : 0f);
			float x = offset.X + (line.X * scale);
			(float r, float g, float b, float a) = line.Colour;
			var colour = new Color(r, g, b, a);
			var outline = new Color(0f, 0f, 0f, a);
			for (int i = 0; i < wrapped.Length; ++i)
			{
				if (wrapped[i].Length == 0)
				{
					continue;
				}

				float width = Engine_UiCanvasText.Measure(font, wrapped[i]) * scale;
				float left = line.Horizontal switch
				{
					0 => x - (width * 0.5f),
					2 => x - width,
					_ => x,
				};
				var at = new Vector2(left, top + (i * height));
				if (line.Outline || !onItsArt)
				{
					foreach (Vector2 step in new[] { Vector2.Left, Vector2.Right, Vector2.Up, Vector2.Down })
					{
						Engine_UiCanvasText.DrawLine(_text, font, wrapped[i], at + (step * scale), scale, outline);
					}
				}

				Engine_UiCanvasText.DrawLine(_text, font, wrapped[i], at, scale, colour);
			}
		}
	}

	/// <summary>Drops what belonged to the last screen.</summary>
	private void Forget()
	{
		if (_frameScreen != 0u)
		{
			Engine_UiLoadingStill.Drop();
		}

		_screen = 0u;
		_loaded = string.Empty;
		_kind = 0u;
		_art = null;
		_frame?.Dispose();
		_frame = null;
		_frameScreen = 0u;
		_sheets.Clear();
	}

	/// <summary>A sheet by its guest path, resolved once per screen.</summary>
	private Texture2D? Sheet(string path)
	{
		if (!_sheets.TryGetValue(path, out Texture2D? sheet))
		{
			sheet = Fable3Art.Load(path);
			_sheets[path] = sheet;
		}

		return sheet;
	}

	private static Texture2D? Resolve(string stated)
	{
		string path = stated.Replace('\\', '/').ToLowerInvariant();
		return Fable3Art.Load(path) ?? (path.Contains('/') ? null : Fable3Art.Load(ArtFolder + path));
	}
}
