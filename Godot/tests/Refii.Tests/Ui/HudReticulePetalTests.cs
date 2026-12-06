namespace Refii.Tests.Ui;

using GdUnit4;
using static GdUnit4.Assertions;
using System;
using System.Collections.Generic;
using Godot;
using Refii.Ui;

/// <summary>
/// The reticule's petals as stated (#116, RT2): HudReticule_Draw (TU1 0x82179778, disc 0x82179548) posts
/// each petal as a sprite command — integer rect +12..+24, rotation +28 — which hud_sprites_stated.cpp
/// states with the point the draw placed it about. The sprite's consumer (TU1 0x82A67A78, disc 0x82A618B0)
/// builds its corners in y-down pixels from the rect's centre c and U = (cos rot, −sin rot)·half width,
/// V = (sin rot, cos rot)·half height (0x82A6833C..0x82A68354): uv (0,0) at c − U − V, (0,1) at c − U + V,
/// (1,1) at c + U + V, (1,0) at c + U − V. Here the command is built exactly as the guest's draw builds it
/// (its truncations included), and every corner of the quad we draw must land on the consumer's corner,
/// mirrored onto the y-up canvas, measured from the point.
/// </summary>
[TestSuite]
public class HudReticulePetalTests
{
	private const float Eps = 1e-3f;
	private const float Width = 1280f;
	private const float Height = 720f;

	/// <summary>The guest's petal command: sub_82179778 with record point (+4, +8), petal i, phase, intro
	/// counter (+0x34) and lock progress (+0xC), in its own float and integer steps (0x821797A0..0x82179A94).</summary>
	private static Engine_HudSprite GuestPetal(float aimX, float aimY, int i, float phase, int counter, float progress)
	{
		float t = Math.Clamp(counter * 0.25f, 0f, 1f);
		float m = Math.Min(progress, t);
		float angle = (i * MathF.PI * 0.5f) + (t * MathF.PI * 0.5f) + phase;
		float r = ((1f - m) * 18f) + 8f;
		float s = ((1f - t) * 12f) + 12f;
		float k = ((1f - t) * 1.25f) + 1f;
		int cx = (int)(aimX + (MathF.Sin(angle) * r)) + (int)(Width * 0.5f);
		int cy = (int)((MathF.Cos(angle) * r) - aimY) + (int)(Height * 0.5f);
		int ks = (int)(k * s);
		int si = (int)s;
		return new Engine_HudSprite(i, cx - ks, cy - si, cx + ks, cy + si, angle + MathF.PI,
			new Color(1f, 1f, 1f, t), 0x1234u);
	}

	/// <summary>The point hud_sprites_stated.cpp states the pass about: (+4 + (int)(W/2), (int)(H/2) − +8).</summary>
	private static Vector2 Origin(float aimX, float aimY) =>
		new(aimX + (int)(Width * 0.5f), (int)(Height * 0.5f) - aimY);

	/// <summary>The consumer's corner (uv u, v) of a command, y down, measured from <paramref name="origin"/>.</summary>
	private static Vector2 ConsumerCorner(Engine_HudSprite command, Vector2 origin, int u, int v)
	{
		var c = new Vector2((command.Left + command.Right) * 0.5f, (command.Top + command.Bottom) * 0.5f);
		float hw = command.Right - c.X;
		float hh = command.Bottom - c.Y;
		var axisU = new Vector2(MathF.Cos(command.Rotation), -MathF.Sin(command.Rotation)) * hw;
		var axisV = new Vector2(MathF.Sin(command.Rotation), MathF.Cos(command.Rotation)) * hh;
		return c - origin + (u == 0 ? -axisU : axisU) + (v == 0 ? -axisV : axisV);
	}

	/// <summary>Our corner (uv u, v): Godot's QuadMesh puts uv (0,0) at local (−½, +½), v growing down.</summary>
	internal static Vector2 OurCorner(Transform3D quad, int u, int v)
	{
		Vector3 p = quad * new Vector3(u == 0 ? -0.5f : 0.5f, v == 0 ? 0.5f : -0.5f, 0f);
		return new Vector2(p.X, p.Y);
	}

	private static void AssertDrawnAsStated(float aimX, float aimY, int i, float phase, int counter, float progress)
	{
		Engine_HudSprite command = GuestPetal(aimX, aimY, i, phase, counter, progress);
		Vector2 origin = Origin(aimX, aimY);
		Transform3D quad = command.About(origin).Quad(Vector2.Zero, 1f);
		for (int u = 0; u < 2; ++u)
		{
			for (int v = 0; v < 2; ++v)
			{
				Vector2 guest = ConsumerCorner(command, origin, u, v);
				Vector2 ours = OurCorner(quad, u, v);
				AssertThat(MathF.Abs(ours.X - guest.X) < Eps && MathF.Abs(ours.Y + guest.Y) < Eps)
					.OverrideFailureMessage($"petal {i} phase {phase} counter {counter} uv ({u},{v}): ours {ours}, consumer (y down) {guest}")
					.IsTrue();
			}
		}
	}

	/// <summary>Player one (phase 0), intro done (counter 4: t = 1), unlocked (r = 26) and locked (r = 8),
	/// at the centre and off it: the four cardinal petals.</summary>
	[TestCase]
	public void CardinalPetalsAreDrawnAsStated()
	{
		for (int i = 0; i < 4; ++i)
		{
			AssertDrawnAsStated(0f, 0f, i, 0f, 4, 0f);
			AssertDrawnAsStated(0f, 0f, i, 0f, 9, 1f);
			AssertDrawnAsStated(-123.4f, 56.7f, i, 0f, 4, 0.5f);
		}
	}

