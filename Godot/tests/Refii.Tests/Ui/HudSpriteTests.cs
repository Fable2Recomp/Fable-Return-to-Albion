namespace Refii.Tests.Ui;

using GdUnit4;
using static GdUnit4.Assertions;
using System;
using System.Collections.Generic;
using System.IO;
using Godot;
using Refii.Ui;

/// <summary>
/// The stated HUD sprites (RT2): the rows RefiiHostGetHudSprites hands over, the consumer's blend between an
/// owner's last two passes (render object slot 5 sub_82A685F0 keeps the previous rect and rotation, slot 17
/// 0x82A67A78 / sub_82A67898 lerps by clamp((now − t0)/(t1 − t0), 0, 1)), the hand-over from one pass to the
/// next, and Time Control's dial segments as sub_8260BA60 posts them.
/// </summary>
[TestSuite]
public class HudSpriteTests
{
	private const float Eps = 1e-4f;

	private static Engine_HudSprite Petal(int index, float left, float rot, float alpha = 1f, uint texture = 0xAAu) =>
		new(index, left, -12f, left + 24f, 12f, rot, new Color(1f, 1f, 1f, alpha), texture);

	/// <summary>Native rows for owners, as stated_hud_sprites.cpp's read lays them out.</summary>
	private static List<Engine_HudSprite.Set> Rows(params (uint Kind, uint Key, uint Frame, Vector2 Origin, Engine_HudSprite[] Now,
		uint PreviousFrame, Vector2 PreviousOrigin, Engine_HudSprite[]? Before)[] owners)
	{
		var ownerWords = new List<uint>();
		var ownerValues = new List<float>();
		var spriteWords = new List<uint>();
		var spriteValues = new List<float>();
		foreach (var o in owners)
		{
			int previous = o.Before?.Length ?? 0;
			ownerWords.AddRange(new[] { o.Kind, o.Key, o.Frame, (uint)o.Now.Length, previous > 0 ? o.PreviousFrame : 0u, (uint)previous });
			ownerValues.AddRange(new[] { o.Origin.X, o.Origin.Y, 1280f, 720f });
			ownerValues.AddRange(previous > 0 ? new[] { o.PreviousOrigin.X, o.PreviousOrigin.Y, 1280f, 720f } : new[] { 0f, 0f, 0f, 0f });
			foreach (Engine_HudSprite[] pass in new[] { o.Now, o.Before ?? Array.Empty<Engine_HudSprite>() })
			{
				foreach (Engine_HudSprite s in pass)
				{
					spriteWords.AddRange(new[] { (uint)s.Index, s.Texture, s.Flags });
					spriteValues.AddRange(new[] { s.Left, s.Top, s.Right, s.Bottom, s.Rotation, s.Colour.R, s.Colour.G, s.Colour.B, s.Colour.A });
				}
			}
		}

		var into = new List<Engine_HudSprite.Set>();
		Engine_HudSprite.ReadOwners(owners.Length, ownerWords.ToArray(), ownerValues.ToArray(), spriteWords.ToArray(),
			spriteValues.ToArray(), into);
		return into;
	}

