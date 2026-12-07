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
		uint GetFrontEndState();
		int GetSpellAssign(uint[] outWords);
		uint GetMenuRow(uint index, byte[]? name, uint nameCapacity, byte[]? parent, uint parentCapacity,
			out uint id, out int eventType, out ulong generation, out int rating);
		int MenuPopulating();
		uint GetMenuRowLabel(uint index, byte[]? outLabel, uint labelCapacity);
		uint GetMenuRowItem(uint index, byte[] outIcon, uint iconCapacity, out int outEmphasis, uint[] outWords, uint wordCapacity);
		uint GetMapMarkers(uint[] outHashes, float[] outValues, uint cap);
		uint GetSaveState(out uint signedIn, out int count, out uint limit);
		void SetHighlightedRow(uint screen, int eventType, int id, string name, string label);
		int GetRenderFence(out uint manager, out double submitted, out double deadline, out uint busy, uint[] outArms);
		void GetSceneStreams(uint[] outWords);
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
