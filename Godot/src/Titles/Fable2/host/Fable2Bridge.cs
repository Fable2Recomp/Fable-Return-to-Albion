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

	private static uint[]? _frontEndModelWords;

	private static uint[]? _queryCardWords;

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
	/// True while the abilities screen's spell-assignment blade is up — the guest's own mode
	/// byte at `screen14+620`, whose only writers are the enter/exit pair. False on the normal
	/// list AND when the screen object does not exist; the caller needs no distinction, both
	/// mean "drive the list, not the blade".
	/// </summary>
	public static bool AbilitiesAssignmentOpen() =>
		TryGetAbiVersion() is not null && RefiiHostGetAbilitiesMode() == 1;

	/// <summary>
	/// The front-end model, or null when the front-end GUI is not up — including once the game
	/// starts, where the guest republishes its GUI global as a base-only instance with no
	/// screens.
	/// </summary>
	public static FrontEndModel? GetFrontEndModel()
	{
		if (TryGetAbiVersion() is null)
		{
			return null;
		}

		_frontEndModelWords ??= new uint[11];
		if (RefiiHostGetFrontEndModel(_frontEndModelWords) == 0)
		{
			return null;
		}

		uint[] w = _frontEndModelWords;
		return new FrontEndModel(
			w[0] != 0, w[1], w[2], w[3], w[4] != 0, w[5] != 0, w[6], w[7], w[8] != 0, w[9],
			w[10]);
	}

	public static UiPreviewObject? GetUiPreviewObject()
	{
		if (TryGetAbiVersion() is null)
		{
			return null;
		}

		var values = new float[8];
		uint screen = RefiiHostGetUiPreviewObject(
			out uint hash, out uint entity, values, (uint)values.Length);
		if (screen == 0 || hash == 0)
		{
			return null;
		}

		return new UiPreviewObject(
			screen, hash, entity,
			new Vector3(values[0], values[1], values[2]),
			new Vector3(values[3], values[4], values[5]),
			values[6], (int)values[7]);
	}

	/// <summary>
	/// The clothing screen's (16) preview mannequin entity — spawned by the guest at screen open
	/// in the hero's clothes — or null when the screen is not up.
	/// </summary>
	public static uint? ClothingMannequin()
	{
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return null;
		}

		try
		{
			uint entity = RefiiHostGetClothingMannequin();
			return entity != 0u ? entity : null;
		}
		catch (System.EntryPointNotFoundException)
		{
			return null;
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

	/// <summary>
	/// The load fan's save FILE names in card order (ABI 218): the folder names under the
	/// content root the cards were enumerated from, so index N of <see cref="GetSaveCards"/> and of
	/// <see cref="LoadSave"/> is the save named here at N. Empty when the fan is not up.
	/// </summary>
	public static List<string> GetSaveCardNames()
	{
		var names = new List<string>();
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return names;
		}

		byte[] buffer = new byte[4096];
		uint count;
		try
		{
			count = RefiiHostGetSaveCardNames(buffer, (uint)buffer.Length);
		}
		catch (EntryPointNotFoundException)
		{
			return names;
		}

		int at = 0;
		for (uint i = 0; i < count && at < buffer.Length; i++)
		{
			int end = Array.IndexOf(buffer, (byte)0, at);
			if (end < 0)
			{
				break;
			}

			names.Add(System.Text.Encoding.UTF8.GetString(buffer, at, end - at));
			at = end + 1;
		}

		return names;
	}

	/// <summary>
	/// One options page as the GUEST holds it while the screen is open: the row its cursor is on
	/// (<see cref="Cursor"/>, -1 before the page has been shown) and each row widget's own state —
	/// a pickbox's index in <see cref="Indices"/>, a slider's 0..1 value in <see cref="Values"/>;
	/// the other kind's slot is noise, the caller knows which rows are which. Pages are in the
	/// screen's order: 0 Game, 1 Controls, 2 Video, 3 Audio. <see cref="Known"/> false when the
	/// screen or the page is not live. See `RefiiHostGetOptionsPage` for the guest's layout.
	/// </summary>
	public readonly record struct GuestOptionsPage(bool Known, int Cursor, int[] Indices, float[] Values)
	{
		public static readonly GuestOptionsPage None =
			new(false, -1, Array.Empty<int>(), Array.Empty<float>());
	}

	/// <summary>Reads one options page's cursor and row widgets. See <see cref="GuestOptionsPage"/>.</summary>
	public static GuestOptionsPage GetOptionsPage(int page)
	{
		if (page < 0 || TryGetAbiVersion() is null || !IsGuestUp)
		{
			return GuestOptionsPage.None;
		}

		try
		{
			const uint capacity = 8u;
			var indices = new int[capacity];
			var values = new float[capacity];
			uint rows = RefiiHostGetOptionsPage((uint)page, out int cursor, indices, values, capacity);
			if (rows == 0u)
			{
				return GuestOptionsPage.None;
			}

			int count = (int)Math.Min(rows, capacity);
			return new GuestOptionsPage(true, cursor, indices[..count], values[..count]);
		}
		catch (EntryPointNotFoundException)
		{
			return GuestOptionsPage.None;
		}
	}

	/// <summary>Reads the options screen's settings. See <see cref="GameOptions"/>.</summary>
	public static GameOptions GetOptions()
	{
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return default;
		}

		var words = new uint[6];
		try
		{
			if (RefiiHostGetOptions(words, (uint)words.Length, out float breadcrumb) == 0)
			{
				return default;
			}

			return new GameOptions(
				true, words[1] != 0u, words[2] != 0u, unchecked((int)words[3]),
				words[4] != 0u, words[5] != 0u, breadcrumb);
		}
		catch (EntryPointNotFoundException)
		{
			return default;
		}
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

	/// <summary>The other player the logbook is showing: their 124 counters and their name.</summary>
	public sealed record LogbookOrbView(int[] Stats, string Name);

	/// <summary>
	/// The player the logbook was opened on from an orb's View Stats, or null when it shows the
	/// hero — RefiiHostGetLogbookOrbView: the stats object the orb box handed the screen.
	/// </summary>
	public static LogbookOrbView? GetLogbookOrbView()
	{
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return null;
		}

		try
		{
			var stats = new int[124];
			var name = new byte[64];
			if (RefiiHostGetLogbookOrbView(stats, (uint)stats.Length, name, (uint)name.Length) == 0)
			{
				return null;
			}

			int end = System.Array.IndexOf(name, (byte)0);
			return new LogbookOrbView(stats, System.Text.Encoding.UTF8.GetString(name, 0, end < 0 ? name.Length : end));
		}
		catch (System.DllNotFoundException)
		{
			return null;
		}
		catch (System.EntryPointNotFoundException)
		{
			return null;
		}
	}

	/// <summary>The villager card's subject: its component-20 name key and rename byte, or
	/// unknown — see RefiiHostGetQueryCard.</summary>
	public static (bool Known, uint NameKey, bool RenameByte) GetQueryCard()
	{
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return default;
		}

		uint[] words = _queryCardWords ??= new uint[3];
		try
		{
			return RefiiHostGetQueryCard(words, (uint)words.Length) != 0u
				? (true, words[1], words[2] != 0u)
				: default;
		}
		catch (System.EntryPointNotFoundException)
		{
			return default;
		}
	}

	/// <summary>Reads the manager, or null when the guest is not up.</summary>
	[System.ThreadStatic]
	private static uint[]? _pubGameValues;

	[System.ThreadStatic]
	private static byte[]? _pubGameName, _pubGameVariation;

	[DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
	private static extern ulong RefiiHostGetNewGameState(out uint generation);

	[DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
	private static extern uint RefiiHostGetGoldenCockInteraction();

	[DllImport(Library)]
	private static extern uint RefiiHostGetUiPreviewObject(
		out uint modelHash, out uint entity, [Out] float[] values, uint valueCount);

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
	private static extern uint RefiiHostGetSaveCardNames(byte[] outText, uint capacity);

	[DllImport(Library)]
	private static extern uint RefiiHostGetCoopSession(uint[] outWords, uint capacity);

	[DllImport(Library)]
	private static extern uint RefiiHostGetHeroLooks(out uint face, out float fat, out float height, out float tan);

	[DllImport(Library)]
	private static extern uint RefiiHostGetHeroWeapons(out uint melee, out uint ranged);

	[DllImport(Library)]
	private static extern uint RefiiHostGetPendingWeapons(out uint melee, out uint ranged);

	[DllImport(Library)]
	private static extern uint RefiiHostGetCoopHeldUids(uint player, out ulong melee, out ulong ranged);

	[DllImport(Library)]
	private static extern uint RefiiHostGetCoopFigures([Out] uint[] outWords, uint capacity);

	[DllImport(Library)]
	private static extern uint RefiiHostGetCoopScreen([Out] uint[] outWords, uint capacity, [Out] byte[]? text, uint textCapacity);

	[DllImport(Library)]
	private static extern uint RefiiHostGetClothingMannequin();

	[DllImport(Library)]
	private static extern uint RefiiHostGetHeroStateApplied(uint player);

	[DllImport(Library)]
	private static extern uint RefiiHostGetTopBoxFront([Out] uint[] words, uint capacity);

	[DllImport(Library)]
	private static extern uint RefiiHostGetTargetedQuery([Out] uint[] words, uint capacity);

	[DllImport(Library)]
	private static extern uint RefiiHostGetPlayerTwoTargetedQuery([Out] uint[] words, uint capacity);

	[DllImport(Library)]
	private static extern uint RefiiHostGetPlayerTwoHud(ref uint target, [Out] byte[] text, uint capacity);

	[DllImport(Library)]
	private static extern uint RefiiHostGetDyeStates([Out] uint[] outWords, uint wordCapacity);

	[DllImport(Library)]
	private static extern uint RefiiHostGetFamily([Out] byte[]? outNames, uint stride, uint capacity);

	[DllImport(Library)]
	private static extern uint RefiiHostGetFamilyDetails(
		uint index, [Out] byte[] outFields, uint stride, uint count);

	[DllImport(Library)]
	private static extern void RefiiHostSetShopPrice(uint ticket, uint sell);

	[DllImport(Library)]
	private static extern uint RefiiHostGetShopPrice(out uint outTicket, out int outPrice, out uint outRecord);

	[DllImport(Library)]
	private static extern int RefiiHostGetLogbookOrbView(int[] stats, uint statsCapacity, byte[] name, uint nameCapacity);

	[DllImport(Library)]
	private static extern uint RefiiHostGetQuestLog(uint[] outWords, uint wordCapacity);

	[DllImport(Library)]
	private static extern uint RefiiHostGetQuestTrailOverride();

	[DllImport(Library)]
	private static extern uint RefiiHostGetFastTravelRegions([Out] uint[]? outWords, uint wordCapacity);

	[DllImport(Library)]
	private static extern uint RefiiHostGetSales(uint[] outWords, uint wordCapacity);

	[DllImport(Library)]
	private static extern uint RefiiHostPauseTabsAvailable();

	[DllImport(Library)]
	private static extern int RefiiHostGetAbilitiesMode();

	[DllImport(Library)]
	private static extern uint RefiiHostGetFrontEndModel(uint[] outWords);

	[DllImport(Library)]
	private static extern uint RefiiHostGetCompanionEntity();

	[DllImport(Library)]
	private static extern uint RefiiHostGetMinimapLive(uint[] outWords, uint capacity);

	[DllImport(Library)]
	private static extern void RefiiHostSetWorldMapRegion(uint index);

	[DllImport(Library)]
	private static extern uint RefiiHostGetQuestTasks(uint recordId, byte[] packed, uint capacity);

	[DllImport(Library)]
	private static extern uint RefiiHostGetFurniture(uint[] words, uint capacity);

	[DllImport(Library)]
	private static extern uint RefiiHostGetQueryCard(uint[] words, uint capacity);

	[DllImport(Library)]
	private static extern uint RefiiHostGetCoopState(uint[] words, uint capacity);

	[DllImport(Library)]
	private static extern uint RefiiHostGetShopFront(uint[] words, uint capacity, byte[] text, uint textCapacity);

	[DllImport(Library)]
	private static extern void RefiiHostSetQuestTravel(uint record);

	[DllImport(Library)]
	private static extern uint RefiiHostGetQuestTravel(
		out uint outRecord, byte[] distance, uint distanceCapacity, byte[] travel,
		uint travelCapacity, byte[] region, uint regionCapacity, byte[] prompt,
		uint promptCapacity, byte[] days, uint daysCapacity);

	[DllImport(Library)]
	private static extern uint RefiiHostGetRealEstate(
		uint[] words, uint wordCapacity, byte[] occupant, uint occupantCapacity);

	[DllImport(Library)]
	private static extern void RefiiHostRequestPropertyEstate(ulong uid);

	[DllImport(Library)]
	private static extern uint RefiiHostGetPropertyEstate(
		ulong uid, uint[] words, uint wordCapacity, byte[] occupant, uint occupantCapacity);

	[DllImport(Library)]
	private static extern int RefiiHostGetOptions(
		uint[] words, uint wordCapacity, out float outBreadcrumb);

	[DllImport(Library)]
	private static extern uint RefiiHostGetOptionsPage(
		uint page, out int outCursor, int[] indices, float[] values, uint capacity);

	[DllImport(Library)]
	private static extern int RefiiHostGetCrimeScreen(
		out int outFine, out uint outFlags, byte[] charge, uint chargeCapacity,
		byte[] service, uint serviceCapacity);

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

	[DllImport(Library)]
	private static extern uint RefiiHostGetItemAugments(uint recordId, uint[] outWords, uint wordCapacity);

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
	private static extern uint RefiiHostGetTopBoxBody(
		[Out] uint[] outWords, uint capacity, [Out] byte[] outText, uint textCapacity);

	[DllImport(Library)]
	private static extern uint RefiiHostGetItemDyeLayers(
		uint item, [Out] uint[] outWords, uint wordCapacity, out uint generation);

}