	/// <summary>Player two's phase π/4 (sub_822939B0 0x82293B70, flt_82100E60), settled and locked, and an
	/// intro frame of each player (counter 2: t = 0.5, k = 1.625, s = 18): diagonal petals.</summary>
	[TestCase]
	public void DiagonalPetalsAreDrawnAsStated()
	{
		for (int i = 0; i < 4; ++i)
		{
			AssertDrawnAsStated(0f, 0f, i, MathF.PI * 0.25f, 4, 1f);
			AssertDrawnAsStated(40.25f, -10.5f, i, MathF.PI * 0.25f, 2, 0f);
			AssertDrawnAsStated(0f, 0f, i, 0f, 2, 0f);
		}
	}

	/// <summary>
	/// The issue's own words: every settled petal faces the aim point. The art's downward direction (v growing,
	/// the consumer's +V = (sin rot, cos rot)) points from the petal back at the point — for the left and right
	/// petals as for the top and bottom, and for player two's diagonals.
	/// </summary>
	[TestCase]
	public void EveryPetalsArtFacesTheAimPoint()
	{
		foreach (float phase in new[] { 0f, MathF.PI * 0.25f })
		{
			for (int i = 0; i < 4; ++i)
			{
				Engine_HudSprite command = GuestPetal(0f, 0f, i, phase, 4, 0f);
				Transform3D quad = command.About(Origin(0f, 0f)).Quad(Vector2.Zero, 1f);
				Vector3 down = quad.Basis * new Vector3(0f, -1f, 0f);
				var facing = new Vector2(down.X, down.Y).Normalized();
				var at = new Vector2(quad.Origin.X, quad.Origin.Y).Normalized();
				AssertThat(facing.Dot(at) < -1f + 1e-2f)
					.OverrideFailureMessage($"petal {i} phase {phase}: art faces {facing}, petal sits at {at}")
					.IsTrue();
			}
		}
	}

	/// <summary>The placed point and the mod's scale move and size the whole set about the point, as before.</summary>
	[TestCase]
	public void PetalsScaleAboutThePlacedPoint()
	{
		Engine_HudSprite command = GuestPetal(0f, 0f, 1, 0f, 4, 0f);
		Engine_HudSprite about = command.About(Origin(0f, 0f));
		var at = new Vector2(30f, -40f);
		Transform3D one = about.Quad(Vector2.Zero, 1f);
		Transform3D two = about.Quad(at, 2.5f);
		for (int u = 0; u < 2; ++u)
		{
			for (int v = 0; v < 2; ++v)
			{
				Vector2 expected = at + (OurCorner(one, u, v) * 2.5f);
				AssertThat(OurCorner(two, u, v)).IsEqualApprox(expected, new Vector2(Eps, Eps));
			}
		}
	}

	/// <summary>Fable 3's computed sprite (Fable3Reticles, its draw's formula on the point) is drawn by the same
	/// quad: at intro t its corners are the consumer's for rect ±k·s by ±s and rot = t·π/2 + π.</summary>
	[TestCase]
	public void FableThreeComputedSpriteIsTheDrawsQuad()
	{
		foreach (float t in new[] { 0f, 0.5f, 1f })
		{
			Engine_HudSprite sprite = Refii.Titles.Fable3.Fable3Reticles.Sprite(t, 1f, 0.5f, 0.25f, 0.8f, 0u);
			float s = ((1f - t) * 8f) + 8f;
			float k = ((1f - t) * 1.25f) + 1f;
			AssertThat(sprite.Rotation).IsEqualApprox((t * MathF.PI * 0.5f) + MathF.PI, Eps);
			AssertThat(sprite.HalfExtent).IsEqualApprox(new Vector2(k * s, s), new Vector2(Eps, Eps));
			AssertThat(sprite.Colour.A).IsEqualApprox(0.8f * t, Eps);
			Transform3D quad = sprite.Quad(Vector2.Zero, 1f);
			for (int u = 0; u < 2; ++u)
			{
				for (int v = 0; v < 2; ++v)
				{
					Vector2 guest = ConsumerCorner(sprite, Vector2.Zero, u, v);
					Vector2 ours = OurCorner(quad, u, v);
					AssertThat(MathF.Abs(ours.X - guest.X) < Eps && MathF.Abs(ours.Y + guest.Y) < Eps).IsTrue();
				}
			}
		}
	}

	/// <summary>A stated set's petals reach the widget measured from their pass's point.</summary>
	[TestCase]
	public void DrawnPetalsAreMeasuredFromThePassPoint()
	{
		var origin = Origin(10f, 20f);
		var sprites = new Engine_HudSprite[4];
		for (int i = 0; i < 4; ++i)
		{
			sprites[i] = GuestPetal(10f, 20f, i, 0f, 4, 0f);
		}

		var set = new Engine_HudSprite.Set(1u, 0u, new Engine_HudSprite.Pass(7u, origin, new Vector2(Width, Height), sprites), null);
		var drawn = new List<Engine_HudSprite>();
		set.Drawn(1f, drawn);
		AssertThat(drawn.Count).IsEqual(4);
		for (int i = 0; i < 4; ++i)
		{
			AssertThat(drawn[i]).IsEqual(sprites[i].About(origin));
		}
	}
}
