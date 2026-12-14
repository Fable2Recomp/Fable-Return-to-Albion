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

	/// <summary>How many times the Golden Cock's use script stated a use (<c>Refii._golden_cock_used</c>); 0 until one.</summary>
	public static uint GetGoldenCockInteraction() => Stated(StatedValue.GoldenCockUses);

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

	[System.ThreadStatic]
	private static float[]? _playerVitalValues;

	/// <summary>
	/// Player <paramref name="player"/>'s (1 or 2) spendable experience per pool (General, Strength, Skill, Will)
	/// into <paramref name="pools"/>, as `Lua_Experience_Get` answers it in the pump's vitals sample
	/// (hero_vitals_sample.cpp); false when that player has no hero or no block yet.
	/// </summary>
	public static bool PlayerExperience(int player, System.Span<int> pools)
	{
		if (TryGetAbiVersion() is null || !IsGuestUp || pools.Length < 4)
		{
			return false;
		}

		float[] values = _playerVitalValues ??= new float[20];
		uint hero;
		try
		{
			hero = RefiiHostGetPlayerVitals(player, null, 0u, values, (uint)values.Length);
		}
		catch (EntryPointNotFoundException)
		{
			return false;
		}

		for (int pool = 0; pool < 4; ++pool)
		{
			pools[pool] = (int)values[12 + pool];
		}

		return hero != 0u;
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
		var tricks = new uint[32];
		int known;
		try
		{
			known = RefiiHostGetHeroDerived(
				words, (uint)words.Length, values, (uint)values.Length,
				title, (uint)title.Length, dog, (uint)dog.Length,
				tricks, (uint)tricks.Length);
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
			values[3], values[4],
			unchecked((int)words[1]),
			Utf8(title),
			attractiveness, values[17],
			words[2] != 0u,
			unchecked((int)words[5]), unchecked((int)words[6]),
			unchecked((int)words[3]), Utf8(dog), words[9],
			Trim(tricks, words[7]),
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
	private static extern uint RefiiHostTakeEstateIntent(byte[] outBuffer, uint capacity);

	[DllImport(Library)]
	private static extern int RefiiHostSetPartnership(int kind);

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
	private static extern uint RefiiHostGetPlayerVitals(
		int player, uint[]? outWords, uint wordCapacity, float[]? outValues, uint valueCapacity);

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
	private static extern uint RefiiHostGetPauseTokens([Out] float[] outFloats, uint capacity, out uint dogEntity);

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
		uint[] trickIds, uint trickCapacity);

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
	private static extern uint RefiiHostGetItemDyeState(
		uint item, [Out] uint[] outWords, uint wordCapacity);
}
