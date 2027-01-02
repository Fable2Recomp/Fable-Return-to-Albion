using System;
using System.Collections.Generic;
using Godot;

namespace Refii.Ui;

/// <summary>
/// The world-space icon class — property signs, income and gift gold, opinion splashes, quest
/// markers, dog points, NPC status — which the guest draws through its renderer rather than on
/// a HUD element (`sub_823DDF90` files them separately from the pooled kinds; `sub_82261B70`
/// submits three primitives per icon). Godot draws them here from the guest's own objects: the
/// cached world anchor, the tweened scale, the RGBA the fade writes, the texture hash and the
/// two text lines. Layout per the guest's draw: title on the anchor, icon above it, amount
/// to the icon's right.
/// </summary>
public sealed partial class Engine_HudWorldSprites : Node3D
{
	// Static names: a string literal passed as a StringName is a new finalizable object per call,
	// and these are written for every sprite every frame.
	private static readonly StringName Param_tint = "tint";
	private static readonly StringName Param_sight_depth = "sight_depth";
	private static readonly StringName Param_sight_map = "sight_map";
	private static readonly StringName Param_tex = "tex";
	private static readonly StringName Param_glyphs = "glyphs";
	private static readonly StringName Param_atlas = "atlas";
	private static readonly StringName Param_sight_view = "sight_view";
	private static readonly StringName Param_outline = "outline";
	private static readonly StringName Param_supersample = "supersample";
	private static readonly StringName Meta_text_style = "text_style";

	/// <summary>Resolves a lowercase resource hash to a texture, or null.</summary>
	public Func<uint, Texture2D?>? ResolveTexture { get; set; }

	/// <summary>Optional non-blocking check indicating whether <paramref name="hash"/> is already cached in memory.</summary>
	public Func<uint, bool>? IsTextureCached { get; set; }

	/// <summary>True when one or more cold icon textures were deferred to the next frame.</summary>
	public bool HasDeferredTextures { get; private set; }

	public Engine_UiTheme? Theme { get; set; }

	/// <summary>
	/// The view the icons are projected through, for the line-of-sight depth: 0 the window's or
	/// player one's, 1 player two's on split screen. Set before the first feed.
	/// </summary>
	public int SightView { get; set; }

	/// <summary>One live icon.</summary>
	/// <param name="Object">
	/// The guest's sprite object — the icon's identity for its lifetime, and the pool's key. The
	/// pool used to key on (type, entity) with an "entity" that was the same word on every
	/// sprite, so twenty hearts shared one node and the last in the vector was the one drawn.
	/// </param>
	/// <param name="Entity">The entity the icon is anchored on, or 0.</param>
	/// <param name="Badge">
	/// A mark drawn inside the icon: the player a relationship heart is for ("1" or "2") when both
	/// players' hearts share one screen. Empty for none.
	/// </param>
	/// <param name="Texture">
	/// An icon's own texture, in place of one resolved by hash: a mod's marker
	/// (<see cref="Engine_HudModMarkers"/>). Null for the hash's.
	/// </param>
	/// <param name="Meter">A bar under the icon and title: a mod's world meter (<see cref="Engine_HudModMarkers"/>). Null for none.</param>
	/// <param name="Nudge">
	/// Added to the anchor's place, in seat canvas units: the guest's own screen offset from the anchor
	/// (<see cref="Engine_HudScreenOffset"/>). Zero for a sprite placed at its anchor.
	/// </param>
	public readonly record struct Sprite(
		uint Type, uint TextureHash, Color Colour, uint Entity, Vector3 Anchor, float Scale,
		string Title, string Opinion, uint Object = 0, string Badge = "", Texture2D? Texture = null, Bar? Meter = null,
		Vector2 Nudge = default);

	/// <summary>A world meter's bar: the fill and the trail (fractions of the bar, 0..1) and the fill's colour.</summary>
	public readonly record struct Bar(float Fill, float Trail, Color Colour);

	/// <summary>A world meter's bar at size 1, in HUD canvas units, and the gap between it and the title above.</summary>
	public const float BarWidth = 64f;
	public const float BarHeight = 7f;
	private const float BarGap = 3f;

	/// <summary>The bar's back (and its 1-unit rim) and the trail a drop leaves.</summary>
	private static readonly Color BarBack = new(0.05f, 0.04f, 0.03f, 0.78f);
	private static readonly Color BarTrail = new(0.98f, 0.86f, 0.62f, 0.85f);

	private static ImageTexture? _white;

