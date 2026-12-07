using Godot;

namespace Refii.Ui;

/// <summary>
/// The screen fade, drawn. The guest's own fade is a render-command submission
/// (`sub_822C7A80`) and the renderer is off, so nothing else puts it on screen.
///
/// The guest owns the state: it starts the fade and advances it at 15 Hz. This never writes —
/// snapping the progress from the host would hang a level change, whose only way out is
/// `CmdLevelChange_Update`'s lock. What the guest draws is a full-screen axis-aligned quad,
/// alpha blended, depth test off, white source modulated by the lerped colour, so a viewport
/// `ColorRect` is the same thing. It sits at <see cref="LayerIndex"/>: above <c>GameUi</c>'s
/// layer 5, below the loading screen at 8 and videos at 10.
/// </summary>
public sealed partial class Engine_UiScreenFade : Node
{
	/// <summary>Over the UI, under the loading screen. See the class note.</summary>
	public const int LayerIndex = 7;

	/// <summary>Under <c>GameUi</c>'s layer 5; where the fade sits while <see cref="UnderUi"/>.</summary>
	public const int UnderUiLayerIndex = 4;

	/// <summary>
	/// Set while the guest has a display box up. The guest submits its fade quad BEFORE its GUI
	/// (`sub_82278DD0`: `sub_822C7A80` at 0x82278e58, the GUI's virtuals at 0x82278e90 and
	/// 0x82278ea8), so a box it opens on a black screen is read over the black. The sleep
	/// bonus notice is one: `BonusContainer.ApplyBonusesToHero` queues a message box
	/// (0x82917f1c, 0x82917f3c) between the sleep's fade out and its fade in, and over the UI
	/// the fade left a black screen waiting for A.
	/// </summary>
	public bool UnderUi { get; set; }

	/// <summary>
	/// Whether the fade stands under the UI (<see cref="UnderUi"/>): while a box the guest drew after its
	/// fade is up (<paramref name="guestBox"/>, its own display box), or a console surface the title draws
	/// over its UI (<paramref name="consoleSurface"/>). Both titles submit the fade before the GUI: Fable 2
	/// `sub_82278DD0` (above), Fable 3 GameLoop_HighFrequencyUpdate (the fader `sub_82181920` at TU3
	/// 0x82255D88 / disc `sub_82181B30` at 0x82256B58, then the GUI's virtuals at TU3 0x82255E14 / 0x82255E30,
	/// disc 0x82256BE4 / 0x82256C00).
	/// </summary>
	public static bool StandsUnderUi(bool guestBox, bool consoleSurface) => guestBox || consoleSurface;

	private CanvasLayer? _layer;
	private ColorRect? _rect;

	/// <summary>
	/// The mods' fades (<see cref="Engine_UiModFade"/>), one rect per player: over that player's
	/// half on split screen, the whole window otherwise. Under the game's own fade.
	/// </summary>
	private readonly ColorRect?[] _modRects = new ColorRect?[2];

	/// <summary>What the last poll saw, so the report is one line per change.</summary>
	/// <summary>
	/// The key over the last `[screen-fade]` line — see <see cref="Drive"/>. Nullable so the
	/// first sample cannot be mistaken for an unchanged one.
	/// </summary>
	private long? _reported;

	/// <summary>True while the fade is covering anything — for a caller that wants to know.</summary>
	public bool IsCovering { get; private set; }

	public override void _Ready()
	{
		_layer = new CanvasLayer { Name = "FadeLayer", Layer = LayerIndex };
		AddChild(_layer);

		// Full-rect anchors, not a size set once: the guest states the quad as the whole screen
		// every frame (`0,0` to `*(0x834A5FE8)`, `*(0x834A5FEC)`), so it must track a resize.
		_rect = new ColorRect
		{
			Name = "ScreenFade",
			Color = new Color(0f, 0f, 0f, 0f),
			MouseFilter = Control.MouseFilterEnum.Ignore,
			Visible = false,
		};
		_rect.SetAnchorsPreset(Control.LayoutPreset.FullRect);
		_layer.AddChild(_rect);

		for (int p = 0; p < 2; p++)
		{
			var mod = new ColorRect
			{
				Name = p == 0 ? "ModFadePlayerOne" : "ModFadePlayerTwo",
				Color = new Color(0f, 0f, 0f, 0f),
				MouseFilter = Control.MouseFilterEnum.Ignore,
				Visible = false,
			};
			_layer.AddChild(mod);
			_modRects[p] = mod;
		}

		_rect.MoveToFront();
	}

	/// <summary>
	/// One frame. Reads the guest's fade and puts the colour up. Per frame, not on the sampling
	/// cadence — a fade is a continuous ramp and would stair-step otherwise.
	/// </summary>
	private uint _cachedFadeFrame;
	private Engine_UiModel.ScreenFade _cachedFade;

