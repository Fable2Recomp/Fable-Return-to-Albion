using System;
using System.Collections.Generic;
using Godot;

namespace Refii.Ui;

/// <summary>
/// One screen sprite as a title's HUD draw posted it to the guest's render command stream: the
/// command's rectangle (left, top, right, bottom in the guest's backbuffer pixels, y down), its
/// rotation, colour, texture hash and flags, and the sprite's index within its owner. Fable 2 states
/// every post at the call (hud_sprites_stated.cpp; command vtable TU1 0x820A9264, disc 0x820A80DC); the
/// host draws what was posted and computes nothing of it.
/// </summary>
/// <remarks>
/// THE CONSUMER'S QUAD. The sprite's render object (TU1 vtable 0x820F6E50 slot 17, 0x82A67A78; disc
/// 0x82A618B0; Fable 3 TU3 0x82C932E0) draws, in y-down pixels, the corners c ∓ U ∓ V about the rect's
/// centre c with U = (cos rot, −sin rot)·half width and V = (sin rot, cos rot)·half height
/// (0x82A682EC..0x82A683A0), uv (0,0) at c − U − V, (0,1) at c − U + V, (1,1) at c + U + V and (1,0) at
/// c + U − V; flags bit 16 flips u and bit 17 flips v (0x82A68898..0x82A688E8). At rot = 0 those are
/// exactly (left, top) .. (right, bottom) (0x82A680F8..0x82A68184). Mirrored onto the y-up HUD canvas
/// (y → −y) it is the standard counter-clockwise turn by +rot about +Z, so <see cref="Quad"/> scales a
/// unit QuadMesh (uv (0,0) at local (−½, +½)) and turns it by +rot. Two things are not taken: the rotated
/// branch halves the centre in integers (`srawi`/`addze`, 0x82A681A4..0x82A681C8), half a pixel at most
/// on an odd span; and its width factor (W/H)/(16:9 or 4:3) (0x82A682A8..0x82A682B4), which is 1 on the
/// guest's 1280x720 widescreen backbuffer.
///
/// THE CONSUMER'S BLEND. The render object keeps the rect and rotation of the message before the newest
/// (slot 5, sub_82A685F0: +116..+132 copied to +96..+112 when a newer batch arrives) and draws
/// lerp(previous, newest, clamp((render time − previous time) / (newest time − previous time), 0, 1))
/// (0x82A67B14..0x82A67B88, sub_82A67898); colour and texture are the newest message's alone. That
/// is <see cref="Set.Drawn"/>, on the host's one drawing instant
/// (<see cref="Refii.Entities.Engine_DrawnFrame.DrawTick"/>), each pass stamped by the guest frame it
/// was posted in. The guest truncates the blended rect to integers; the host keeps it fractional.
/// </remarks>
public readonly record struct Engine_HudSprite(
	int Index, float Left, float Top, float Right, float Bottom, float Rotation, Color Colour, uint Texture,
	uint Flags = 0u)
{
	/// <summary>Flags bit 16: u runs right to left.</summary>
	public const uint FlipU = 0x10000u;

	/// <summary>Flags bit 17: v runs bottom to top.</summary>
	public const uint FlipV = 0x20000u;

	/// <summary>Native row shapes (core/payload_bridge.h: REFII_HUD_SPRITE_*).</summary>
	public const int OwnerWords = 6;
	public const int PassValues = 4;
	public const int SpriteWords = 3;
	public const int SpriteValues = 9;

	/// <summary>The rect's centre, guest pixels, y down.</summary>
	public Vector2 Centre => new((Left + Right) * 0.5f, (Top + Bottom) * 0.5f);

	/// <summary>Half the rect's width and height, guest pixels.</summary>
	public Vector2 HalfExtent => new((Right - Left) * 0.5f, (Bottom - Top) * 0.5f);

	/// <summary>The same sprite with its rect measured from <paramref name="origin"/>.</summary>
	public Engine_HudSprite About(Vector2 origin) =>
		this with { Left = Left - origin.X, Top = Top - origin.Y, Right = Right - origin.X, Bottom = Bottom - origin.Y };

	/// <summary>
	/// The consumer's blend (sub_82A67898): rect and rotation from <paramref name="previous"/> toward
	/// <paramref name="current"/> by <paramref name="alpha"/>; colour, texture and flags are the current's.
	/// </summary>
	public static Engine_HudSprite Blend(in Engine_HudSprite previous, in Engine_HudSprite current, float alpha) =>
		current with
		{
			Left = Mathf.Lerp(previous.Left, current.Left, alpha),
			Top = Mathf.Lerp(previous.Top, current.Top, alpha),
			Right = Mathf.Lerp(previous.Right, current.Right, alpha),
			Bottom = Mathf.Lerp(previous.Bottom, current.Bottom, alpha),
			Rotation = Mathf.Lerp(previous.Rotation, current.Rotation, alpha),
		};

	/// <summary>
	/// The sprite's quad on the y-up HUD canvas: its rect (already measured from the point the caller
	/// places) centred at <paramref name="at"/> + its centre with y flipped, all scaled by
	/// <paramref name="scale"/> canvas units per guest pixel, turned by +rot about +Z (see the remarks).
	/// </summary>
	public Transform3D Quad(Vector2 at, float scale)
	{
		Vector2 centre = Centre;
		Vector2 half = HalfExtent;
		float width = 2f * half.X * scale * ((Flags & FlipU) != 0u ? -1f : 1f);
		float height = 2f * half.Y * scale * ((Flags & FlipV) != 0u ? -1f : 1f);
		Basis basis = new Basis(Vector3.Back, Rotation) * Basis.FromScale(new Vector3(width, height, 1f));
		return new Transform3D(basis, new Vector3(at.X + (centre.X * scale), at.Y - (centre.Y * scale), 0f));
	}

	/// <summary>One draw pass of one owner: the guest frame it was posted in, the point it placed its
	/// sprites about and the backbuffer they are in (guest pixels), and its sprites.</summary>
	public sealed record Pass(uint Frame, Vector2 Origin, Vector2 Backbuffer, Engine_HudSprite[] Sprites);

	/// <summary>An owner's sprites: its newest pass and the one before it (null when none).</summary>
	public sealed record Set(uint Kind, uint Key, Pass Current, Pass? Previous)
	{
		/// <summary>
		/// The consumer's weight: where <paramref name="drawStamp"/> falls from the previous pass's stamp to
		/// the current's, clamped to 0..1; 1 when either is unknown or they do not ascend.
		/// </summary>
		public static float BlendAlpha(double previousStamp, double currentStamp, double drawStamp)
		{
			if (double.IsNaN(previousStamp) || double.IsNaN(currentStamp) || double.IsNaN(drawStamp) ||
				currentStamp <= previousStamp)
			{
				return 1f;
			}

			return (float)Math.Clamp((drawStamp - previousStamp) / (currentStamp - previousStamp), 0.0, 1.0);
		}

		/// <summary>
		/// The sprites drawn at <paramref name="alpha"/>, each measured from its pass's origin: every current
		/// sprite, blended from the previous pass's sprite of the same index when there is one. Clears
		/// <paramref name="into"/> first.
		/// </summary>
		public void Drawn(float alpha, List<Engine_HudSprite> into)
		{
			into.Clear();
			foreach (Engine_HudSprite sprite in Current.Sprites)
			{
				Engine_HudSprite now = sprite.About(Current.Origin);
				Engine_HudSprite? before = null;
				if (Previous is { } previous)
				{
					foreach (Engine_HudSprite old in previous.Sprites)
					{
						if (old.Index == sprite.Index)
						{
							before = old.About(previous.Origin);
							break;
						}
					}
				}

				into.Add(before is { } from ? Blend(from, now, alpha) : now);
			}
		}
	}

	/// <summary>
	/// The owners in RefiiHostGetHudSprites' rows (core/payload_bridge.h): <paramref name="owners"/> owners of
	/// <see cref="OwnerWords"/> words and 2·<see cref="PassValues"/> values each, and their sprites in order —
	/// each owner's current rows, then its previous rows. Appends to <paramref name="into"/>.
	/// </summary>
	public static void ReadOwners(int owners, uint[] ownerWords, float[] ownerValues, uint[] spriteWords,
		float[] spriteValues, List<Set> into)
	{
		int row = 0;
		for (int o = 0; o < owners; ++o)
		{
			int w = o * OwnerWords;
			int v = o * 2 * PassValues;
			uint kind = ownerWords[w];
			uint key = ownerWords[w + 1];
			Pass current = ReadPass(ownerWords[w + 2], (int)ownerWords[w + 3], ownerValues, v, spriteWords, spriteValues, ref row);
			int previousCount = (int)ownerWords[w + 5];
			Pass? previous = previousCount > 0
				? ReadPass(ownerWords[w + 4], previousCount, ownerValues, v + PassValues, spriteWords, spriteValues, ref row)
				: null;
			into.Add(new Set(kind, key, current, previous));
		}
	}

	private static Pass ReadPass(uint frame, int count, float[] ownerValues, int at, uint[] spriteWords,
		float[] spriteValues, ref int row)
	{
		var sprites = new Engine_HudSprite[count];
		for (int i = 0; i < count; ++i, ++row)
		{
			int w = row * SpriteWords;
			int v = row * SpriteValues;
			sprites[i] = new Engine_HudSprite(
				(int)spriteWords[w], spriteValues[v], spriteValues[v + 1], spriteValues[v + 2], spriteValues[v + 3],
				spriteValues[v + 4], new Color(spriteValues[v + 5], spriteValues[v + 6], spriteValues[v + 7], spriteValues[v + 8]),
				spriteWords[w + 1], spriteWords[w + 2]);
		}

		return new Pass(frame, new Vector2(ownerValues[at], ownerValues[at + 1]),
			new Vector2(ownerValues[at + 2], ownerValues[at + 3]), sprites);
	}
}