	/// <summary>One white texel: the bar's quads are the marker material tinted, so the line-of-sight test hides them with their marker.</summary>
	private static ImageTexture White()
	{
		if (_white is null)
		{
			Image image = Image.CreateEmpty(4, 4, false, Image.Format.Rgba8);
			image.Fill(Colors.White);
			_white = Refii.Textures.Engine_TextureUpload.CreateTexture(image);
			Refii.Textures.Engine_TextureUpload.RetireTransientImage(image);
		}

		return _white;
	}

	/// <summary>Where one icon falls this frame.</summary>
	/// <param name="Canvas">HUD canvas units.</param>
	/// <param name="SightDepth">The anchor's depth in the scene capture the marker shader tests each
	/// pixel against; 0 untested.</param>
	/// <param name="SightMap">From the window's uv to that capture's: scale.xy, offset.zw.</param>
	public readonly record struct Placed(Vector2 Canvas, float SightDepth, Vector4 SightMap);

	/// <summary>
	/// Places a guest world anchor, or null when it is behind the camera. Asked from
	/// <see cref="PlaceNow"/> / late <see cref="_Process"/>, so it must read the camera when called.
	/// </summary>
	public Func<Vector3, uint, Placed?>? Place { get; set; }

	/// <summary>
	/// Places an already-interpolated Godot world position on the HUD canvas, or null when behind
	/// the camera. Preferred over <see cref="Place"/> so display-rate anchor smoothing is preserved.
	/// </summary>
	public Func<Vector3, Placed?>? PlaceWorld { get; set; }

	private sealed class Drawn
	{
		public uint Key { get; set; }
		public required Node3D Node { get; init; }
		public required MeshInstance3D Icon { get; init; }
		public required ShaderMaterial IconMaterial { get; init; }
		public required MeshInstance3D Title { get; init; }
		public required MeshInstance3D Opinion { get; init; }
		public required MeshInstance3D Badge { get; init; }

		/// <summary>A world meter's back, trail and fill quads, built on the first sprite that carries a bar.</summary>
		public MeshInstance3D[]? Bar { get; set; }
		public ShaderMaterial[]? BarMaterials { get; set; }
		public ShaderMaterial? TitleMaterial { get; set; }
		public ShaderMaterial? OpinionMaterial { get; set; }
		public ShaderMaterial? BadgeMaterial { get; set; }
		public string? ShownBadge { get; set; }
		public Sprite Stated { get; set; }
		public uint ShownTexture { get; set; }

		/// <summary>The sprite's own texture put on the quad (<see cref="Sprite.Texture"/>).</summary>
		public Texture2D? ShownOwn { get; set; }
		public string? ShownTitle { get; set; }
		public string? ShownOpinion { get; set; }
		public Color ShownRgb { get; set; } = Colors.Transparent;
		public bool Used { get; set; }
		public float DrawnScale { get; set; } = float.NaN;
		public float DrawnAlpha { get; set; } = float.NaN;
		public Vector2 LastCanvas { get; set; } = new(float.NaN, float.NaN);
		public float LastSightDepth { get; set; } = float.NaN;
		public Vector4 LastSightMap { get; set; }
		public float LastPieceScale { get; set; } = float.NaN;
		public float LastSize { get; set; } = float.NaN;
		public float LastTitleHeight { get; set; } = float.NaN;
		public Color LastColour { get; set; } = new(float.NaN, float.NaN, float.NaN, float.NaN);
	}

	public const int MaxPooledMarkers = 24;

	private readonly Dictionary<uint, Drawn> _drawn = new();
	private readonly Stack<Drawn> _pool = new();
	private readonly Engine_HudAnchorTracker _anchorTracker = new();
	private ulong _lastPlacedFrame = ulong.MaxValue;
	private static readonly int[] _shownByView = new int[2];

	/// <summary>Number of currently live world sprites tracked by this layer.</summary>
	public int ActiveCount => _drawn.Count;

	/// <summary>Number of inactive marker hierarchies held in the reuse pool.</summary>
	public int PoolCount => _pool.Count;

	/// <summary>Caps cold unpooled marker node builds off load cover so crowds don't stall movement frames.</summary>
	public static bool ShouldDeferUnpooledBuild(int unpooledBuiltThisFrame, bool loadCoverHeld, int maxUnpooledPerFrame = 2) =>
		!loadCoverHeld && unpooledBuiltThisFrame >= maxUnpooledPerFrame;