	[TestCase]
	public void RowsReadBackAsTheyWereStated()
	{
		var now = new[] { Petal(0, 600f, 1f), Petal(3, 620f, 2f, 0.5f, 0xBBu) with { Flags = Engine_HudSprite.FlipV } };
		var before = new[] { Petal(0, 590f, 0.5f) };
		var dial = new[] { Petal(1, 136f, 0.3f) };
		List<Engine_HudSprite.Set> sets = Rows(
			(1u, 1u, 41u, new Vector2(640f, 360f), now, 40u, new Vector2(630f, 350f), before),
			(2u, 0x4012AB00u, 41u, new Vector2(640f, 360f), dial, 0u, Vector2.Zero, null));

		AssertThat(sets.Count).IsEqual(2);
		Engine_HudSprite.Set reticule = sets[0];
		AssertThat(reticule.Kind).IsEqual(1u);
		AssertThat(reticule.Key).IsEqual(1u);
		AssertThat(reticule.Current.Frame).IsEqual(41u);
		AssertThat(reticule.Current.Origin).IsEqual(new Vector2(640f, 360f));
		AssertThat(reticule.Current.Backbuffer).IsEqual(new Vector2(1280f, 720f));
		AssertThat(reticule.Current.Sprites.Length).IsEqual(2);
		AssertThat(reticule.Current.Sprites[1]).IsEqual(now[1]);
		AssertThat(reticule.Previous!.Frame).IsEqual(40u);
		AssertThat(reticule.Previous.Origin).IsEqual(new Vector2(630f, 350f));
		AssertThat(reticule.Previous.Sprites[0]).IsEqual(before[0]);
		AssertThat(sets[1].Key).IsEqual(0x4012AB00u);
		AssertThat(sets[1].Previous).IsNull();
		AssertThat(sets[1].Current.Sprites[0]).IsEqual(dial[0]);
	}

	/// <summary>The consumer's weight: clamped to 0..1 between the two passes' stamps; 1 without both.</summary>
	[TestCase]
	public void BlendAlphaIsTheConsumersClampedWeight()
	{
		AssertThat(Engine_HudSprite.Set.BlendAlpha(10.0, 10.5, 10.25)).IsEqualApprox(0.5f, Eps);
		AssertThat(Engine_HudSprite.Set.BlendAlpha(10.0, 10.5, 9.0)).IsEqual(0f);
		AssertThat(Engine_HudSprite.Set.BlendAlpha(10.0, 10.5, 12.0)).IsEqual(1f);
		AssertThat(Engine_HudSprite.Set.BlendAlpha(double.NaN, 10.5, 10.25)).IsEqual(1f);
		AssertThat(Engine_HudSprite.Set.BlendAlpha(10.0, 10.5, double.NaN)).IsEqual(1f);
		AssertThat(Engine_HudSprite.Set.BlendAlpha(10.5, 10.5, 10.5)).IsEqual(1f);
	}

	/// <summary>sub_82A67898: rect and rotation lerp, each measured from its own pass's point; colour and texture are
	/// the newest; a sprite new to this pass is drawn as stated.</summary>
	[TestCase]
	public void DrawnBlendsMatchingIndicesFromTheirOwnPoints()
	{
		var previous = new Engine_HudSprite.Pass(40u, new Vector2(100f, 0f), new Vector2(1280f, 720f),
			new[] { Petal(0, 110f, 1f, 0.2f, 0x11u) });
		var current = new Engine_HudSprite.Pass(41u, new Vector2(200f, 0f), new Vector2(1280f, 720f),
			new[] { Petal(0, 230f, 2f, 0.9f, 0x22u), Petal(1, 250f, 3f) });
		var set = new Engine_HudSprite.Set(1u, 0u, current, previous);
		var drawn = new List<Engine_HudSprite>();
		set.Drawn(0.5f, drawn);

		AssertThat(drawn.Count).IsEqual(2);
		// From 10 (110 − 100) toward 30 (230 − 200): 20, rotation 1.5, the newest colour and texture.
		AssertThat(drawn[0].Left).IsEqualApprox(20f, Eps);
		AssertThat(drawn[0].Right).IsEqualApprox(44f, Eps);
		AssertThat(drawn[0].Rotation).IsEqualApprox(1.5f, Eps);
		AssertThat(drawn[0].Colour.A).IsEqualApprox(0.9f, Eps);
		AssertThat(drawn[0].Texture).IsEqual(0x22u);
		AssertThat(drawn[1]).IsEqual(current.Sprites[1].About(current.Origin));
	}

