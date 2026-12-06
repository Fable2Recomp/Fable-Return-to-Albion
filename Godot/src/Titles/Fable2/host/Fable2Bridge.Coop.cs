using Godot;
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using Refii.Core;
using Refii.Text;
using Refii.Ui;
using static Refii.Ui.Engine_UiModel;

namespace Refii.Titles.Fable2;

using Refii.Host;
using static Refii.Host.HostBridge;

public static partial class Fable2Bridge
{
	/// <summary>
	/// The next question a co-op script put to the partner (core/coop_consent.cpp): its ticket,
	/// kind (1 sleep, 2 sex), asking player (1 or 2) and detail (the sleep type); null when none.
	/// </summary>
	[ThreadStatic]
	private static byte[]? _consentText;

	private static float[]? _exitRequestAt;

	/// <summary>
	/// The player who owns the open in-game GUI (1 or 2) — the guest's own owner of its pause and
	/// what opens from it, sampled every guest tick. Meaningful while a menu is open.
	/// </summary>
	public static int GetMenuOwner() => TryGetAbiVersion() is null ? 1 : RefiiHostGetMenuOwner();

	/// <summary>
	/// The player whose expression wheel is open (1 or 2), 0 for none — as the guest's wheel open and
	/// close state it (lhGuiManager OpenExpressionWheel TU1 0x8236F110 / disc 0x82337310, the record
	/// id it hands the wheel; CloseExpressionWheel 0x8236F340 / 0x82337540).
	/// </summary>
	public static int GetExpressionWheelPlayer() =>
		TryGetAbiVersion() is null ? 0 : RefiiHostGetExpressionWheelPlayer();

	/// <summary>
	/// The players a region exit refused since the last call because their partner was out of
	/// range (bit 0 player one, bit 1 player two) — the co-op travel rule, once per approach.
	/// Read-and-clear.
	/// </summary>
	public static int TakeExitRefused() => TryGetAbiVersion() is null ? 0 : RefiiHostTakeExitRefused();

	/// <summary>
	/// Online: this machine's player stands at a region exit waiting for the partner (the co-op
	/// travel rule) — restated to the peer, which tells its player.
	/// </summary>
	public static bool ExitWaiting() => TryGetAbiVersion() is not null && IsGuestUp && RefiiHostGetExitWaiting() != 0;

	/// <summary>
	/// The online joiner's newest region-exit use: a sequence (0 = none yet) and the exit's guest
	/// position. Restated to the host, which fires the exit standing there.
	/// </summary>
	public static (uint Sequence, float X, float Y, float Z) ExitRequest()
	{
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return (0u, 0f, 0f, 0f);
		}