	/// <summary>Caps cold sprite texture decodes/uploads off load cover so combat spikes spread across frames.</summary>
	public static bool ShouldDeferColdTextureLoad(int loadedThisFrame, bool loadCoverHeld, int maxPerFrame = 2) =>
		!loadCoverHeld && loadedThisFrame >= maxPerFrame;

	/// <summary>Whether <paramref name="view"/> currently has any world-space HUD markers placed on screen.</summary>
	public static bool HasActiveSprites(int view) =>
		(uint)view < 2u && System.Threading.Volatile.Read(ref _shownByView[view]) > 0;

	private static readonly Shader MarkerShader =
		GD.Load<Shader>("res://src/Engine/ui/ui_world_marker.gdshader");

	/// <summary>
	/// Fallback after <c>GameUi</c> (875): Fable 2 invokes <see cref="PlaceNow"/> directly after
	/// <c>Feed</c> and before <c>DriveHudRate</c>; Fable 3 (priority 0) relies on this fallback.
	/// </summary>
	public override void _Ready() => ProcessPriority = 880;

	/// <summary>Monotonically increments whenever any marker's visibility, transform, text, or tint changes.</summary>
	public ulong VisualGeneration { get; private set; }

	/// <summary>Resolved once per hash — a miss is remembered too, so it is never retried per frame.</summary>
	private readonly Dictionary<uint, Texture2D?> _textures = new();

	private Texture2D? TextureFor(uint hash)
	{
		if (hash == 0)
		{
			return null;
		}

		if (!_textures.TryGetValue(hash, out Texture2D? texture))
		{
			texture = ResolveTexture?.Invoke(hash);
			_textures[hash] = texture;
		}

		return texture;
	}
	private readonly List<uint> _stale = new();

	/// <summary>The first placed sprite this frame, for the report only.</summary>
	private (Vector3 Anchor, Vector2 Canvas, float Scale, Color Colour)? _lastCanvas;
	private string _reported = string.Empty;

	/// <summary>The icon square at size 1 — `sub_822782C8` lays it out `50 * size` wide.</summary>
	public const float IconSize = 50f;

	/// <summary>The two text lines' point size.</summary>
	public const int TextSize = 18;

	/// <summary>Debug/isolation toggle to suppress 3D world-space HUD sprites.</summary>
	public static bool Suppressed { get; set; }