	/// <summary>
	/// THE FRAME HAND-OVER. Each frame's set replaces the last whole: drawn at the previous stamp the previous pass
	/// shows, at the current stamp the current one, never a mix of two frames' sprites. A frame whose pass posts
	/// nothing removes the owner (stated_hud_sprites.cpp erases it), so its rows are gone and nothing is drawn.
	/// </summary>
	[TestCase]
	public void APassReplacesTheLastAndAnEmptyPassClears()
	{
		var origin = new Vector2(640f, 360f);
		var frame40 = new[] { Petal(0, 600f, 1f), Petal(1, 610f, 1f), Petal(2, 620f, 1f), Petal(3, 630f, 1f) };
		var frame41 = new[] { Petal(0, 602f, 1.2f), Petal(1, 612f, 1.2f), Petal(2, 622f, 1.2f), Petal(3, 632f, 1.2f) };
		Engine_HudSprite.Set set = Rows((1u, 0u, 41u, origin, frame41, 40u, origin, frame40))[0];
		var drawn = new List<Engine_HudSprite>();

		set.Drawn(Engine_HudSprite.Set.BlendAlpha(20.0, 20.5, 19.9), drawn);
		for (int i = 0; i < 4; ++i)
		{
			AssertThat(drawn[i]).IsEqual(frame40[i].About(origin) with { Colour = frame41[i].Colour, Texture = frame41[i].Texture });
		}

		set.Drawn(Engine_HudSprite.Set.BlendAlpha(20.0, 20.5, 20.6), drawn);
		for (int i = 0; i < 4; ++i)
		{
			AssertThat(drawn[i]).IsEqual(frame41[i].About(origin));
		}

		// Frame 42 posted nothing: the owner is not in the rows, so the widget is fed null.
		List<Engine_HudSprite.Set> after = Rows();
		AssertThat(after.Count).IsEqual(0);
		// A pass of one petal fewer drops that petal outright: no stale fourth.
		Engine_HudSprite.Set fewer = Rows((1u, 0u, 43u, origin, frame41[..3], 41u, origin, frame41))[0];
		fewer.Drawn(0.5f, drawn);
		AssertThat(drawn.Count).IsEqual(3);
	}

	/// <summary>
	/// Time Control's dial as sub_8260BA60 posts it: sub_8260B708's squares about the backbuffer's centre (half extent
	/// (1.4 + 0.4·i)·360 = 504 and 648), rotation base_i·π/180 + angle (base {90, 0}, 0x8260BAC4). Drawn about the seat's
	/// centre, the quad is the consumer's, corner for corner, and turns counter-clockwise on screen as rot grows.
	/// </summary>
	[TestCase]
	public void DialSegmentsAreDrawnAsStated()
	{
		var origin = new Vector2(640f, 360f);
		for (int i = 0; i < 2; ++i)
		{
			int half = (int)((1.4f + (0.4f * i)) * 360f);
			float rot = ((i == 0 ? 90f : 0f) * 0.017453292f) + 0.7f;
			var segment = new Engine_HudSprite(i, 640 - half, 360 - half, 640 + half, 360 + half, rot,
				new Color(1f, 1f, 1f, 0.8f), 0x51u + (uint)i);
			Transform3D quad = segment.About(origin).Quad(Vector2.Zero, 1f);
			AssertThat(quad.Origin).IsEqualApprox(Vector3.Zero, new Vector3(Eps, Eps, Eps));
			for (int u = 0; u < 2; ++u)
			{
				for (int v = 0; v < 2; ++v)
				{
					float hu = u == 0 ? -half : half;
					float hv = v == 0 ? -half : half;
					var consumer = new Vector2(
						(MathF.Cos(rot) * hu) + (MathF.Sin(rot) * hv), (-MathF.Sin(rot) * hu) + (MathF.Cos(rot) * hv));
					Vector2 ours = HudReticulePetalTests.OurCorner(quad, u, v);
					AssertThat(MathF.Abs(ours.X - consumer.X) < 1e-2f && MathF.Abs(ours.Y + consumer.Y) < 1e-2f)
						.OverrideFailureMessage($"segment {i} uv ({u},{v}): ours {ours}, consumer (y down) {consumer}")
						.IsTrue();
				}
			}

			// Counter-clockwise on the y-up canvas: the local +x axis turns toward +y as rot grows.
			Vector3 axis = quad.Basis.Column0.Normalized();
			AssertThat(axis.X).IsEqualApprox(MathF.Cos(rot), 1e-4f);
			AssertThat(axis.Y).IsEqualApprox(MathF.Sin(rot), 1e-4f);
		}
	}

