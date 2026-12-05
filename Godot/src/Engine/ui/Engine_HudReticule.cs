using System;
using System.Collections.Generic;
using Godot;
using Refii.Core;

namespace Refii.Ui;

/// <summary>
/// The aim reticule — the `target` petals per player that close in on the aim point as a lock builds.
/// Not a Gameface element: each title's guest posts its petals as 2D sprites into the command stream,
/// so the HUD rebuild has nothing to follow. Godot draws here exactly the sprites the title states
/// (<see cref="Engine_HudSprite"/>), each rect measured from the point its draw placed it about:
/// Fable 2's are HudReticule_Draw's own posts (TU1 0x82179778, disc 0x82179548;
/// hud_sprites_stated.cpp), blended as their consumer blends them; Fable 3's are computed in its title
/// layer (Fable3Reticles) until its posts are stated.
///
/// The aim point is placed by Godot's camera, not the guest's: the guest believes 4:3, so its own
/// projection (the record's +4/+8, the point its petals are placed about) is not a screen position
/// here. A title may clamp it (<see cref="Clamp"/>; Fable 2's ±0.8 of the screen).
/// </summary>
public sealed partial class Engine_HudReticule : Node3D
{
	private static readonly StringName Param_tint = "tint";
	private static readonly StringName Param_tex = "tex";

	private static readonly Shader MarkerShader =
		GD.Load<Shader>("res://src/Engine/ui/ui_world_marker.gdshader");

	/// <summary>The most sprites a player's reticule states (core/payload_bridge.h REFII_HUD_SPRITE_MAX).</summary>
	public const int MaxSprites = 8;

	/// <summary>One player's reticule as the title states it this frame.</summary>
	/// <param name="Anchor">The aim point, guest world space (`object+0x90` / `aimer+0x80`).</param>
	/// <param name="Sprites">The petals as stated, each measured from its pass's origin, the point Godot places.</param>
	/// <param name="Screen">The point as the guest stated it on screen (its pixels from the centre, y up), for a
	/// reticule whose world point the guest never keeps; null to place <paramref name="Anchor"/> through <see cref="Place"/>.</param>
	/// <param name="Object">Guest ranged-aim object address for anchor identity and host-aim locking (0 when none).</param>
	/// <param name="Tick">Guest game tick corresponding to <paramref name="Anchor"/>.</param>
	/// <param name="StepComplete">True when a guest step completed this frame (controls timeline observation).</param>
	/// <param name="MouseSequence">Mouse-look sequence read coherently around <paramref name="Anchor"/>, or null if straddled/unread.</param>
	public readonly record struct Aim(
		Vector3 Anchor, Engine_HudSprite.Set Sprites, Vector2? Screen = null,
		uint Object = 0u, uint Tick = 0u, bool StepComplete = true, uint? MouseSequence = null);

	/// <summary>
	/// Pure-managed per-player 3D anchor tracker shared across titles: maintains tick-timeline
	/// interpolation, teleport/object/hide resets, and sequence-coherent ahead-turn tracking.
	/// </summary>
	internal sealed class AnchorTracker
	{
		private readonly Engine_TickTimeline _line = new(stillWhenUnchanged: true);
		private uint _lastObject;
		private Vector3? _aimAnchor;
		private uint _aimAnchorSequence;
		private bool _lastWasScreen;

		public bool Empty => _line.Empty;

		public void Clear()
		{
			_line.Clear();
			_lastObject = 0u;
			_aimAnchor = null;
			_aimAnchorSequence = 0u;
			_lastWasScreen = false;
		}