	/// <summary>
	/// Takes this frame's icons: builds, re-texts and retires. Placement is NOT done here — see
	/// <see cref="_Process"/>.
	/// </summary>
	public void Feed(IReadOnlyList<Sprite> sprites)
	{
		foreach (Drawn drawn in _drawn.Values)
		{
			drawn.Used = false;
		}

		if (Suppressed || Refii.Core.Engine_RdHealth.IsDeviceLost)
		{
			foreach (Drawn drawn in _drawn.Values)
			{
				if (drawn.Node.Visible)
				{
					drawn.Node.Visible = false;
					++VisualGeneration;
				}
			}
			return;
		}

		bool loadCoverHeld = Refii.Core.Engine_ServerSyncs.LoadCoverActive;
		int unpooledBuiltThisFrame = 0;
		int coldTexturesLoaded = 0;
		HasDeferredTextures = false;
		foreach (Sprite sprite in sprites)
		{
			// An icon with no object word (an older bridge) still gets a key of its own.
			uint key = sprite.Object != 0u
				? sprite.Object
				: unchecked((sprite.Type * 0x9E3779B1u) ^ sprite.Entity ^ (uint)sprite.Anchor.GetHashCode());
			if (!_drawn.TryGetValue(key, out Drawn? drawn))
			{
				if (_pool.Count > 0)
				{
					drawn = _pool.Pop();
					ResetPooled(drawn, sprite, key);
				}
				else
				{
					if (ShouldDeferUnpooledBuild(unpooledBuiltThisFrame, loadCoverHeld))
					{
						continue;
					}

					drawn = Build(sprite, key);
					++unpooledBuiltThisFrame;
				}
				drawn.Key = key;
				_drawn[key] = drawn;
				++VisualGeneration;
			}

			drawn.Used = true;
			drawn.Stated = sprite;

			if (sprite.Texture is { } own)
			{
				if (!ReferenceEquals(own, drawn.ShownOwn))
				{
					drawn.ShownOwn = own;
					drawn.IconMaterial.SetShaderParameter(Param_tex, own);
					++VisualGeneration;
				}
			}
			else if (sprite.TextureHash != 0u && sprite.TextureHash != drawn.ShownTexture)
			{
				bool inLocal = _textures.TryGetValue(sprite.TextureHash, out Texture2D? localTex);
				bool inHost = inLocal || (IsTextureCached?.Invoke(sprite.TextureHash) ?? false);
				if (!inHost && ShouldDeferColdTextureLoad(coldTexturesLoaded, loadCoverHeld))
				{
					HasDeferredTextures = true;
				}
				else
				{
					if (!inHost)
					{
						++coldTexturesLoaded;
					}

					if ((inLocal ? localTex : TextureFor(sprite.TextureHash)) is { } texture)
					{
						drawn.ShownTexture = sprite.TextureHash;
						drawn.IconMaterial.SetShaderParameter(Param_tex, texture);
						++VisualGeneration;
					}
				}
			}

			// Re-meshed on a change of STRING or RGB only. The fade is the tint's alpha, written
			// per frame below; repainting on every alpha step re-laid-out twenty labels a frame
			// whenever a crowd's icons faded together.
			var rgb = new Color(sprite.Colour.R, sprite.Colour.G, sprite.Colour.B, 1f);
			if (Theme is not null && (sprite.Title != drawn.ShownTitle || rgb != drawn.ShownRgb))
			{
				drawn.ShownTitle = sprite.Title;
				drawn.TitleMaterial = Text(drawn.Title, sprite.Title, rgb, horizontalAlign: 1, iconText: true);
				++VisualGeneration;
			}

			if (Theme is not null && (sprite.Opinion != drawn.ShownOpinion || rgb != drawn.ShownRgb))
			{
				drawn.ShownOpinion = sprite.Opinion;
				drawn.OpinionMaterial = Text(drawn.Opinion, sprite.Opinion, rgb, horizontalAlign: 0, iconText: true);
				++VisualGeneration;
			}

			if (Theme is not null && sprite.Badge != drawn.ShownBadge)
			{
				drawn.ShownBadge = sprite.Badge;
				drawn.BadgeMaterial = Text(drawn.Badge, sprite.Badge, Colors.White, horizontalAlign: 1);
				++VisualGeneration;
			}

			drawn.ShownRgb = rgb;
		}

		// An icon the guest has dropped returns to the pool (up to MaxPooledMarkers) so camera turns
		// and crowd proximity don't churn Node3D/MeshInstance3D allocs or QueueFree teardown.
		_stale.Clear();
		foreach ((uint key, Drawn drawn) in _drawn)
		{
			if (!drawn.Used)
			{
				if (drawn.Node.Visible)
				{
					++VisualGeneration;
				}
				if (_pool.Count < MaxPooledMarkers)
				{
					drawn.Node.Visible = false;
					_pool.Push(drawn);
				}
				else
				{
					drawn.Node.QueueFree();
				}
				_stale.Add(key);
			}
		}

		foreach (uint key in _stale)
		{
			_drawn.Remove(key);
		}
	}

	/// <summary>
	/// Paints one line and hands it the marker material, so text is hidden with its icon. The icon's
	/// own title and opinion (<paramref name="iconText"/>) draw at the title's
	/// <see cref="Engine_UiTextContract.WorldIconTextStyle"/>, outlined where the contract outlines
	/// it; the badge is ours and unstyled.
	/// </summary>
	private ShaderMaterial? Text(MeshInstance3D label, string value, Color rgb, int horizontalAlign, bool iconText = false)
	{
		Engine_UiTextContract contract = Theme!.Fonts?.Contract ?? Engine_UiTextContract.Active;
		int style = iconText ? contract.WorldIconTextStyle : 3;
		if (style != 3)
		{
			label.SetMeta(Meta_text_style, style);
		}

		Theme.Paint(label, value, TextSize, rgb,
			horizontalAlign: horizontalAlign, verticalAlign: 1, boxWidth: 0f, boxHeight: 0f, wrapMode: 0);
		if (label.Mesh is null || label.MaterialOverride is not ShaderMaterial painted)
		{
			return null;
		}

		var material = new ShaderMaterial { Shader = MarkerShader };
		material.SetShaderParameter(Param_tex, painted.GetShaderParameter(Param_atlas));
		material.SetShaderParameter(Param_glyphs, true);
		material.SetShaderParameter(Param_sight_view, SightView);
		if (contract.Outlined(style))
		{
			material.SetShaderParameter(Param_outline, true);
			material.SetShaderParameter(Param_supersample, painted.GetShaderParameter(Param_supersample));
		}

		label.MaterialOverride = material;
		return material;
	}