	/// <summary>Flags bit 16 / 17 (0x82A68898..0x82A688E8) mirror u / v: the quad's local x / y run the other way.</summary>
	[TestCase]
	public void FlagsFlipTheCorners()
	{
		var sprite = new Engine_HudSprite(0, -10f, -5f, 10f, 5f, 0f, Colors.White, 0u);
		Transform3D plain = sprite.Quad(Vector2.Zero, 1f);
		Transform3D flipU = (sprite with { Flags = Engine_HudSprite.FlipU }).Quad(Vector2.Zero, 1f);
		Transform3D flipV = (sprite with { Flags = Engine_HudSprite.FlipV }).Quad(Vector2.Zero, 1f);
		AssertThat(HudReticulePetalTests.OurCorner(flipU, 0, 0)).IsEqualApprox(HudReticulePetalTests.OurCorner(plain, 1, 0), new Vector2(Eps, Eps));
		AssertThat(HudReticulePetalTests.OurCorner(flipV, 0, 0)).IsEqualApprox(HudReticulePetalTests.OurCorner(plain, 0, 1), new Vector2(Eps, Eps));
	}

	/// <summary>The owner kinds GameUi looks up are the ones hud_sprites_stated.cpp states, and the row shapes are
	/// payload_bridge.h's.</summary>
	[TestCase]
	public void OwnerKindsAndRowShapesMatchTheNativeSide()
	{
		if (RepoRoot() is not { } root)
		{
			return;
		}

		string hook = File.ReadAllText(Path.Combine(root, "Fable2", "src", "vfs", "src", "hooks", "hud_sprites_stated.cpp"));
		AssertThat(hook.Contains($"constexpr uint32_t kOwnerReticule = {Refii.Titles.Fable2.GameUi.HudSpriteOwnerReticule}u;", StringComparison.Ordinal)).IsTrue();
		AssertThat(hook.Contains($"constexpr uint32_t kOwnerTimeDial = {Refii.Titles.Fable2.GameUi.HudSpriteOwnerTimeDial}u;", StringComparison.Ordinal)).IsTrue();
		string bridge = File.ReadAllText(Path.Combine(root, "src", "runtime", "include", "core", "payload_bridge.h"));
		AssertThat(bridge.Contains($"#define REFII_HUD_SPRITE_MAX {Engine_HudReticule.MaxSprites}u", StringComparison.Ordinal)).IsTrue();
		AssertThat(bridge.Contains($"#define REFII_HUD_SPRITE_WORDS {Engine_HudSprite.SpriteWords}u", StringComparison.Ordinal)).IsTrue();
		AssertThat(bridge.Contains($"#define REFII_HUD_SPRITE_VALUES {Engine_HudSprite.SpriteValues}u", StringComparison.Ordinal)).IsTrue();
		AssertThat(bridge.Contains($"#define REFII_HUD_SPRITE_PASS_VALUES {Engine_HudSprite.PassValues}u", StringComparison.Ordinal)).IsTrue();
		AssertThat(bridge.Contains($"#define REFII_HUD_SPRITE_OWNER_WORDS {Engine_HudSprite.OwnerWords}u", StringComparison.Ordinal)).IsTrue();
		string exports = File.ReadAllText(Path.Combine(root, "src", "hostcore", "src", "host_exports.cpp"));
		AssertThat(exports.Contains("REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetHudSprites(", StringComparison.Ordinal)).IsTrue();
	}

	private static string? RepoRoot()
	{
		string? at = AppContext.BaseDirectory;
		for (int i = 0; i < 12 && at != null; i++)
		{
			if (File.Exists(Path.Combine(at, "Fable2", "versions", "Fable2TU1", "refii_config.toml")))
			{
				return at;
			}

			at = Path.GetDirectoryName(at);
		}

		return null;
	}
}