		public void Observe(Aim aim, bool turnsWithView, bool hostAiming, uint currentMouseSequence)
		{
			if (aim.Screen is not null)
			{
				if (!_lastWasScreen)
				{
					_line.Clear();
					_aimAnchor = null;
					_lastWasScreen = true;
				}
				return;
			}

			_lastWasScreen = false;
			bool objectChanged = aim.Object != _lastObject;
			_lastObject = aim.Object;

			if (hostAiming)
			{
				// Keep timeline seeded at the current aim point so exiting host-aim (e.g. target
				// lock snap) hands off smoothly with no jump.
				_aimAnchor = aim.Anchor;
				_aimAnchorSequence = currentMouseSequence;
				_line.Reset(aim.Tick, new Transform3D(Basis.Identity, aim.Anchor));
				return;
			}

			if (turnsWithView)
			{
				// Never overwrite Newest or _aimAnchor when MouseSequence disagrees: doing so on a
				// deferred or torn frame produces a double-turn (+2Δ) spike on the next frame.
				if (aim.MouseSequence is { } seq && seq == currentMouseSequence)
				{
					_aimAnchor = aim.Anchor;
					_aimAnchorSequence = seq;
					_line.Reset(aim.Tick, new Transform3D(Basis.Identity, aim.Anchor));
				}
				else if (_line.Empty)
				{
					_line.Reset(aim.Tick, new Transform3D(Basis.Identity, aim.Anchor));
				}
				return;
			}

			_aimAnchor = null;
			bool teleport = !_line.Empty &&
				_line.Newest.Origin.DistanceSquaredTo(aim.Anchor) >
					Engine_TickTimeline.TeleportMetres * Engine_TickTimeline.TeleportMetres;

			if (objectChanged || _line.Empty || teleport)
			{
				_line.Reset(aim.Tick, new Transform3D(Basis.Identity, aim.Anchor));
			}
			else if (aim.StepComplete)
			{
				_line.Observe(aim.Tick, new Transform3D(Basis.Identity, aim.Anchor));
			}
		}

		public Vector3 Evaluate(
			bool turnsWithView, uint currentMouseSequence, ulong nowUsec, double drawTick,
			Func<Vector3, Vector3>? turnAimAhead)
		{
			if (turnsWithView)
			{
				Vector3 baseAnchor = _aimAnchor is { } kept && _aimAnchorSequence == currentMouseSequence
					? kept
					: (_line.Empty ? Vector3.Zero : _line.Newest.Origin);
				return turnAimAhead is not null ? turnAimAhead(baseAnchor) : baseAnchor;
			}

			return _line.Empty ? Vector3.Zero : _line.Advance(nowUsec, drawTick).Origin;
		}
	}

	/// <summary>The title's clamp of the placed point, as a fraction of the half canvas; null for none.</summary>
	public float? Clamp { get; init; }

	/// <summary>Resolves a lowercase resource hash to a texture, or null.</summary>
	public Func<uint, Texture2D?>? ResolveTexture { get; set; }

	/// <summary>A guest world point on the HUD canvas, or null behind the camera. Asked from this
	/// node's own late <see cref="_Process"/>, after the camera has moved.</summary>
	public Func<Vector3, Vector2?>? Place { get; set; }

	/// <summary>HUD canvas units per guest pixel (the guest's backbuffer is 720 tall).</summary>
	public float UnitsPerGuestPixel { get; set; } = 1f;

	/// <summary>Half the HUD canvas, for the title's clamp.</summary>
	public Vector2 CanvasHalfExtent { get; set; }

	/// <summary>
	/// The one player (0 or 1) this layer draws, or −1 for both. On split screen each player's
	/// petals belong in their own half, so a layer per half draws one player each, its node
	/// carrying that half's seat transform (<see cref="Engine_UiSeats.Frame.Transform"/>).
	/// </summary>
	public int OnlyPlayer { get; set; } = -1;

	private readonly Aim?[] _aims = new Aim?[2];
	private readonly bool[] _fedPending = new bool[2];
	private readonly AnchorTracker[] _trackers = { new(), new() };
	private readonly bool[] _lastWasScreen = new bool[2];
	private readonly MeshInstance3D[,] _quads = new MeshInstance3D[2, MaxSprites];
	private readonly ShaderMaterial[,] _materials = new ShaderMaterial[2, MaxSprites];
	private readonly Color[,] _lastTint = new Color[2, MaxSprites];
	private readonly Texture2D?[,] _lastTexture = new Texture2D?[2, MaxSprites];
	private readonly Transform3D[,] _lastTransform = new Transform3D[2, MaxSprites];
	private readonly bool[,] _hasTransform = new bool[2, MaxSprites];
	private readonly int[] _shown = new int[2];
	private readonly Dictionary<uint, Texture2D?> _textures = new();
	private readonly Vector2?[] _last = new Vector2?[2];
	private readonly List<Engine_HudSprite> _drawn = new(MaxSprites);
	private readonly (int Count, uint Texture)[] _said = { (-1, 0u), (-1, 0u) };
	private ulong _lastPlacedFrame = ulong.MaxValue;