	/// <summary>
	/// Places every live icon against the camera as it stands NOW, and states each one's line of
	/// sight. The guest's stack, bottom up: the title sits on the anchor, the icon square is
	/// centred above the title, and the amount hangs off the icon's right edge, centred on it
	/// (`sub_821DEB48` / `sub_822782C8` / `sub_821D6078`). The quad is drawn grey 0.7 at the fade
	/// alpha; the text carries the stated colour at the same alpha.
	/// </summary>
	/// <summary>
	/// A mod's size for this widget (<c>ui/hud.json</c> <c>scale</c>, <see cref="Engine_HudWidgets"/>):
	/// each mark is drawn this much larger about its own point; 1 is the game's.
	/// </summary>
	public float PieceScale { get; set; } = 1f;

	public override void _ExitTree()
	{
		if ((uint)SightView < 2u)
		{
			System.Threading.Volatile.Write(ref _shownByView[SightView], 0);
		}
		_anchorTracker.Clear();
		_drawn.Clear();
		_pool.Clear();
	}

	public override void _Process(double delta) => PlaceNow(delta);

	/// <summary>
	/// Places every live sprite at interpolated host frame rate. Guarded per process frame so
	/// calling directly from <c>GameUi.DriveWorldIcons</c> skips the fallback <see cref="_Process"/>.
	/// </summary>
	public void PlaceNow(double delta)
	{
		ulong frame = Engine.GetProcessFrames();
		if (_lastPlacedFrame == frame)
		{
			return;
		}
		_lastPlacedFrame = frame;

		if (_drawn.Count == 0)
		{
			_anchorTracker.Clear();
			Shown = 0;
			if ((uint)SightView < 2u)
			{
				System.Threading.Volatile.Write(ref _shownByView[SightView], 0);
			}
			if (_reported.Length != 0 && _reported != "none")
			{
				Report(0);
			}
			return;
		}

		uint guestTick = Refii.Core.Engine_TickClock.GuestGameTick;
		ulong nowUsec = Refii.Entities.Engine_DrawnFrame.NowUsec;
		double drawTick = Refii.Entities.Engine_DrawnFrame.DrawTick;

		_lastCanvas = null;
		int shown = 0;
		foreach (Drawn drawn in _drawn.Values)
		{
			Sprite sprite = drawn.Stated;
			float targetScale = sprite.Scale;
			float targetAlpha = sprite.Colour.A;
			drawn.DrawnScale = float.IsNaN(drawn.DrawnScale)
				? targetScale
				: Engine_HudAnchorTracker.SmoothTowards(drawn.DrawnScale, targetScale, (float)delta, 18f);
			drawn.DrawnAlpha = float.IsNaN(drawn.DrawnAlpha)
				? targetAlpha
				: Engine_HudAnchorTracker.SmoothTowards(drawn.DrawnAlpha, targetAlpha, (float)delta, 18f);

			Placed? placed = null;
			if (drawn.DrawnScale > 0.001f && drawn.DrawnAlpha > 0.004f)
			{
				if (PlaceWorld is not null)
				{
					Vector3 world = _anchorTracker.ResolveWorldPosition(
						drawn.Key, sprite.Anchor, sprite.Entity, guestTick, nowUsec, drawTick, frame);
					placed = PlaceWorld(world);
				}
				else
				{
					placed = Place?.Invoke(sprite.Anchor, sprite.Entity);
				}
			}

			if (placed is { } anchored)
			{
				placed = anchored with { Canvas = anchored.Canvas + sprite.Nudge };
			}

			if (placed is not { } at)
			{
				if (drawn.Node.Visible)
				{
					drawn.Node.Visible = false;
					++VisualGeneration;
				}
				continue;
			}

			++shown;
			Color drawnColour = new(sprite.Colour.R, sprite.Colour.G, sprite.Colour.B, drawn.DrawnAlpha);
			_lastCanvas ??= (sprite.Anchor, at.Canvas, drawn.DrawnScale, drawnColour);
			if (!drawn.Node.Visible)
			{
				drawn.Node.Visible = true;
				++VisualGeneration;
			}
			if (!drawn.LastCanvas.IsEqualApprox(at.Canvas))
			{
				drawn.LastCanvas = at.Canvas;
				drawn.Node.Position = new Vector3(at.Canvas.X, at.Canvas.Y, 0f);
				++VisualGeneration;
			}
			if (!Mathf.IsEqualApprox(drawn.LastPieceScale, PieceScale))
			{
				drawn.LastPieceScale = PieceScale;
				drawn.Node.Scale = new Vector3(PieceScale, PieceScale, 1f);
				++VisualGeneration;
			}

			bool iconVisible = sprite.Texture is not null || sprite.TextureHash != 0u;
			if (drawn.Icon.Visible != iconVisible)
			{
				drawn.Icon.Visible = iconVisible;
				++VisualGeneration;
			}

			float size = Mathf.Max(IconSize * drawn.DrawnScale, 0.001f);
			float barLift = PlaceBar(drawn, sprite, drawn.DrawnScale, drawn.DrawnAlpha, at);
			float titleHeight = sprite.Title.Length > 0 ? TextSize : 0f;
			bool badgeVisible = sprite.Badge.Length != 0;
			if (drawn.Badge.Visible != badgeVisible)
			{
				drawn.Badge.Visible = badgeVisible;
				++VisualGeneration;
			}

			if (!Mathf.IsEqualApprox(drawn.LastSize, size) || !Mathf.IsEqualApprox(drawn.LastTitleHeight, titleHeight + barLift))
			{
				drawn.LastSize = size;
				drawn.LastTitleHeight = titleHeight + barLift;
				// A world meter's bar sits on the anchor; the title and the icon stack above it.
				drawn.Icon.Scale = new Vector3(size, size, 1f);
				drawn.Icon.Position = new Vector3(0f, barLift + titleHeight + (size * 0.5f), 0f);
				drawn.Title.Position = new Vector3(0f, barLift + (titleHeight * 0.5f), 1f);
				drawn.Opinion.Position = new Vector3((size * 0.5f) + 4f, barLift + titleHeight + (size * 0.5f), 1f);
				// The badge sits in the icon's middle, sized with it.
				float badgeScale = size / IconSize;
				drawn.Badge.Position = new Vector3(0f, barLift + titleHeight + (size * 0.5f), 2f);
				drawn.Badge.Scale = new Vector3(badgeScale, badgeScale, 1f);
				++VisualGeneration;
			}

			bool colourChanged = !drawn.LastColour.IsEqualApprox(drawnColour);
			bool sightChanged = drawn.LastSightDepth != at.SightDepth || drawn.LastSightMap != at.SightMap;
			if (colourChanged)
			{
				drawn.LastColour = drawnColour;
				drawn.IconMaterial.SetShaderParameter(Param_tint, new Color(0.7f, 0.7f, 0.7f, drawn.DrawnAlpha));
				++VisualGeneration;
			}
			if (sightChanged)
			{
				drawn.LastSightDepth = at.SightDepth;
				drawn.LastSightMap = at.SightMap;
				StateSight(drawn.IconMaterial, at);
				++VisualGeneration;
			}

			// The marker material carries the text's colour: `Paint`'s own material, which held
			// it, was replaced.
			Color ink = drawnColour;
			if (drawn.TitleMaterial is { } title)
			{
				if (colourChanged) title.SetShaderParameter(Param_tint, ink);
				if (sightChanged) StateSight(title, at);
			}

			if (drawn.OpinionMaterial is { } opinion)
			{
				if (colourChanged) opinion.SetShaderParameter(Param_tint, ink);
				if (sightChanged) StateSight(opinion, at);
			}

			if (drawn.BadgeMaterial is { } badge)
			{
				if (colourChanged) badge.SetShaderParameter(Param_tint, new Color(1f, 1f, 1f, drawn.DrawnAlpha));
				if (sightChanged) StateSight(badge, at);
			}
		}

		_anchorTracker.PruneStale(frame);
		Shown = shown;
		if ((uint)SightView < 2u)
		{
			System.Threading.Volatile.Write(ref _shownByView[SightView], shown);
		}
		Report(shown);
	}

