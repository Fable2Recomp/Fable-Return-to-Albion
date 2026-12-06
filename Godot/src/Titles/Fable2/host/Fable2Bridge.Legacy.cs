using System.Runtime.InteropServices;

namespace Refii.Titles.Fable2;

using Refii.Host;

internal sealed class Fable2LegacyBridgeImpl : HostBridge.IFable2LegacyBridge
{
	static Fable2LegacyBridgeImpl() => Refii.Core.Engine_NativeLibraries.Install();

	public static readonly Fable2LegacyBridgeImpl Instance = new();

	private const string Library = HostBridge.Library;

	public uint InstallWeaponAugmentHook() => RefiiHostInstallWeaponAugmentHook();
	public void GetInitMarkers(uint[] outWords) => RefiiHostGetInitMarkers(outWords);
	public uint GetGameLoopPacer(uint[]? outWords, uint wordCapacity, double[]? outValues, uint valueCapacity) =>
		RefiiHostGetGameLoopPacer(outWords, wordCapacity, outValues, valueCapacity);
	public int GetInGameScreen(uint[] outWords) => RefiiHostGetInGameScreen(outWords);
	public int FrontEndGuiIsUp() => RefiiHostFrontEndGuiIsUp();
	public uint GetFrontEndState() => RefiiHostGetFrontEndState();
	public uint GetExpressionMeter(float[] values, uint capacity) => RefiiHostGetExpressionMeter(values, capacity);
	public int GetSpellAssign(uint[] outWords) => RefiiHostGetSpellAssign(outWords);
	public int GetSpellWheel(uint player, uint[] outWords, uint capacity) =>
		RefiiHostGetSpellWheel(player, outWords, capacity);
	public uint GetMenuRow(uint index, byte[]? name, uint nameCapacity, byte[]? parent, uint parentCapacity,
		out uint id, out int eventType, out ulong generation, out int rating) =>
		RefiiHostGetMenuRow(index, name, nameCapacity, parent, parentCapacity, out id, out eventType, out generation, out rating);
	public uint GetInventoryScreenMode() => RefiiHostGetInventoryScreenMode();
	public int MenuPopulating() => RefiiHostMenuPopulating();
	public uint GetMenuRowLabel(uint index, byte[]? outLabel, uint labelCapacity) =>
		RefiiHostGetMenuRowLabel(index, outLabel, labelCapacity);
	public int PauseTabSelect(uint tab) => RefiiHostPauseTabSelect(tab);
	public uint GetMapMarkers(uint[] outHashes, float[] outValues, uint cap) =>
		RefiiHostGetMapMarkers(outHashes, outValues, cap);
	public uint GetMenuBox(out uint selected, out uint flags, out uint enabledMask) =>
		RefiiHostGetMenuBox(out selected, out flags, out enabledMask);
	public uint GetSaveState(out uint signedIn, out int count, out uint limit) =>
		RefiiHostGetSaveState(out signedIn, out count, out limit);
	public int GetFrontEnd(uint[] outWords) => RefiiHostGetFrontEnd(outWords);
	public int GetFrontEndInit(uint[] outWords) => RefiiHostGetFrontEndInit(outWords);
	public uint GetPresentations(uint[]? outWords, uint wordCapacity, byte[]? outNames, uint nameCapacity) =>
		RefiiHostGetPresentations(outWords, wordCapacity, outNames, nameCapacity);
	public void SetHighlightedRow(uint screen, int eventType, int id, string name, string label) =>
		RefiiHostSetHighlightedRow(screen, eventType, id, name, label);
	public uint FrontEndPresentation() => RefiiHostFrontEndPresentation();
	public int GetRenderFence(out uint manager, out double submitted, out double deadline, out uint busy, uint[] outArms) =>
		RefiiHostGetRenderFence(out manager, out submitted, out deadline, out busy, outArms);
	public void GetSceneStreams(uint[] outWords) => RefiiHostGetSceneStreams(outWords);
	public uint GetWorldMapRegion(
		out uint outIndex, byte[] name, uint nameCapacity, byte[] distance, uint distanceCapacity,
		byte[] travel, uint travelCapacity, byte[] counts, uint countsCapacity,
		byte[] merchants, uint merchantsCapacity, out int outStars,
		byte[] levelName, uint levelCapacity, out uint outLevelKey, byte[] scenario, uint scenarioCapacity) =>
		RefiiHostGetWorldMapRegion(
			out outIndex, name, nameCapacity, distance, distanceCapacity, travel, travelCapacity,
			counts, countsCapacity, merchants, merchantsCapacity, out outStars,
			levelName, levelCapacity, out outLevelKey, scenario, scenarioCapacity);