		float[] at = _exitRequestAt ??= new float[3];
		uint sequence = RefiiHostGetExitRequest(at);
		return (sequence, at[0], at[1], at[2]);
	}

	/// <summary>
	/// The things whose use prompt answers player two this frame — the nearer player's, in co-op
	/// (coop_hero_hooks.cpp) — into <paramref name="into"/>; returns the count. A pooled world
	/// icon's <see cref="WorldSprite.Entity"/> is its prompted thing.
	/// </summary>
	public static int GetPlayerTwoPrompts(uint[] into) =>
		TryGetAbiVersion() is null || !IsGuestUp ? 0 : RefiiHostGetPlayerTwoPrompts(into, into.Length);

	/// <summary>The things whose use prompt only player two sees this frame (player one's half hides them).</summary>
	public static int GetPlayerOneHiddenPrompts(uint[] into) =>
		TryGetAbiVersion() is null || !IsGuestUp ? 0 : RefiiHostGetPlayerOneHiddenPrompts(into, into.Length);

	/// <summary>Player two's own hold-to-use meter: the fraction 0..1 and whether they hold A.</summary>
	public static (float Fraction, bool Pressed) GetPlayerTwoHold()
	{
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return (0f, false);
		}

		try
		{
			RefiiHostGetPlayerTwoHold(out float fraction, out int pressed);
			return (fraction, pressed != 0);
		}
		catch (EntryPointNotFoundException)
		{
			return (0f, false);
		}
	}

	/// <summary>
	/// This player's role in a co-op session, as the network manager states it: 0 no session,
	/// 1 host, 2 joiner. SOLO READS AS HOST — a single-player game has <c>+52</c> and <c>+53</c>
	/// <summary>The chosen co-op hero save's directory name, or null when none is chosen.</summary>
	public static string? CoopHeroSaveName()
	{
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return null;
		}

		byte[] buffer = new byte[256];
		uint written = RefiiHostGetCoopHeroSaveName(buffer, (uint)buffer.Length);
		return written == 0 ? null : System.Text.Encoding.UTF8.GetString(buffer, 0, (int)Math.Min(written, (uint)buffer.Length - 1));
	}

	/// <summary>The hero's face record (component 17) and its tan, fat (0..1) and height (-1..1).</summary>
	public static (uint Face, float Fat, float Height, float Tan)? HeroLooks()
	{
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return null;
		}

		return RefiiHostGetHeroLooks(out uint face, out float fat, out float height, out float tan) != 0
			? (face, fat, height, tan)
			: null;
	}

	/// <summary>
	/// The net ids of the item entities player 1 or 2 holds on THIS machine (ABI 135; the full
	/// 64-bit uid since 170) — what the host sends so a client attaches the replicas rather than
	/// making its own. Null when the player has no body here; zero for an empty slot.
	/// </summary>
	public static (ulong Melee, ulong Ranged)? CoopHeldUids(uint player)
	{
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return null;
		}

		return RefiiHostGetCoopHeldUids(player, out ulong melee, out ulong ranged) != 0
			? (melee, ranged)
			: null;
	}

	/// <summary>
	/// The hero's equipped weapons as GDB record ids — the same id space the inventory records
	/// carry — or null when the hero has no weapon set. 0 in a slot means it is empty.
	/// </summary>
	public static (uint Melee, uint Ranged)? HeroWeapons()
	{
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return null;
		}

		return RefiiHostGetHeroWeapons(out uint melee, out uint ranged) != 0 ? (melee, ranged) : null;
	}

	/// <summary>
	/// The weapon switches the menu has pending (ABI 236), as record ids — what the weapons list
	/// emphasises before the weapon in hand until play resumes and the swap lands. 0 for none.
	/// </summary>
	public static (uint Melee, uint Ranged)? PendingWeapons()
	{
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return null;
		}

		RefiiHostGetPendingWeapons(out uint melee, out uint ranged);
		return (melee, ranged);
	}

	/// <summary>The co-op session's raw words off the authoritative network manager (ABI 134).</summary>
	public readonly record struct CoopSessionWords(
		bool ManagerPresent, bool Session, bool Host, bool Client, bool Lost, bool ClientJoined,
		uint PeerCount, uint PlayerOne, uint PlayerTwo, bool GameCopyPresent,
		uint GameMode, uint PlayerTwoPad)
	{
		/// <summary>`game+284 == 2` — the guest's own `IsLocalCoopGame` (`sub_82340300`).</summary>
		public bool LocalCoop => GameMode == 2u;
	}

	public static CoopSessionWords? CoopSessionRaw()
	{
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return null;
		}

		_coopSessionWords ??= new uint[12];
		uint count = RefiiHostGetCoopSession(_coopSessionWords, (uint)_coopSessionWords.Length);
		if (count == 0)
		{
			return null;
		}

		uint[] w = _coopSessionWords;
		return new CoopSessionWords(
			w[0] != 0, w[1] != 0, w[2] != 0, w[3] != 0, w[4] != 0, w[5] != 0, w[6], w[7], w[8],
			w[9] != 0,
			count >= 12 ? w[10] : 0u, count >= 12 ? w[11] : 0xFFFFFFFFu);
	}

	/// <summary>The co-op screen's own state — see <see cref="CoopScreen"/>.</summary>
	/// <param name="LeftFocus">Player one's focused row (`+44`).</param>
	/// <param name="LeftAccepted">Player one has accepted (`+48`).</param>
	/// <param name="RightFocus">Player two's focused pickbox, 0..2 (`+156`).</param>
	/// <param name="RightAccepted">Player two has accepted (`+160`).</param>
	/// <param name="PickerOpen">Player two's save picker is up (`+304`).</param>
	/// <param name="PickerCursor">The picked save, 0-based (`+392`).</param>
	/// <param name="Saves">The picker's cards, in save order: the guest's finished text and whether
	/// the save's header parsed (A is refused on one that did not).</param>
	/// <param name="Closing">The screen is closing (`+268`); it takes no input.</param>
	public readonly record struct CoopScreenState(
		int LeftFocus, bool LeftAccepted, int RightFocus, bool RightAccepted, bool PickerOpen,
		int PickerCursor, IReadOnlyList<(string Text, bool Valid)> Saves, bool Closing);

	/// <summary>
	/// The co-op screen's state, or null when screen 24 is not up. <paramref name="withText"/>
	/// reads the picker's card text too, which only matters when the picker opens.
	/// </summary>
	public static CoopScreenState? CoopScreen(bool withText)
	{
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return null;
		}

		uint[] words = new uint[10];
		byte[]? text = withText ? new byte[8192] : null;
		if (RefiiHostGetCoopScreen(words, (uint)words.Length, text, (uint)(text?.Length ?? 0)) < 10u)
		{
			return null;
		}

		var saves = new List<(string Text, bool Valid)>();
		int at = 0;
		for (int i = 0; i < (int)words[7]; ++i)
		{
			string line = string.Empty;
			if (text is not null && at < text.Length && Array.IndexOf(text, (byte)0, at) is var end and >= 0)
			{
				line = Encoding.UTF8.GetString(text, at, end - at);
				at = end + 1;
			}

			saves.Add((line, i < 32 && (words[8] & (1u << i)) != 0u));
		}

		return new CoopScreenState(
			(int)words[0], words[1] != 0u, (int)words[2], words[3] != 0u, words[4] != 0u,
			(int)words[5], saves, words[9] != 0u);
	}

	/// <summary>
	/// Both co-op screen figures: player two's henchman (`screen+276`) and the player-one mannequin
	/// the original spawns for the left page (`screen+280`'s preview ticket). An entity is 0 for a
	/// figure not standing; null when screen 24 is not up.
	/// </summary>
	public static (uint Henchman, uint PlayerOne)? CoopFigures()
	{
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return null;
		}

		uint[] words = new uint[4];
		return RefiiHostGetCoopFigures(words, (uint)words.Length) >= 4u ? (words[0], words[2]) : null;
	}

	/// <summary>
	/// The HeroState version the pump last APPLIED to a player's body (1 host, 2 joiner), 0 when
	/// none has been, or when the bridge is down. The receiver acks a version only once this
	/// reports it.
	/// </summary>
	public static uint HeroStateApplied(uint player)
	{
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return 0u;
		}

		try
		{
			return RefiiHostGetHeroStateApplied(player);
		}
		catch (DllNotFoundException)
		{
			return 0u;
		}
		catch (EntryPointNotFoundException)
		{
			return 0u;
		}
	}

	public static (uint Ticket, int Kind, int Asker, int Detail, string Text)? ConsentTake()
	{
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return null;
		}

		try
		{
			byte[] text = _consentText ??= new byte[256];
			if (RefiiHostConsentTake(out uint ticket, out int kind, out int asker, out int detail, text, (uint)text.Length) == 0)
			{
				return null;
			}

			int length = Array.IndexOf(text, (byte)0);
			return (ticket, kind, asker, detail,
				System.Text.Encoding.UTF8.GetString(text, 0, length < 0 ? text.Length : length));
		}
		catch (DllNotFoundException)
		{
			return null;
		}
		catch (EntryPointNotFoundException)
		{
			return null;
		}
	}

	/// <summary>The partner's answer to a question from <see cref="ConsentTake"/>.</summary>
	public static void ConsentGive(uint ticket, bool yes)
	{
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return;
		}

		try
		{
			RefiiHostConsentGive(ticket, yes ? 1 : 0);
		}
		catch (DllNotFoundException)
		{
		}
		catch (EntryPointNotFoundException)
		{
		}
	}

	/// <summary>The co-op screen's decision state (screen 24) — see <c>CoopScreen</c> in hero_derived.h.
	/// Words 13..15 (the pickboxes' indices) are not read: each caption is stated by its SetIndex
	/// (<see cref="Engine_UiPickBoxes"/>).</summary>
	public readonly record struct CoopPageState(
		bool Known, int Session, bool OnlineClient, bool RightSignedIn,
		bool AcceptedLeft, bool AcceptedRight, bool PeerReady, bool Flag297, bool Flag298,
		bool Child, bool ChildLevel, int UserRightSave, bool SaveChosen,
		bool[] PickEnabled, int[] PickState, int ProfileLeft, int ProfileRight);

	public static CoopPageState GetCoopState()
	{
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return default;
		}

		uint[] w = _coopWords ??= new uint[22];
		try
		{
			if (RefiiHostGetCoopState(w, (uint)w.Length) == 0u)
			{
				return default;
			}
		}
		catch (System.EntryPointNotFoundException)
		{
			return default;
		}

		return new CoopPageState(
			true, unchecked((int)w[1]), w[2] != 0u, w[3] != 0u, w[4] != 0u, w[5] != 0u, w[6] != 0u,
			w[7] != 0u, w[8] != 0u, w[9] != 0u, w[10] != 0u, unchecked((int)w[11]), w[12] != 0u,
			new[] { (w[16] & 1u) != 0u, (w[16] & 2u) != 0u, (w[16] & 4u) != 0u },
			new[] { unchecked((int)w[17]), unchecked((int)w[18]), unchecked((int)w[19]) },
			unchecked((int)w[20]), unchecked((int)w[21]));
	}

	/// <summary>
	/// The building entity the guest's own per-frame query finds the HERO standing in, 0 when it
	/// finds none. Null when the guest is not up, the hero is not built, or the guest did not
	/// ask this frame — hold what was last read.
	/// </summary>
	/// <remarks>
	/// The query is `sub_828330C8` (through `sub_821D8508`): a ray 10.5 units down from the
	/// entity, kept when it lands on an entity whose byte +144 has 0x40. `sub_821AA080` runs it
	/// on the hero to scale the light shafts by `flt_833191F8` indoors. Its answer is cached on
	/// the hero's component 128 — a weak reference at +12 (node pointer at +16) stamped at +20
	/// with the frame counter `dword_83319650` — and that cached answer is what is read here.
	/// Hero: `World = *(*(*(*(0x83496AB8)+12)+88)+4)`, node `*(*(World)+108)`, entity `*node`;
	/// component: entity+52 bit 0, slot byte at `*(entity+140)+128`, pointer at
	/// `*(entity+72) + slot*8 + 4` — all as `sub_821AA080` walks them.
	/// </remarks>
	public static uint? HeroBuilding()
	{
		static uint Word(uint at) => at >= 0x10000u && TryPeekWord(at, out uint w) ? w : 0u;

		uint root = Word(GuestAddress(0x83496AB8u));
		uint world = Word(Word(Word(root + 12u) + 88u) + 4u);
		uint hero = Word(Word(Word(world) + 108u));
		return root == 0 || world == 0 ? null : BuildingOf(hero);
	}

	/// <summary>
	/// <see cref="HeroBuilding"/> for player two: the same cached answer on player two's own
	/// component 128, which the guest fills for either player (`sub_821CC460`, gated by
	/// `sub_82232778` on P+104 and P+112, queries the owner's component 128 through
	/// `sub_821D8508`). Null without a player two or an answer this frame.
	/// </summary>
	public static uint? PlayerTwoBuilding()
	{
		(_, uint two) = CoopPlayerEntities();
		return two == 0 ? null : BuildingOf(two);
	}

	/// <summary>The building cached on <paramref name="hero"/>'s component 128 within the last two frames.</summary>
	private static uint? BuildingOf(uint hero)
	{
		static uint Word(uint at) => at >= 0x10000u && TryPeekWord(at, out uint w) ? w : 0u;

		if (hero == 0 || (Word(hero + 52u) & 1u) == 0)
		{
			return null;
		}

		uint slots = Word(hero + 140u);
		uint table = Word(hero + 72u);
		if (slots == 0 || table == 0)
		{
			return null;
		}

		uint component = Word(table + ((Word(slots + 128u) >> 24) * 8u) + 4u);
		if (component == 0)
		{
			return null;
		}

		Span<uint> cache = stackalloc uint[2];
		int cacheCount = Peek(component + 16u, cache);
		uint frame = Word(GuestAddress(0x83319650u));
		if (cacheCount != 2 || frame - cache[1] > 2u)
		{
			return null;
		}

		return cache[0] != 0 ? Word(cache[0]) : 0u;
	}

}