	/// <summary>How many sprites the last frame placed on screen.</summary>
	public int Shown { get; private set; }

	/// <summary>
	/// A world meter's three quads placed for this frame — back (with its rim), trail, fill, left
	/// to right from the bar's left edge, sized by the sprite's scale and faded and sight-tested with
	/// it — and the height the stack above it is lifted by; 0 (and the quads hidden) with no bar.
	/// </summary>
	private float PlaceBar(Drawn drawn, Sprite sprite, float drawnScale, float drawnAlpha, in Placed at)
	{
		if (sprite.Meter is not { } bar)
		{
			if (drawn.Bar is { } idle)
			{
				foreach (MeshInstance3D quad in idle)
				{
					if (quad.Visible)
					{
						quad.Visible = false;
						++VisualGeneration;
					}
				}
			}

			return 0f;
		}

		if (drawn.Bar is null)
		{
			drawn.Bar = new MeshInstance3D[3];
			drawn.BarMaterials = new ShaderMaterial[3];
			for (int i = 0; i < 3; ++i)
			{
				var material = new ShaderMaterial { Shader = MarkerShader };
				material.SetShaderParameter(Param_tex, White());
				material.SetShaderParameter(Param_sight_view, SightView);
				drawn.BarMaterials[i] = material;
				drawn.Bar[i] = new MeshInstance3D
				{
					Name = i switch { 0 => "BarBack", 1 => "BarTrail", _ => "BarFill" },
					Mesh = new QuadMesh { Size = Vector2.One },
					MaterialOverride = material,
					CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
				};
				drawn.Node.AddChild(drawn.Bar[i]);
			}
		}

		float width = BarWidth * Mathf.Max(drawnScale, 0.001f);
		float height = Mathf.Max(BarHeight * drawnScale, 3f);
		float alpha = drawnAlpha;
		float left = -width * 0.5f;
		float fill = Mathf.Clamp(bar.Fill, 0f, 1f);
		float trail = Mathf.Clamp(Mathf.Max(bar.Trail, fill), 0f, 1f);
		(float From, float To, Color Tint, float Z)[] parts =
		{
			(left - 1f, left + width + 1f, BarBack, 0f),
			(left, left + (width * trail), BarTrail, 0.5f),
			(left, left + (width * fill), bar.Colour, 1f),
		};
		for (int i = 0; i < 3; ++i)
		{
			MeshInstance3D quad = drawn.Bar[i];
			ShaderMaterial material = drawn.BarMaterials![i];
			(float from, float to, Color tint, float z) = parts[i];
			float span = to - from;
			bool shown = span > 0.01f;
			if (quad.Visible != shown)
			{
				quad.Visible = shown;
				++VisualGeneration;
			}
			if (!shown)
			{
				continue;
			}

			float tall = i == 0 ? height + 2f : height;
			var barScale = new Vector3(span, tall, 1f);
			var barPos = new Vector3(from + (span * 0.5f), height * 0.5f, z);
			if (!quad.Scale.IsEqualApprox(barScale) || !quad.Position.IsEqualApprox(barPos))
			{
				quad.Scale = barScale;
				quad.Position = barPos;
				++VisualGeneration;
			}
			material.SetShaderParameter(Param_tint, new Color(tint.R, tint.G, tint.B, tint.A * alpha));
			StateSight(material, at);
		}

		return height + BarGap;
	}

