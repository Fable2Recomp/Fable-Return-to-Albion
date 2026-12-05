using System;
using System.Collections.Generic;
using Godot;

namespace Refii.Titles.Fable2;

using Refii.Core;
using Refii.Ui;

/// <summary>
/// Time Control's clock — the screen-sized dial that sweeps once round while the spell runs.
/// Not a Gameface element: `hud.bgf` has no such piece, and no registry carries its value. The
/// guest keeps it as a record in the hero's component 118 at +484 (two sprite segments, built
/// by `sub_8260B708`, paced by `sub_8260BBA0`, turned by `sub_8260BCB8` on the 15 Hz tick) and
/// its draw `sub_8260BA60` (disc `sub_82613290`) posts each segment as a screen sprite. Godot draws
/// here exactly those posts (<see cref="Engine_HudSprite"/>, hud_sprites_stated.cpp): each
/// segment's rect about the backbuffer's centre, its rotation (`base_i·π/180 + angle`, base
/// `unk_8209CFD4` = {90, 0} degrees, 0x8260BAC4), its texture (`art\gui\hud\slowtimetest01.tex`
/// and `02`) and its colour (1, 1, 1, the record's alpha +12), blended between the dial's last two
/// draws as the sprite's consumer blends them. Nothing of the dial is computed or advanced here.
/// </summary>
public sealed partial class Engine_HudSlowTimeDial : Node3D
{
	private static readonly StringName Param_tint = "tint";
	private static readonly StringName Param_tex = "tex";

	private static readonly Shader MarkerShader =
		GD.Load<Shader>("res://src/Engine/ui/ui_world_marker.gdshader");

	/// <summary>Resolves a lowercase resource hash to a texture, or null.</summary>
	public Func<uint, Texture2D?>? ResolveTexture { get; set; }

	/// <summary>HUD canvas units per guest pixel (the guest's backbuffer is 720 tall).</summary>
	public float UnitsPerGuestPixel { get; set; } = 1f;

	/// <summary>The most segments a dial states (core/payload_bridge.h REFII_HUD_SPRITE_MAX).</summary>
	private const int MaxSegments = 8;

	private Engine_HudSprite.Set? _dial;
	private readonly MeshInstance3D[] _quads = new MeshInstance3D[MaxSegments];
	private readonly ShaderMaterial[] _materials = new ShaderMaterial[MaxSegments];
	private readonly Dictionary<uint, Texture2D?> _textures = new();
	private readonly List<Engine_HudSprite> _drawn = new(MaxSegments);
	private int _shown;
	private readonly Transform3D[] _lastTransform = new Transform3D[MaxSegments];
	private readonly Color[] _lastTint = new Color[MaxSegments];
	private readonly Texture2D?[] _lastTexture = new Texture2D?[MaxSegments];
	private ulong _lastPlacedFrame = ulong.MaxValue;

	/// <summary>Moves whenever a segment's visibility, transform, tint or texture changes (the HUD's redraw gate).</summary>
	public ulong VisualGeneration { get; private set; }

	public override void _Ready()
	{
		// Fallback after GameUi (875); Fable 2 invokes PlaceNow directly before DriveHudRate.
		ProcessPriority = 880;
		for (int i = 0; i < MaxSegments; ++i)
		{
			var material = new ShaderMaterial { Shader = MarkerShader };
			var quad = new MeshInstance3D
			{
				Name = $"Segment{i}",
				Mesh = new QuadMesh { Size = Vector2.One },
				MaterialOverride = material,
				CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
				Visible = false,
			};
			AddChild(quad);
			_quads[i] = quad;
			_materials[i] = material;
		}
	}

	/// <summary>States the dial's sprites, null when the guest draws none.</summary>
	public void Feed(Engine_HudSprite.Set? dial) => _dial = dial;

	private Texture2D? TextureFor(uint hash)
	{
		if (!_textures.TryGetValue(hash, out Texture2D? texture))
		{
			texture = ResolveTexture?.Invoke(hash);
			_textures[hash] = texture;
			if (texture is null)
			{
				GD.Print($"[hud-slowtime] texture {hash:X8} did not resolve — the dial draws untextured");
			}
		}

		return texture;
	}

	/// <summary>
	/// A mod's size for this widget (<c>ui/hud.json</c> <c>scale</c>, <see cref="Engine_HudWidgets"/>):
	/// each mark is drawn this much larger about its own point; 1 is the game's.
	/// </summary>
	public float PieceScale { get; set; } = 1f;

	private static double Stamp(Engine_HudSprite.Pass? pass) =>
		pass is null ? double.NaN : Engine_TickClock.StampOfGuestFrame(pass.Frame);

	public override void _Process(double delta) => PlaceNow(delta);

	/// <summary>Places the Time Control dial's stated segments once per process frame.</summary>
	public void PlaceNow(double delta)
	{
		ulong frame = Engine.GetProcessFrames();
		if (_lastPlacedFrame == frame)
		{
			return;
		}
		_lastPlacedFrame = frame;

		int count = 0;
		if (_dial is { } dial)
		{
			float alpha = Engine_HudSprite.Set.BlendAlpha(
				Stamp(dial.Previous), Stamp(dial.Current), Refii.Entities.Engine_DrawnFrame.DrawTick);
			dial.Drawn(alpha, _drawn);
			count = Math.Min(_drawn.Count, MaxSegments);
		}

		float scale = UnitsPerGuestPixel * PieceScale;
		for (int i = 0; i < count; ++i)
		{
			Engine_HudSprite segment = _drawn[i];
			MeshInstance3D quad = _quads[i];
			Transform3D tx = segment.Quad(Vector2.Zero, scale);
			if (!_lastTransform[i].IsEqualApprox(tx))
			{
				_lastTransform[i] = tx;
				quad.Transform = tx;
				++VisualGeneration;
			}

			bool visible = segment.Colour.A > 0.004f;
			if (quad.Visible != visible)
			{
				quad.Visible = visible;
				++VisualGeneration;
			}

			ShaderMaterial material = _materials[i];
			if (!_lastTint[i].IsEqualApprox(segment.Colour))
			{
				_lastTint[i] = segment.Colour;
				material.SetShaderParameter(Param_tint, segment.Colour);
				++VisualGeneration;
			}

			Texture2D? texture = TextureFor(segment.Texture);
			if (texture is not null && !ReferenceEquals(_lastTexture[i], texture))
			{
				_lastTexture[i] = texture;
				material.SetShaderParameter(Param_tex, texture);
				++VisualGeneration;
			}
		}

		for (int i = count; i < _shown; ++i)
		{
			if (_quads[i].Visible)
			{
				_quads[i].Visible = false;
				++VisualGeneration;
			}
		}

		_shown = count;
	}
}
