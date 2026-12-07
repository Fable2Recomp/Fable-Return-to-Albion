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

	private static uint _targetedFrame;
	private static ulong _targetedProcessFrame = ulong.MaxValue;
	private static readonly Dictionary<uint, int> _targetedBy = new();
	private static readonly uint[] _targetedPairs = new uint[128 * 2];

	/// <summary>
	/// Which players are targeting <paramref name="thing"/> right now, as the guest's targeter
	/// states it (lhECTargeted_SetTargetedByPlayer, target_highlight.cpp): bit 0 player one,
	/// bit 1 player two, 0 when no player targets it. Read once per guest step.
	/// </summary>
	public static int TargetedBy(uint thing)
	{
		uint guestFrame = Engine_GuestFrame.Frame;
		ulong processFrame = Godot.Engine.GetProcessFrames();
		if (guestFrame != 0u
			? guestFrame != _targetedFrame
			: processFrame != _targetedProcessFrame)
		{
			_targetedFrame = guestFrame;
			_targetedProcessFrame = processFrame;
			_targetedBy.Clear();
			int pairs = TryGetAbiVersion() is null || !IsGuestUp
				? 0
				: RefiiHostGetTargetedBy(_targetedPairs, _targetedPairs.Length / 2);
			for (int i = 0; i < pairs; ++i)
			{
				_targetedBy[_targetedPairs[i * 2]] = (int)(_targetedPairs[i * 2 + 1] & 3u);
			}
		}

		return thing != 0u && _targetedBy.TryGetValue(thing, out int mask) ? mask : 0;
	}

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
	/// The weapon switches the menu has pending, as record ids — what the weapons list emphasises
	/// before the weapon in hand until the menu closes and the swap is applied. 0 for none. Stated
	/// by the menu's pick and clear (pending_weapons_stated.cpp).
	/// </summary>
	public static (uint Melee, uint Ranged)? PendingWeapons()
	{
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return null;
		}

		return (HostBridge.Stated(HostBridge.StatedValue.PendingMelee), HostBridge.Stated(HostBridge.StatedValue.PendingRanged));
	}

	/// <summary>The co-op session's raw words off the authoritative network manager (ABI 134).</summary>
	public readonly record struct CoopSessionWords(
		bool ManagerPresent, bool Session, bool Host, bool Client, bool Lost, bool ClientJoined,
		uint PeerCount, uint PlayerOne, uint PlayerTwo, bool GameCopyPresent,
		uint GameMode, uint PlayerTwoPad, bool SplitInEffect)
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

		_coopSessionWords ??= new uint[13];
		uint count = RefiiHostGetCoopSession(_coopSessionWords, (uint)_coopSessionWords.Length);
		if (count == 0)
		{
			return null;
		}

		uint[] w = _coopSessionWords;
		return new CoopSessionWords(
			w[0] != 0, w[1] != 0, w[2] != 0, w[3] != 0, w[4] != 0, w[5] != 0, w[6], w[7], w[8],
			w[9] != 0,
			count >= 12 ? w[10] : 0u, count >= 12 ? w[11] : 0xFFFFFFFFu, count >= 13 && w[12] != 0);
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
	/// <summary>The co-op screen's decision state (screen 24) — see <c>CoopScreen</c> in hero_derived.h.
	/// Words 11..13 (the pickboxes' indices) are not read: each caption is stated by its SetIndex
	/// (<see cref="Engine_UiPickBoxes"/>).</summary>
	public readonly record struct CoopPageState(
		bool Known, int Session, bool OnlineClient, bool RightSignedIn,
		bool PeerReady, bool Flag297, bool Flag298,
		bool Child, bool ChildLevel, int UserRightSave, bool SaveChosen,
		bool[] PickEnabled, int[] PickState, int ProfileLeft, int ProfileRight);

	public static CoopPageState GetCoopState()
	{
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return default;
		}

		uint[] w = _coopWords ??= new uint[20];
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
			true, unchecked((int)w[1]), w[2] != 0u, w[3] != 0u, w[4] != 0u,
			w[5] != 0u, w[6] != 0u, w[7] != 0u, w[8] != 0u, unchecked((int)w[9]), w[10] != 0u,
			new[] { (w[14] & 1u) != 0u, (w[14] & 2u) != 0u, (w[14] & 4u) != 0u },
			new[] { unchecked((int)w[15]), unchecked((int)w[16]), unchecked((int)w[17]) },
			unchecked((int)w[18]), unchecked((int)w[19]));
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
