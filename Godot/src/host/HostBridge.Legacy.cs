using System.Runtime.InteropServices;

namespace Refii.Host;

public static partial class HostBridge
{
	/// <summary>
	/// Fable 2-specific legacy native queries migrated out of the shared <see cref="HostBridge"/>
	/// ABI contract so shared code keeps no unstated Fable 3 stubs. Registered at startup by
	/// <c>Fable2Title</c>; null on titles without these legacy polls.
	/// </summary>
	public interface IFable2LegacyBridge
	{
		uint InstallWeaponAugmentHook();
		void GetInitMarkers(uint[] outWords);
		uint GetGameLoopPacer(uint[]? outWords, uint wordCapacity, double[]? outValues, uint valueCapacity);
		int GetInGameScreen(uint[] outWords);
		int FrontEndGuiIsUp();
		uint GetFrontEndState();
		uint GetExpressionMeter(float[] values, uint capacity);
		int GetSpellAssign(uint[] outWords);
		int GetSpellWheel(uint player, uint[] outWords, uint capacity);
		uint GetMenuRow(uint index, byte[]? name, uint nameCapacity, byte[]? parent, uint parentCapacity,
			out uint id, out int eventType, out ulong generation, out int rating);
		uint GetInventoryScreenMode();
		int MenuPopulating();
		uint GetMenuRowLabel(uint index, byte[]? outLabel, uint labelCapacity);
		int PauseTabSelect(uint tab);
		uint GetMapMarkers(uint[] outHashes, float[] outValues, uint cap);
		uint GetMenuBox(out uint selected, out uint flags, out uint enabledMask);
		uint GetSaveState(out uint signedIn, out int count, out uint limit);
		int GetFrontEnd(uint[] outWords);
		int GetFrontEndInit(uint[] outWords);
		uint GetPresentations(uint[]? outWords, uint wordCapacity, byte[]? outNames, uint nameCapacity);
		void SetHighlightedRow(uint screen, int eventType, int id, string name, string label);
		uint FrontEndPresentation();
		int GetRenderFence(out uint manager, out double submitted, out double deadline, out uint busy, uint[] outArms);
		void GetSceneStreams(uint[] outWords);
		uint GetWorldMapRegion(
			out uint outIndex, byte[] name, uint nameCapacity, byte[] distance, uint distanceCapacity,
			byte[] travel, uint travelCapacity, byte[] counts, uint countsCapacity,
			byte[] merchants, uint merchantsCapacity, out int outStars,
			byte[] levelName, uint levelCapacity, out uint outLevelKey, byte[] scenario, uint scenarioCapacity);
	}

	private static IFable2LegacyBridge? _titleLegacyBridge;
	private static IFable2LegacyBridge? _overrideLegacyBridge;
	private static bool _hasLegacyBridgeOverride;

	public static IFable2LegacyBridge? LegacyBridge
	{
		get
		{
			if (_hasLegacyBridgeOverride)
			{
				return _overrideLegacyBridge;
			}

			Refii.Core.Engine_TitleGame.EnsureInstalled();
			return _titleLegacyBridge;
		}
		set
		{
			_overrideLegacyBridge = value;
			_hasLegacyBridgeOverride = value is not null;
		}
	}

	internal static void SetTitleLegacyBridge(IFable2LegacyBridge? bridge) =>
		_titleLegacyBridge = bridge;
}
