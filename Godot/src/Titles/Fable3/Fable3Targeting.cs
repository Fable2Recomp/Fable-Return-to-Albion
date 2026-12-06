namespace Refii.Titles.Fable3;

using System.Collections.Generic;

/// <summary>
/// Who targets each thing, as the guest's targeted setter leaves it: `@Target.By(thing, players,
/// interact)` (Fable3/src/hooks/src/target_statements.cpp; TU3 sub_826F6298 / disc sub_826C8FA8,
/// player one's byte +0x21, player two's +0x22, the "Interact" icon's gate +0x28).
/// </summary>
/// <remarks>
/// The guest raises ONE highlight and ONE "Interact" icon per target, for whichever player targets
/// it. Split, each half keeps its own player's: the highlight through
/// <see cref="Refii.Core.Engine_TitleGame.TargetedBy"/>, the icon through <see cref="InteractBy"/>
/// (Fable3WorldIcons). A thing no player targets is dropped; one left behind by a destroyed entity is
/// harmless, because both the highlight and the icon are raised only through the setter, which
/// restates a reused address before either shows.
///
/// THE ICON OUTLIVES THE TARGETING BY ITS FADE. When no player targets the thing any more the raiser
/// erases the icon (sub_82178AC8 `bl sub_8226B2E0` 0x821790F4 / disc sub_82178B88), and the erase
/// (sub_82194468, `vt+28` 0x821944FC) asks the icon to die: the HUD-element icon's `vt+28` (TU3
/// sub_82B86B50 / disc sub_82B51FE0) clears its shown flag (`stb r29,0x34(r31)` 0x82B86B7C / 0x82B5200C),
/// marks it dying (`stb r10,0x64(r31)` 0x82B86B88 / 0x82B52018) with one second left (`stfs f0,0x30(r31)`
/// 0x82B86B90 / 0x82B52020), plays slide 2 `Fade Out` (`li r5,2` 0x82B86BA8 / 0x82B52038) and returns 0, so
/// the icon stays in the registry and is stated, fading, for that second. It is still the icon the last
/// targeting raised: <see cref="InteractBy"/> answers those players until a new targeting is stated.
/// </remarks>
public static class Fable3Targeting
{
	/// <summary>Rows kept before the table starts over: well past what two players can target at once.</summary>
	private const int MaxRows = 256;

	private static readonly Dictionary<uint, (int Players, bool Interact)> Rows = new();

	/// <summary>The players whose targeting raised each thing's "Interact" icon, kept through the icon's fade once no player targets it.</summary>
	private static readonly Dictionary<uint, int> Raised = new();

	/// <summary>`@Target.By(thing, players, interact)`.</summary>
	public static void State(uint thing, int players, bool interact)
	{
		if (thing == 0u)
		{
			return;
		}

		players &= 3;
		if (players == 0)
		{
			if (Rows.Remove(thing, out (int Players, bool Interact) last) && last.Interact)
			{
				if (Raised.Count >= MaxRows && !Raised.ContainsKey(thing))
				{
					Raised.Clear();
				}

				Raised[thing] = last.Players;
			}

			return;
		}

		if (Rows.Count >= MaxRows && !Rows.ContainsKey(thing))
		{
			Rows.Clear();
		}

		Raised.Remove(thing);
		Rows[thing] = (players, interact);
	}

	/// <summary>The players targeting <paramref name="thing"/>: bit 0 player one, bit 1 player two; 0 none.</summary>
	public static int TargetedBy(uint thing) =>
		thing != 0u && Rows.TryGetValue(thing, out (int Players, bool Interact) row) ? row.Players : 0;

	/// <summary>
	/// The players whose targeting raises <paramref name="thing"/>'s "Interact" icon: the targeting
	/// players when its targeted component shows the icon (+0x28), else 0 (its pooled prompts are
	/// not that icon's); once no player targets it, the players whose targeting raised the icon now
	/// fading.
	/// </summary>
	public static int InteractBy(uint thing)
	{
		if (thing == 0u)
		{
			return 0;
		}

		if (Rows.TryGetValue(thing, out (int Players, bool Interact) row))
		{
			return row.Interact ? row.Players : 0;
		}

		return Raised.TryGetValue(thing, out int raised) ? raised : 0;
	}

	/// <summary>Forgets every row (a new session; the tests).</summary>
	public static void Clear()
	{
		Rows.Clear();
		Raised.Clear();
	}
}