	public void Drive()
	{
		if (_rect is null)
		{
			return;
		}

		DriveModFades();

		int layer = UnderUi ? UnderUiLayerIndex : LayerIndex;
		if (_layer is not null && _layer.Layer != layer)
		{
			_layer.Layer = layer;
		}

		uint guestFrame = Refii.Core.Engine_GuestFrame.Frame;
		Engine_UiModel.ScreenFade fade;
		if (guestFrame != 0u && guestFrame == _cachedFadeFrame)
		{
			fade = _cachedFade;
		}
		else
		{
			fade = Engine_UiSource.Current.GetScreenFade();
			_cachedFade = fade;
			_cachedFadeFrame = guestFrame;
		}

		// `Covers` is the guest's own early-out; unknown (no GUI object yet) blanks the same way.
		bool covering = fade.Known && fade.Covers;

		Color targetColor = covering ? fade.Colour : default;
		if (_rect.Color != targetColor)
		{
			_rect.Color = targetColor;
		}

		// Invisible screen fade (< half an 8-bit step) would be a full-screen pass for no change.
		bool wantVisible = covering && !Engine_CanvasLean.Invisible(fade.Colour.A);
		if (_rect.Visible != wantVisible)
		{
			_rect.Visible = wantVisible;
		}
		IsCovering = covering;

		// Report the lock too: `CmdLevelChange_Update` proceeds on `!IsFading() || locked`, so it
		// is what separates a wedged level change from a fade still running.
		//
		// Key first, string only on a change: a fade ramps every frame. The key quantises at the
		// two decimals the line prints, so a move too small to show does not fire a report.
		long now = covering
			? Quantised(fade.Colour.R, fade.Colour.G, fade.Colour.B, fade.Colour.A,
				fade.Progress, fade.Locked)
			: fade.Known ? 1L : 2L;

		if (_reported != now)
		{
			_reported = now;
			GD.Print(covering
				? $"[screen-fade] {fade.Colour.R:0.00},{fade.Colour.G:0.00}," +
					$"{fade.Colour.B:0.00} a{fade.Colour.A:0.00} t{fade.Progress:0.00}" +
					$"{(fade.Locked ? " LOCKED" : string.Empty)}"
				: fade.Known ? "[screen-fade] clear" : "[screen-fade] no fade object");
		}
	}

	/// <summary>
	/// The mods' per-player fades: each ramp advanced, then drawn over its player's seat — on split
	/// screen that player's half (<see cref="Engine_UiSeats.Of"/>), else the whole window with the
	/// darker of the two (a shared couch screen shows both players; alone or online one player is
	/// played here and the other's fade is never requested, Engine_UiModBoxes.PlayedHere).
	/// </summary>
	private void DriveModFades()
	{
		Engine_UiModFade.Advance(GetProcessDeltaTime());
		if (_modRects[0] is not { } one || _modRects[1] is not { } two)
		{
			return;
		}

		Vector2 window = GetWindow().GetVisibleRect().Size;
		bool split = Refii.Core.Engine_Views.Split;
		if (!split)
		{
			float alpha = Mathf.Max(Engine_UiModFade.AlphaFor(1), Engine_UiModFade.AlphaFor(2));
			Place(one, new Rect2(Vector2.Zero, window), alpha);
			Place(two, default, 0f);
			return;
		}

		Engine_UiSeats.Frame first = Engine_UiSeats.Of(window, Engine_UiSeats.Seat.PlayerOne);
		Engine_UiSeats.Frame second = Engine_UiSeats.Of(window, Engine_UiSeats.Seat.PlayerTwo);
		Place(one, new Rect2(first.Origin, first.Window), Engine_UiModFade.AlphaFor(1));
		Place(two, new Rect2(second.Origin, second.Window), Engine_UiModFade.AlphaFor(2));

		static void Place(ColorRect rect, Rect2 at, float alpha)
		{
			bool shown = alpha > 0.002f;
			if (rect.Visible != shown)
			{
				rect.Visible = shown;
			}
			if (!shown)
			{
				return;
			}

			if (rect.Position != at.Position)
			{
				rect.Position = at.Position;
			}
			if (rect.Size != at.Size)
			{
				rect.Size = at.Size;
			}
			var targetColor = new Color(0f, 0f, 0f, Mathf.Clamp(alpha, 0f, 1f));
			if (rect.Color != targetColor)
			{
				rect.Color = targetColor;
			}
		}
	}

	/// <summary>The six printed channels at the precision the line prints them, as one key.</summary>
	private static long Quantised(float r, float g, float b, float a, float t, bool locked)
	{
		static long Hundredths(float value) =>
			(long)System.MathF.Round(value * 100f, System.MidpointRounding.AwayFromZero);

		long key = 3L;
		key = (key * 1000003L) ^ Hundredths(r);
		key = (key * 1000003L) ^ Hundredths(g);
		key = (key * 1000003L) ^ Hundredths(b);
		key = (key * 1000003L) ^ Hundredths(a);
		key = (key * 1000003L) ^ Hundredths(t);
		return (key * 1000003L) ^ (locked ? 1L : 0L);
	}
}
