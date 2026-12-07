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
	public uint GetFrontEndState() => RefiiHostGetFrontEndState();
	public int GetSpellAssign(uint[] outWords) => RefiiHostGetSpellAssign(outWords);
	public uint GetMenuRow(uint index, byte[]? name, uint nameCapacity, byte[]? parent, uint parentCapacity,
		out uint id, out int eventType, out ulong generation, out int rating) =>
		RefiiHostGetMenuRow(index, name, nameCapacity, parent, parentCapacity, out id, out eventType, out generation, out rating);
	public int MenuPopulating() => RefiiHostMenuPopulating();
	public uint GetMenuRowLabel(uint index, byte[]? outLabel, uint labelCapacity) =>
		RefiiHostGetMenuRowLabel(index, outLabel, labelCapacity);
	public uint GetMenuRowItem(uint index, byte[] outIcon, uint iconCapacity, out int outEmphasis, uint[] outWords, uint wordCapacity) =>
		RefiiHostGetMenuRowItem(index, outIcon, iconCapacity, out outEmphasis, outWords, wordCapacity);
	public uint GetMapMarkers(uint[] outHashes, float[] outValues, uint cap) =>
		RefiiHostGetMapMarkers(outHashes, outValues, cap);
	public uint GetSaveState(out uint signedIn, out int count, out uint limit) =>
		RefiiHostGetSaveState(out signedIn, out count, out limit);
	public void SetHighlightedRow(uint screen, int eventType, int id, string name, string label) =>
		RefiiHostSetHighlightedRow(screen, eventType, id, name, label);
	public int GetRenderFence(out uint manager, out double submitted, out double deadline, out uint busy, uint[] outArms) =>
		RefiiHostGetRenderFence(out manager, out submitted, out deadline, out busy, outArms);
	public void GetSceneStreams(uint[] outWords) => RefiiHostGetSceneStreams(outWords);

	[DllImport(Library)]
	private static extern uint RefiiHostInstallWeaponAugmentHook();

	[DllImport(Library)]
	private static extern void RefiiHostGetInitMarkers(uint[] outWords);

	[DllImport(Library)]
	private static extern uint RefiiHostGetGameLoopPacer(
		uint[]? outWords, uint wordCapacity, double[]? outValues, uint valueCapacity);

	[DllImport(Library)]
	private static extern uint RefiiHostGetFrontEndState();

	[DllImport(Library)]
	private static extern int RefiiHostGetSpellAssign([Out] uint[] outWords);

	[DllImport(Library)]
	private static extern uint RefiiHostGetMenuRow(
		uint index, [Out] byte[]? name, uint nameCapacity, [Out] byte[]? parent,
		uint parentCapacity, out uint id, out int eventType, out ulong generation,
		out int rating);

	[DllImport(Library)]
	private static extern int RefiiHostMenuPopulating();

	[DllImport(Library)]
	private static extern uint RefiiHostGetMenuRowLabel(
		uint index, [Out] byte[]? outLabel, uint labelCapacity);

	[DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
	private static extern uint RefiiHostGetMenuRowItem(
		uint index, [Out] byte[] outIcon, uint iconCapacity, out int outEmphasis, [Out] uint[] outWords, uint wordCapacity);

	[DllImport(Library)]
	private static extern uint RefiiHostGetMapMarkers(uint[] outHashes, float[] outValues, uint cap);

	[DllImport(Library)]
	private static extern uint RefiiHostGetSaveState(
		out uint signedIn, out int count, out uint limit);

	[DllImport(Library)]
	private static extern void RefiiHostSetHighlightedRow(
		uint screen, int eventType, int id,
		[MarshalAs(UnmanagedType.LPUTF8Str)] string name, [MarshalAs(UnmanagedType.LPUTF8Str)] string label);

	[DllImport(Library)]
	private static extern int RefiiHostGetRenderFence(
		out uint manager, out double submitted, out double deadline, out uint busy,
		uint[] outArms);

	[DllImport(Library)]
	private static extern void RefiiHostGetSceneStreams(uint[] outWords);
}
