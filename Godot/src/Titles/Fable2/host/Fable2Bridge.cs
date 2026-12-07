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

/// <summary>
/// Fable 2's own part of the host bridge's ABI: the co-op hero and screen, the pub games, quests,
/// family, property and shops, the hero's inventory and looks, the loading screens, the front end
/// and pause, and the Fable 2 UI feeds. Bound from the same library (Fable 2's instance,
/// <c>bin/Fable2/</c>); the shell's <see cref="HostBridge"/> binds only the shared ABI.
/// </summary>
public static partial class Fable2Bridge
{
	static Fable2Bridge() => Refii.Core.Engine_NativeLibraries.Install();

	private static uint[]? _coopSessionWords;

	private static uint[]? _coopWords;

	public static (uint Generation, ulong Result) GetNewGameState()
	{
		if (TryGetAbiVersion() is null || !IsGuestUp) return default;
		long frame = Refii.Core.Engine_FramePhases.FrameIndex;
		if (frame == _newGameStateFrame)
		{
			return _newGameStateCached;
		}
		ulong result = RefiiHostGetNewGameState(out uint generation);
		_newGameStateCached = (generation, result);
		_newGameStateFrame = frame;
		return _newGameStateCached;
	}

	private static long _newGameStateFrame = -1;

	private static (uint Generation, ulong Result) _newGameStateCached;

	public static uint GetGoldenCockInteraction() =>
		TryGetAbiVersion() is not null && IsGuestUp ? RefiiHostGetGoldenCockInteraction() : 0u;

	/// <summary>
	/// Which pause tabs the guest itself would offer — bit N set means tab N (2..8) is
	/// available. The guest's own prev/next skips an unavailable tab (`sub_826B83D0`) but its
	/// push does NOT re-check, so the owned menu must ghost these entries itself. Fails open
	/// to all-available; unavailability only ever comes from a completed read of the guest's
	/// own restriction flags (a childhood/cutscene gate on the hero entity).
	/// </summary>
	public static uint PauseTabsAvailable() =>
		TryGetAbiVersion() is null ? AllPauseTabs : RefiiHostPauseTabsAvailable();

	/// <summary>
	/// True while the abilities screen's spell-assignment blade is up: between the guest's own
	/// enter (`sub_826C2480`) and exit (`sub_826C25C0`) of that mode.
	/// </summary>
	public static bool AbilitiesAssignmentOpen() =>
		HostBridge.Stated(HostBridge.StatedValue.AbilitiesAssignMode) == 1u;

	/// <summary>Re-enumerates saved games on disk so the guest save count updates cleanly.</summary>
	public static void RefreshSaveState()
	{
		if (TryGetAbiVersion() is null)
		{
			return;
		}

		try
		{
			RefiiHostRefreshSaveState();
		}
		catch (EntryPointNotFoundException)
		{
		}
	}

	/// <summary>
	/// The brightness the guest's camera holds, `G = 1.4 − 0.8·slider` (0.6..1.4, 1.0 at rest):
	/// the Video page writes it at `S+0x14` (0x829C08A4 commit, plus preview, revert and the
	/// profile restores), the camera publishes it every frame (0x821A6188) and the tonemap takes
	/// `pow(colour, G × 0.45454544)` as c78. Null when no camera is up.
	/// </summary>
	/// <remarks>
	/// Six guest sites write the field and none carries it as an argument, so it is read where
	/// the camera keeps it. Which camera follows `sub_823893C0`: the front end's
	/// (`dword_83496AC0`, `vt[5]` = `+0xC` → `+0x1C`) while `byte_83496AC4` is set, else the
	/// game's (`dword_83496AB8`, `vt[5]` = `+0xC` → `+0x6C`); either way `S = *(R+4)`.
	/// </remarks>
	public static float? GuestBrightness()
	{
		uint frontEnd = PickByBuild(0x83496AC0u, 0x83496928u);
		uint frontEndUp = PickByBuild(0x83496AC4u, 0x83496925u);
		uint game = PickByBuild(0x83496AB8u, 0x83496920u);

		static uint Word(uint address) => TryPeekWord(address, out uint value) ? value : 0u;
		static bool Plausible(uint address) => address >= 0x10000u && address < 0xC0000000u;

		uint aligned = frontEndUp & ~3u;
		int shift = 24 - (int)((frontEndUp & 3u) * 8u);
		bool useFrontEnd = Word(frontEnd) != 0 && ((Word(aligned) >> shift) & 0xFFu) != 0;

		uint root = Word(useFrontEnd ? frontEnd : game);
		if (!Plausible(root))
		{
			return null;
		}

		uint inner = Word(root + 0xC);
		uint wrapper = Plausible(inner) ? Word(inner + (useFrontEnd ? 0x1Cu : 0x6Cu)) : 0u;
		uint camera = Plausible(wrapper) ? Word(wrapper + 4) : 0u;
		if (!Plausible(camera))
		{
			return null;
		}

		float g = System.BitConverter.Int32BitsToSingle((int)Word(camera + 0x14));
		return float.IsFinite(g) && g is >= 0.5f and <= 1.5f ? g : null;
	}