	/// <summary>Moves whenever a sprite's visibility, transform, tint or texture changes (the HUD's redraw gate).</summary>
	public ulong VisualGeneration { get; private set; }

	public override void _Ready()
	{
		// Fallback after GameUi (875): Fable 2 invokes PlaceNow directly inside DriveWorldIcons
		// right before DriveHudRate, while Fable 3 relies on this fallback after priority-0 _Process.
		ProcessPriority = 880;
		for (int player = 0; player < 2; ++player)
		{
			for (int i = 0; i < MaxSprites; ++i)
			{
				var material = new ShaderMaterial { Shader = MarkerShader };
				var quad = new MeshInstance3D
				{
					Name = $"Petal{player}_{i}",
					Mesh = new QuadMesh { Size = Vector2.One },
					MaterialOverride = material,
					CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
					Visible = false,
				};
				AddChild(quad);
				_quads[player, i] = quad;
				_materials[player, i] = material;
			}
		}
	}

	/// <summary>States one player's reticule, null when the guest shows none.</summary>
	public void Feed(int player, Aim? aim)
	{
		if (player is 0 or 1)
		{
			_aims[player] = aim;
			_fedPending[player] = aim is not null;
		}
	}

	private Texture2D? TextureFor(uint hash)
	{
		if (!_textures.TryGetValue(hash, out Texture2D? texture))
		{
			texture = ResolveTexture?.Invoke(hash);
			_textures[hash] = texture;
			if (texture is null)
			{
				GD.Print($"[hud-reticule] texture {hash:X8} did not resolve — the petals draw untextured");
			}
		}

		return texture;
	}

	/// <summary>
	/// A mod's size for this widget (<c>ui/hud.json</c> <c>scale</c>, <see cref="Engine_HudWidgets"/>):
	/// each mark is drawn this much larger about its own point; 1 is the game's.
	/// </summary>
	public float PieceScale { get; set; } = 1f;

	/// <summary>A pass's guest frame on the drawing timeline (<see cref="Engine_TickClock.StampOfGuestFrame"/>).</summary>
	private static double Stamp(Engine_HudSprite.Pass? pass) =>
		pass is null ? double.NaN : Engine_TickClock.StampOfGuestFrame(pass.Frame);

	public override void _Process(double delta) => PlaceNow(delta);

