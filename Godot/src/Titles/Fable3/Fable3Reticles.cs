namespace Refii.Titles.Fable3;

using System;
using System.Globalization;
using System.Runtime.InteropServices;
using Godot;
using Refii.Host;
using Refii.Ui;

/// <summary>
/// Fable 3's aim reticules — slot 0 the spell target, slot 1 the ranged aim, one record of each per
/// player in the HUD's reticule manager *(H+0x3C) — on the shared <see cref="Engine_HudReticule"/>.
/// The guest pushes each as a render-scene sprite (HudReticule_Draw sub_822906A8 →
/// RenderScene_AddObject at 0x82290a24), which nothing draws under the null device. Its setters state
/// the object (`@Reticule`) and the record as they left it (reticle_hooks.cpp), read back by
/// reticle_feed.cpp.
///
/// THE SPRITE IS COMPUTED HERE, NOT STATED. Fable 2 takes each petal from its post (hud_sprites_stated.cpp);
/// Fable 3's posts are not hooked yet — TU3's draw sub_8228E9B0 builds the same kind of command (vtable
/// 0x8207A728: `fadds f12,f27,f0` / `stfs f12,var_74` the rotation, 0x8228ECC0) and creates it with
/// `bl RenderScene_AddObject` (0x8228ED28, r3 the command) or messages it with `bl RenderObject_PostMessage`
/// (0x8228ED3C, r4 the command), one record per call from sub_82285218 (0x82285274 / 0x82285294) — so
/// until those are stated, <see cref="Sprite"/> is the draw's formula below, the one place it lives.
/// </summary>
public static class Fable3Reticles
{
	/// <summary>sub_822906A8: one sprite on the point, s = (1 − t)·8 + 8, k = (1 − t)·1.25 + 1, angle t·π/2
	/// for both players, rot = angle + π, `targetA` for modes 0..2 and `target` above (0x822907D8..FC).</summary>
	private static string ArtFor(uint mode) =>
		mode <= 2 ? "art\\gui\\persistant\\targeta.tex" : "art\\gui\\persistant\\target.tex";

	/// <summary>The intro as drawn, per [player, slot]: it moves toward the record's counter / 4 at the rate the
	/// shared reticule drew it before Fable 2's sprites were stated.</summary>
	private static readonly float[,] DrawnIntro = new float[2, 2];

	/// <summary>
	/// The draw's one sprite on the point, in the guest's pixels about it, at intro <paramref name="t"/>: half
	/// extents k·s by s, rot = t·π/2 + π, the colour's alpha × t. Its distance r = (1 − m)·0 is 0, so the lock
	/// progress does not move it.
	/// </summary>
	internal static Engine_HudSprite Sprite(float t, float colourR, float colourG, float colourB, float colourA, uint mode)
	{
		float s = ((1f - t) * 8f) + 8f;
		float k = ((1f - t) * 1.25f) + 1f;
		float rot = (t * Mathf.Pi * 0.5f) + Mathf.Pi;
		return new Engine_HudSprite(0, -k * s, -s, k * s, s, rot,
			new Color(colourR, colourG, colourB, colourA * t), Refii.Core.Engine_GameHash.ResourcePath(ArtFor(mode)));
	}

	private static readonly uint[,] Objects = new uint[2, 2];
	private static readonly bool[,] Active = new bool[2, 2];
	private static readonly float[] Values = new float[11];
	private static readonly uint[] Words = new uint[2];
	private static readonly uint[,] CachedGuestFrames = new uint[2, 2];
	private static readonly (Engine_HudReticule.Aim? Aim, float GuestHeight)[,] CachedReads = new (Engine_HudReticule.Aim?, float)[2, 2];

	public static void Register(Engine_UiGuiNatives router) =>
		router.Register("@Reticule", call =>
		{
			int player = call.Argument(0).Text == "0" ? 0 : 1;
			int slot = call.Argument(1).Text == "0" ? 0 : 1;
			uint.TryParse(call.Argument(2).Text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint thing);
			Objects[player, slot] = thing;
			Active[player, slot] = call.Argument(3).Text == "1";
		});

	/// <summary>
	/// One player's slot this frame and the backbuffer height its pixels are in; null while down. The
	/// ranged aim is placed by its world anchor (aimer+0x80 as its setter projected it); the spell
	/// target by the point the guest stated (its projection is computed in a register and only
	/// stored in the record).
	/// </summary>
	public static Engine_HudReticule.Aim? Read(int player, int slot, bool hidden, float delta, out float guestHeight)
	{
		guestHeight = 720f;
		Engine_HudReticule.Aim? aim = hidden ? null : ReadRecord(player, slot, delta, ref guestHeight);
		if (aim is null)
		{
			DrawnIntro[player, slot] = 0f;
		}

		return aim;
	}

	private static Engine_HudReticule.Aim? ReadRecord(int player, int slot, float delta, ref float guestHeight)
	{
		guestHeight = 720f;
		if (!Active[player, slot] || !HostBridge.IsGuestUp)
		{
			return null;
		}

		uint guestFrame = Refii.Core.Engine_GuestFrame.Frame;
		if (guestFrame != 0u && CachedGuestFrames[player, slot] == guestFrame)
		{
			(Engine_HudReticule.Aim? cachedAim, float cachedHeight) = CachedReads[player, slot];
			guestHeight = cachedHeight;
			return cachedAim;
		}

		uint up;
		try
		{
			up = Fable3Bridge.GetReticle((uint)player, (uint)slot, slot == 1 ? Objects[player, slot] : 0u,
				Values, Words);
		}
		catch (EntryPointNotFoundException)
		{
			return null;
		}

		if (up == 0u)
		{
			CachedGuestFrames[player, slot] = guestFrame;
			CachedReads[player, slot] = (null, 720f);
			return null;
		}

		guestHeight = Values[10] > 0f ? Values[10] : 720f;
		int counter = unchecked((int)Words[1]);
		DrawnIntro[player, slot] = Mathf.MoveToward(DrawnIntro[player, slot], Mathf.Clamp(counter * 0.25f, 0f, 1f), delta * 4f);
		float t = DrawnIntro[player, slot];
		var pass = new Engine_HudSprite.Pass(0u, Vector2.Zero, new Vector2(0f, guestHeight),
			new[] { Sprite(t, Values[3], Values[4], Values[5], Values[6], Words[0]) });
		var sprites = new Engine_HudSprite.Set(0u, (uint)slot, pass, null);
		Engine_HudReticule.Aim result = slot == 1
			? new Engine_HudReticule.Aim(
				new Vector3(Values[7], Values[8], Values[9]), sprites,
				Screen: null, Object: Objects[player, slot], Tick: Refii.Core.Engine_TickClock.GuestGameTick,
				StepComplete: Refii.Core.Engine_GuestFrame.Changed)
			: new Engine_HudReticule.Aim(Vector3.Zero, sprites, new Vector2(Values[0], Values[1]));
		CachedGuestFrames[player, slot] = guestFrame;
		CachedReads[player, slot] = (result, guestHeight);
		return result;
	}
}