	[DllImport(Library)]
	private static extern uint RefiiHostInstallWeaponAugmentHook();

	[DllImport(Library)]
	private static extern void RefiiHostGetInitMarkers(uint[] outWords);

	[DllImport(Library)]
	private static extern uint RefiiHostGetGameLoopPacer(
		uint[]? outWords, uint wordCapacity, double[]? outValues, uint valueCapacity);

	[DllImport(Library)]
	private static extern int RefiiHostGetInGameScreen(uint[] outWords);

	[DllImport(Library)]
	private static extern int RefiiHostFrontEndGuiIsUp();

	[DllImport(Library)]
	private static extern uint RefiiHostGetFrontEndState();

	[DllImport(Library)]
	private static extern uint RefiiHostGetExpressionMeter([Out] float[] values, uint capacity);

	[DllImport(Library)]
	private static extern int RefiiHostGetSpellAssign([Out] uint[] outWords);

	[DllImport(Library)]
	private static extern int RefiiHostGetSpellWheel(uint player, [Out] uint[] outWords, uint capacity);

	[DllImport(Library)]
	private static extern uint RefiiHostGetMenuRow(
		uint index, [Out] byte[]? name, uint nameCapacity, [Out] byte[]? parent,
		uint parentCapacity, out uint id, out int eventType, out ulong generation,
		out int rating);

	[DllImport(Library)]
	private static extern uint RefiiHostGetInventoryScreenMode();

	[DllImport(Library)]
	private static extern int RefiiHostMenuPopulating();

	[DllImport(Library)]
	private static extern uint RefiiHostGetMenuRowLabel(
		uint index, [Out] byte[]? outLabel, uint labelCapacity);

	[DllImport(Library)]
	private static extern int RefiiHostPauseTabSelect(uint tab);

	[DllImport(Library)]
	private static extern uint RefiiHostGetMapMarkers(uint[] outHashes, float[] outValues, uint cap);

	[DllImport(Library)]
	private static extern uint RefiiHostGetMenuBox(
		out uint selected, out uint flags, out uint enabledMask);

	[DllImport(Library)]
	private static extern uint RefiiHostGetSaveState(
		out uint signedIn, out int count, out uint limit);

	[DllImport(Library)]
	private static extern int RefiiHostGetFrontEnd(uint[] outWords);

	[DllImport(Library)]
	private static extern int RefiiHostGetFrontEndInit(uint[] outWords);

	[DllImport(Library)]
	private static extern uint RefiiHostGetPresentations(
		uint[]? outWords, uint wordCapacity, byte[]? outNames, uint nameCapacity);

	[DllImport(Library)]
	private static extern void RefiiHostSetHighlightedRow(
		uint screen, int eventType, int id,
		[MarshalAs(UnmanagedType.LPUTF8Str)] string name, [MarshalAs(UnmanagedType.LPUTF8Str)] string label);

	[DllImport(Library)]
	private static extern uint RefiiHostFrontEndPresentation();

	[DllImport(Library)]
	private static extern int RefiiHostGetRenderFence(
		out uint manager, out double submitted, out double deadline, out uint busy,
		uint[] outArms);

	[DllImport(Library)]
	private static extern void RefiiHostGetSceneStreams(uint[] outWords);

	[DllImport(Library)]
	private static extern uint RefiiHostGetWorldMapRegion(
		out uint outIndex, byte[] name, uint nameCapacity, byte[] distance, uint distanceCapacity,
		byte[] travel, uint travelCapacity, byte[] counts, uint countsCapacity,
		byte[] merchants, uint merchantsCapacity, out int outStars,
		byte[] levelName, uint levelCapacity, out uint outLevelKey, byte[] scenario, uint scenarioCapacity);
}