	/// <summary>
	/// Places active aim reticules at interpolated host frame rate, once per process frame.
	/// </summary>
	public void PlaceNow(double delta)
	{
		ulong frame = Engine.GetProcessFrames();
		if (_lastPlacedFrame == frame)
		{
			return;
		}
		_lastPlacedFrame = frame;

		uint currentMouseSeq = Refii.Game.GameWorld.MouseLookSequence;
		ulong nowUsec = Refii.Entities.Engine_DrawnFrame.NowUsec;
		double drawTick = Refii.Entities.Engine_DrawnFrame.DrawTick;

		for (int player = 0; player < 2; ++player)
		{
			if (_aims[player] is not { } aim || (OnlyPlayer >= 0 && player != OnlyPlayer))
			{
				_last[player] = null;
				_fedPending[player] = false;
				_lastWasScreen[player] = false;
				_trackers[player].Clear();
				Show(player, 0);
				continue;
			}

			bool isScreen = aim.Screen is not null;
			if (isScreen != _lastWasScreen[player])
			{
				_last[player] = null;
				_lastWasScreen[player] = isScreen;
			}

			bool hostAiming = !isScreen && player == 0 && aim.Object != 0u &&
				Refii.Game.GameWorld.IsHostAiming(aim.Object);
			bool turnsWithView = !isScreen && !hostAiming && aim.Object != 0u &&
				aim.Object == Refii.Game.GameWorld.MouseLookAim;

			if (_fedPending[player])
			{
				_fedPending[player] = false;
				_trackers[player].Observe(aim, turnsWithView, hostAiming, currentMouseSeq);
			}

			Vector2? placed;
			if (aim.Screen is { } stated)
			{
				placed = stated * UnitsPerGuestPixel;
			}
			else if (hostAiming)
			{
				placed = Vector2.Zero;
			}
			else
			{
				Vector3 anchor = _trackers[player].Evaluate(
					turnsWithView, currentMouseSeq, nowUsec, drawTick,
					turnsWithView ? Refii.Game.GameWorld.TurnAimAhead : null);
				placed = Place?.Invoke(anchor);
			}

			if (placed is { } fresh)
			{
				_last[player] = fresh;
				if (Clamp is { } clamp)
				{
					Vector2 limit = CanvasHalfExtent * clamp;
					_last[player] = new Vector2(
						Mathf.Clamp(fresh.X, -limit.X, limit.X), Mathf.Clamp(fresh.Y, -limit.Y, limit.Y));
				}
			}

			if (_last[player] is not { } centre)
			{
				Show(player, 0);
				continue;
			}

			Engine_HudSprite.Set set = aim.Sprites;
			float alpha = Engine_HudSprite.Set.BlendAlpha(Stamp(set.Previous), Stamp(set.Current), drawTick);
			set.Drawn(alpha, _drawn);
			Say(player, _drawn);

			float scale = UnitsPerGuestPixel * PieceScale;
			int count = Math.Min(_drawn.Count, MaxSprites);
			for (int i = 0; i < count; ++i)
			{
				Engine_HudSprite sprite = _drawn[i];
				MeshInstance3D quad = _quads[player, i];
				Transform3D tx = sprite.Quad(centre, scale);
				if (!_hasTransform[player, i] || !_lastTransform[player, i].IsEqualApprox(tx))
				{
					_lastTransform[player, i] = tx;
					_hasTransform[player, i] = true;
					quad.Transform = tx;
					++VisualGeneration;
				}

				bool visible = sprite.Colour.A > 0.004f;
				if (quad.Visible != visible)
				{
					quad.Visible = visible;
					++VisualGeneration;
				}

				ShaderMaterial material = _materials[player, i];
				if (!_lastTint[player, i].IsEqualApprox(sprite.Colour))
				{
					_lastTint[player, i] = sprite.Colour;
					material.SetShaderParameter(Param_tint, sprite.Colour);
					++VisualGeneration;
				}

				Texture2D? texture = TextureFor(sprite.Texture);
				if (texture is not null && !ReferenceEquals(_lastTexture[player, i], texture))
				{
					_lastTexture[player, i] = texture;
					material.SetShaderParameter(Param_tex, texture);
					++VisualGeneration;
				}
			}

			Show(player, count);
		}
	}

	/// <summary>Logs a player's stated petals when their count or first texture changes.</summary>
	private void Say(int player, List<Engine_HudSprite> drawn)
	{
		uint texture = drawn.Count > 0 ? drawn[0].Texture : 0u;
		if (_said[player].Count == drawn.Count && _said[player].Texture == texture)
		{
			return;
		}

		_said[player] = (drawn.Count, texture);
		if (drawn.Count == 0)
		{
			GD.Print($"[hud-reticule] {Name} player {player}: 0 stated sprites");
			return;
		}

		Engine_HudSprite first = drawn[0];
		GD.Print($"[hud-reticule] {Name} player {player}: {drawn.Count} stated sprites, texture {texture:X8}, " +
			$"first about the point ({first.Left}, {first.Top}, {first.Right}, {first.Bottom}) rot {first.Rotation:F4}");
	}

	/// <summary>Hides every quad of <paramref name="player"/> past the first <paramref name="count"/>.</summary>
	private void Show(int player, int count)
	{
		if (count == 0 && _said[player].Count > 0)
		{
			_said[player] = (0, 0u);
			GD.Print($"[hud-reticule] {Name} player {player}: 0 stated sprites");
		}

		for (int i = count; i < _shown[player]; ++i)
		{
			if (_quads[player, i].Visible)
			{
				_quads[player, i].Visible = false;
				++VisualGeneration;
			}

			_hasTransform[player, i] = false;
		}

		_shown[player] = count;
	}
}