	private static void StateSight(ShaderMaterial material, in Placed at)
	{
		material.SetShaderParameter(Param_sight_depth, at.SightDepth);
		material.SetShaderParameter(Param_sight_map, at.SightMap);
	}

	private Drawn Build(Sprite sprite, uint key)
	{
		var node = new Node3D { Name = $"Sprite{sprite.Type}_{key:X8}", Visible = false };
		AddChild(node);

		var material = new ShaderMaterial { Shader = MarkerShader };
		material.SetShaderParameter(Param_sight_view, SightView);
		if (TextureFor(sprite.TextureHash) is { } texture)
		{
			material.SetShaderParameter(Param_tex, texture);
		}

		// HUD markers cast no shadow.
		var icon = new MeshInstance3D
		{
			Name = "Icon",
			Mesh = new QuadMesh { Size = Vector2.One },
			MaterialOverride = material,
			CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
		};
		node.AddChild(icon);

		var title = new MeshInstance3D { Name = "Title", CastShadow = GeometryInstance3D.ShadowCastingSetting.Off };
		node.AddChild(title);
		var opinion = new MeshInstance3D { Name = "Opinion", CastShadow = GeometryInstance3D.ShadowCastingSetting.Off };
		node.AddChild(opinion);
		var badge = new MeshInstance3D { Name = "Badge", CastShadow = GeometryInstance3D.ShadowCastingSetting.Off, Visible = false };
		node.AddChild(badge);

		return new Drawn
		{
			Node = node, Icon = icon, IconMaterial = material, Title = title, Opinion = opinion, Badge = badge,
			ShownTexture = sprite.TextureHash,
		};
	}