	/// <summary>Reads the hero's derived state. See <see cref="HeroDerived"/>.</summary>
	public static HeroDerived GetHeroDerived()
	{
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return default;
		}

		// Twelve words: the bridge fills slots 0..11 and clamps to the capacity given, so a
		// shorter buffer silently drops the trick count and the flags read below.
		var words = new uint[12];
		var values = new float[26];
		var title = new byte[64];
		var dog = new byte[64];
		var stats = new int[124];
		var tricks = new uint[32];
		int known;
		try
		{
			known = RefiiHostGetHeroDerived(
				words, (uint)words.Length, values, (uint)values.Length,
				title, (uint)title.Length, dog, (uint)dog.Length,
				stats, (uint)stats.Length, tricks, (uint)tricks.Length);
		}
		catch (EntryPointNotFoundException)
		{
			return default;
		}

		if (known == 0)
		{
			return default;
		}

		var attractiveness = new float[11];
		System.Array.Copy(values, 6, attractiveness, 0, 11);

		var spell = new float[6];
		System.Array.Copy(values, 20, spell, 0, 6);

		return new HeroDerived(
			true,
			values[0], values[1], values[2],
			values[3], values[4], values[5],
			unchecked((int)words[1]),
			Utf8(title),
			attractiveness, values[17],
			words[2] != 0u,
			unchecked((int)words[5]), unchecked((int)words[6]),
			unchecked((int)words[3]), Utf8(dog), words[9],
			Trim(tricks, words[7]),
			stats, words[8] != 0u,
			spell,
			words[10],
			words[11]);
	}

	[System.ThreadStatic]
	private static uint[]? _pubGameValues;

	[System.ThreadStatic]
	private static byte[]? _pubGameName, _pubGameVariation;

	[DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
	private static extern ulong RefiiHostGetNewGameState(out uint generation);

	[DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
	private static extern uint RefiiHostGetGoldenCockInteraction();

	[DllImport(Library)]
	private static extern void RefiiHostRefreshSaveState();

	[DllImport(Library)]
	private static extern int RefiiHostGetMenuOwner();

	[DllImport(Library)]
	private static extern int RefiiHostGetExpressionWheelPlayer();

	[DllImport(Library)]
	private static extern int RefiiHostTakeExitRefused();

	[DllImport(Library)]
	private static extern int RefiiHostGetPlayerTwoPrompts(uint[] outThings, int capacity);

	[DllImport(Library)]
	private static extern int RefiiHostGetPlayerOneHiddenPrompts(uint[] outThings, int capacity);

	[DllImport(Library)]
	private static extern int RefiiHostGetTargetedBy(uint[] outPairs, int capacityPairs);

	[DllImport(Library)]
	private static extern int RefiiHostGetPlayerTwoHold(out float fraction, out int pressed);

	[DllImport(Library)]
	private static extern uint RefiiHostGetProperties(int player, [Out] byte[] text, uint capacity);

	[DllImport(Library)]
	private static extern int RefiiHostTakePropertyNotice(out int kind, out ulong uid);

	[DllImport(Library)]
	private static extern int RefiiHostGetPartnership(out int kind);

	[DllImport(Library)]
	private static extern int RefiiHostGetItemCount(int player, uint definition);

	[DllImport(Library)]
	private static extern uint RefiiHostTakeEstateIntent(byte[] outBuffer, uint capacity);

	[DllImport(Library)]
	private static extern int RefiiHostSetPartnership(int kind);

	[DllImport(Library)]
	private static extern int RefiiHostGetOpinionOfUid(ulong uid, int player, [Out] float[] axes);

	[DllImport(Library)]
	private static extern int RefiiHostGetExitWaiting();

	[DllImport(Library)]
	private static extern uint RefiiHostGetExitRequest(float[] outXyz);

	[DllImport(Library)]
	private static extern uint RefiiHostGetCoopHeroSaveName(byte[] outText, uint capacity);

	[DllImport(Library)]
	private static extern uint RefiiHostGetCoopSession(uint[] outWords, uint capacity);

	[DllImport(Library)]
	private static extern uint RefiiHostGetHeroLooks(out uint face, out float fat, out float height, out float tan);

	[DllImport(Library)]
	private static extern uint RefiiHostGetHeroWeapons(out uint melee, out uint ranged);

	[DllImport(Library)]
	private static extern uint RefiiHostGetCoopHeldUids(uint player, out ulong melee, out ulong ranged);

	[DllImport(Library)]
	private static extern uint RefiiHostGetHeroStateApplied(uint player);

	[DllImport(Library)]
	private static extern uint RefiiHostGetPlayerTwoTargetedQuery([Out] uint[] words, uint capacity);

	[DllImport(Library)]
	private static extern uint RefiiHostGetPlayerTwoHud(ref uint target, [Out] byte[] text, uint capacity);

	[DllImport(Library)]
	private static extern uint RefiiHostGetQuestLog(uint[] outWords, uint wordCapacity);

	[DllImport(Library)]
	private static extern uint RefiiHostPauseTabsAvailable();

	[DllImport(Library)]
	private static extern uint RefiiHostGetCompanionEntity();

	[DllImport(Library)]
	private static extern uint RefiiHostGetMinimapLive(uint[] outWords, uint capacity);

	[DllImport(Library)]
	private static extern uint RefiiHostGetQuestTaskStates(uint recordId, byte[] completed, uint capacity);

	[DllImport(Library)]
	private static extern uint RefiiHostGetCoopState(uint[] words, uint capacity);

	[DllImport(Library)]
	private static extern uint RefiiHostGetCompletedQuests(
		uint index, out uint outRecord, out int outMoney, out int outRenown,
		byte[] outConclusion, uint conclusionCapacity);

	[DllImport(Library)]
	private static extern int RefiiHostConsentTake(out uint ticket, out int kind, out int asker, out int detail,
		[Out] byte[] text, uint capacity);

	[DllImport(Library)]
	private static extern void RefiiHostConsentGive(uint ticket, int yes);

	[DllImport(Library)]
	private static extern int RefiiHostGetHeroDerived(
		uint[] words, uint wordCapacity, float[] values, uint valueCapacity,
		byte[] titleTag, uint titleCapacity, byte[] dogName, uint dogCapacity,
		int[] stats, uint statsCapacity, uint[] trickIds, uint trickCapacity);

	[DllImport(Library)]
	private static extern uint RefiiHostGetHeroInventoryItems(uint[]? outWords, uint wordCapacity);

	[DllImport(Library)]
	private static extern uint RefiiHostGetEntityWornDyes(uint entity, [Out] uint[] outWords, uint wordCapacity);

	[DllImport(Library)]
	private static extern uint RefiiHostGetEntityScars(uint entity, [Out] uint[] outWords, uint wordCapacity);

	[DllImport(Library)]
	private static extern uint RefiiHostGetEntityGender(uint entity);

	[DllImport(Library)]
	private static extern uint RefiiHostGetPlayerInventory(int player, uint[]? outWords, uint wordCapacity);

	[DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
	private static extern int RefiiHostGetPubGame(
		[Out] uint[] values,
		[Out] byte[] name,
		uint nameCapacity,
		[Out] byte[] variation,
		uint variationCapacity);

	[DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
	private static extern int RefiiHostGetPubGameProfile(
		[Out] uint[] values,
		[Out] byte[] name,
		uint nameCapacity,
		[Out] byte[] language,
		uint languageCapacity);

	[DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
	private static extern int RefiiHostClaimPubGames(int claimed);

	[DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
	private static extern int RefiiHostPostPubGameCommand(
		uint kind,
		[MarshalAs(UnmanagedType.LPUTF8Str)] string text,
		double n0, double n1, double n2, long i0, long i1);

	[DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
	private static extern uint RefiiHostTakePubGameEvents();

	[DllImport(Library)]
	private static extern uint RefiiHostGetItemDyeLayers(
		uint item, [Out] uint[] outWords, uint wordCapacity, out uint generation);
}