	private void ResetPooled(Drawn drawn, Sprite sprite, uint key)
	{
		drawn.Node.Name = $"Sprite{sprite.Type}_{key:X8}";
		drawn.Node.Visible = false;
		drawn.Title.Mesh = null;
		drawn.Title.MaterialOverride = null;
		drawn.Title.Visible = true;
		drawn.TitleMaterial = null;
		drawn.Opinion.Mesh = null;
		drawn.Opinion.MaterialOverride = null;
		drawn.Opinion.Visible = true;
		drawn.OpinionMaterial = null;
		drawn.Badge.Mesh = null;
		drawn.Badge.MaterialOverride = null;
		drawn.Badge.Visible = false;
		drawn.BadgeMaterial = null;
		if (drawn.Bar is { } bars)
		{
			for (int i = 0; i < bars.Length; i++)
			{
				bars[i].Visible = false;
			}
		}

		drawn.ShownTexture = 0u;
		drawn.ShownOwn = null;
		drawn.ShownTitle = null;
		drawn.ShownOpinion = null;
		drawn.ShownBadge = null;
		drawn.ShownRgb = Colors.Transparent;
		drawn.DrawnScale = float.NaN;
		drawn.DrawnAlpha = float.NaN;
		drawn.LastCanvas = new Vector2(float.NaN, float.NaN);
		drawn.LastSightDepth = float.NaN;
		drawn.LastPieceScale = float.NaN;
		drawn.LastSize = float.NaN;
		drawn.LastTitleHeight = float.NaN;
		drawn.LastColour = new Color(float.NaN, float.NaN, float.NaN, float.NaN);

		if (TextureFor(sprite.TextureHash) is { } texture)
		{
			drawn.ShownTexture = sprite.TextureHash;
			drawn.IconMaterial.SetShaderParameter(Param_tex, texture);
		}
	}

	/// <summary>Names the live set when it changes — type, texture, whether it resolved. Capped.</summary>
	/// <summary>When the sprite report last ran, so it cannot run every frame.</summary>
	private ulong _reportedAtMsec;

	/// <summary>Shortest gap between sprite reports; this is a diagnostic, not a feed.</summary>
	private const ulong ReportGapMsec = 1000;

	private static readonly bool LogWorldSprites =
		System.Environment.GetEnvironmentVariable("REFII_LOG_WORLD_SPRITES") == "1";

	private void Report(int shown)
	{
		if (!LogWorldSprites)
		{
			return;
		}
		// Time-gated before the line is built: the dedup below compares the finished string,
		// which embeds a camera-dependent canvas position, so without the gate this allocated
		// (and usually printed) every frame. Allocation rate drives GC pauses (see
		// refii-launcher.csproj).
		ulong now = Godot.Time.GetTicksMsec();
		if (_reportedAtMsec != 0 && now - _reportedAtMsec < ReportGapMsec)
		{
			return;
		}

		_reportedAtMsec = now;

		var counts = new SortedDictionary<uint, int>();
		var sprites = new List<Sprite>(_drawn.Count);
		foreach (Drawn drawn in _drawn.Values)
		{
			sprites.Add(drawn.Stated);
			counts[drawn.Stated.Type] = counts.TryGetValue(drawn.Stated.Type, out int n) ? n + 1 : 1;
		}

		var parts = new List<string>();
		foreach ((uint type, int n) in counts)
		{
			parts.Add($"type {type} x{n}");
		}

		int shownCap = 6;
		foreach (Sprite sprite in sprites)
		{
			if (shownCap-- <= 0)
			{
				break;
			}

			bool resolved = _textures.TryGetValue(sprite.TextureHash, out Texture2D? t) && t is not null;
			parts.Add($"[{sprite.Type} tex {sprite.TextureHash:X8}{(resolved ? string.Empty : " UNRESOLVED")}" +
				(sprite.Title.Length > 0 ? $" '{sprite.Title}'" : string.Empty) +
				(sprite.Opinion.Length > 0 ? $" ({sprite.Opinion})" : string.Empty) + "]");
		}

		if (_lastCanvas is { } first)
		{
			parts.Add($"first: anchor ({first.Anchor.X:F1}, {first.Anchor.Y:F1}, {first.Anchor.Z:F1}) " +
				$"canvas ({first.Canvas.X:F0}, {first.Canvas.Y:F0}) scale {first.Scale:F2} " +
				$"rgba ({first.Colour.R:F2}, {first.Colour.G:F2}, {first.Colour.B:F2}, {first.Colour.A:F2})");
		}

		string line = $"{sprites.Count} live, {shown} on screen: {string.Join(" ", parts)}";
		if (line == _reported)
		{
			return;
		}

		_reported = line;
		GD.Print($"[world-sprites] {line}");
	}
}
