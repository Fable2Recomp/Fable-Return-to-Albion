using System;
using System.Collections.Generic;
using System.Runtime;
using Refii.Core;

namespace Refii.Lighting;

/// <summary>
/// Baked lamp-shadow policy (<c>android_baked_shadows</c>) and hardware-constrained GPU bake pacing:
/// governs when levels consume baked static shadows and how low-memory or Mobile-renderer devices
/// chunk GPU raytracing work and compact allocations.
/// </summary>
public static class Engine_BakePolicy
{
	/// <summary>The refii.toml setting for on-device baking and use of baked lighting.</summary>
	public const string Key = "android_baked_shadows";

	/// <summary>When a Mobile-renderer device bakes lamp shadows.</summary>
	public enum Mode
	{
		/// <summary>No bake; baked files are ignored.</summary>
		Off,

		/// <summary>Each area's lamp shadows bake the first time it is entered.</summary>
		WhilePlaying,

		/// <summary>Play bakes every area first.</summary>
		BeforePlaying,
	}

	/// <summary><see cref="Mode.BeforePlaying"/>'s stored value. "true" and "false" keep compatibility with the earlier toggle.</summary>
	public const string BeforePlayingValue = "true";

	/// <summary><see cref="Mode.WhilePlaying"/>'s stored value.</summary>
	public const string WhilePlayingValue = "while_playing";

	/// <summary><see cref="Mode.Off"/>'s stored value.</summary>
	public const string OffValue = "false";

	/// <summary>Mobile devices at or below this physical RAM size leave on-device bakes off by default.</summary>
	public const long MobileBakeRamThresholdBytes = 8L << 30;

	private static readonly Lazy<string> _defaultValue = new(() =>
		DefaultForHardware(Engine_Platform.IsMobileOs, Engine_MemoryTier.ReadTotalMemoryBytes()));

	/// <summary>The bake choice for a new configuration or a settings reset.</summary>
	public static string DefaultValue => _defaultValue.Value;

	/// <summary>Resolves the default bake choice from the platform and detected physical memory.</summary>
	/// <param name="mobileOs">Whether the app is running on a mobile OS.</param>
	/// <param name="totalBytes">Detected physical memory, or zero if unavailable.</param>
	/// <returns>The stored value for the default bake choice.</returns>
	internal static string DefaultForHardware(bool mobileOs, long totalBytes) =>
		mobileOs && totalBytes <= MobileBakeRamThresholdBytes ? OffValue : WhilePlayingValue;

	/// <summary>The launcher's options, in the order it lists them.</summary>
	public const string Options = BeforePlayingValue + "|Before playing," + WhilePlayingValue + "|While playing," + OffValue + "|Off";

	/// <summary>Free storage a full sweep asks for: Fable 2's areas came to 1.7 GB at the default resolution.</summary>
	public const long StorageNeeded = 2_500_000_000;

	/// <summary>Texels a constrained ground-AO bake traces in one GPU submission.</summary>
	public const int ConstrainedAoStripTexels = 16384;

	/// <summary>Lamps a constrained shadow-atlas bake traces in one GPU submission.</summary>
	public const long ConstrainedShadowBatchLights = 2;

	/// <summary>Ground-AO texels a constrained bake traces per column piece.</summary>
	public const int ConstrainedAoTraceTexels = 4096;

	/// <summary>True on low-RAM hardware or when running the Mobile renderer, where bake memory and TDR budgets are tight.</summary>
	public static bool ConstrainedBake => Engine_MemoryTier.IsLowRam || Engine_Platform.IsMobileRenderer;

	/// <summary>The stored bake choice, or the hardware default when no choice has been saved.</summary>
	/// <param name="values">The runtime configuration's values.</param>
	public static Mode Chosen(IReadOnlyDictionary<string, string> values) =>
		Parse(values.TryGetValue(Key, out string? raw) ? raw : DefaultValue);

	/// <summary>A stored value's mode: "true" or "1" before playing, "while_playing" while playing, anything else off.</summary>
	/// <param name="raw">The value as refii.toml stores it, quoted or not.</param>
	public static Mode Parse(string? raw)
	{
		string text = (raw ?? string.Empty).Trim().Trim('"');
		if (text.Equals(BeforePlayingValue, StringComparison.OrdinalIgnoreCase) || text == "1") return Mode.BeforePlaying;
		if (text.Equals(WhilePlayingValue, StringComparison.OrdinalIgnoreCase)) return Mode.WhilePlaying;
		return Mode.Off;
	}

	/// <summary>The launcher's line under the choice: what the chosen one costs.</summary>
	/// <param name="mode">The choice.</param>
	public static string Note(Mode mode) => mode switch
	{
		Mode.BeforePlaying => "Play bakes every area before the game starts. It can take hours the first time and "
			+ "needs about 2.5 GB of space. You can cancel and carry on next time.",
		Mode.WhilePlaying => "Each area bakes its lamp shadows and ground AO the first time you enter it, with some "
			+ "load stutter.",
		_ => "No baked shadows from lamps and torches: no baking and no space used.",
	};

	/// <summary>Whether Play runs the sweep first.</summary>
	/// <param name="values">The runtime configuration's values.</param>
	public static bool BakesBeforePlaying(IReadOnlyDictionary<string, string> values) => Chosen(values) == Mode.BeforePlaying;

	/// <summary>Whether a level load ignores any baked file: on Mobile with the bake choice off, whatever is on disk.</summary>
	public static bool LevelsIgnoreBakes => Engine_Platform.IsMobileRenderer && Chosen(Engine_RefiiConfig.Read(out _)) == Mode.Off;

	/// <summary>Whether the sweep keeps only its latest bake for reuse rather than retaining prior atlases in heap.</summary>
	public static bool KeepsOneBake => ConstrainedBake;

	/// <summary>Between two areas of a sweep under constrained memory, gives back the area's cached triangles.</summary>
	public static void AfterArea()
	{
		if (!ConstrainedBake) return;
		Engine_LevelShadowMaps.ClearBakeTriangles();
		GC.Collect();
	}

	/// <summary>Whether a level's background bake during play includes ground AO.</summary>
	public static bool InGameBakesAo => true;

	/// <summary>
	/// Whether a level's shadow and ground-AO GPU bakes share one persistent local <see cref="Godot.RenderingDevice"/>
	/// and single uploaded BVH buffer pair across both passes.
	/// </summary>
	public static bool SharesLocalBakeDevice => !ConstrainedBake;

	/// <summary>Arms one-shot LOH compaction safely on runtimes (including Mono) where it may not be supported.</summary>
	internal static void TryArmLohCompactionOnce()
	{
		try
		{
			GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
		}
		catch (PlatformNotSupportedException) { }
	}

	/// <summary>On constrained devices after a background in-game bake, compacts and returns freed memory to the OS.</summary>
	public static void AfterInGameBake()
	{
		if (!ConstrainedBake) return;
		Stage("in-game bake done");
		TryArmLohCompactionOnce();
		GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
		Stage("memory returned");
	}

	/// <summary>Rows of the ground-AO map a bake traces in one GPU submission.</summary>
	/// <param name="width">The AO map's width in texels.</param>
	/// <param name="desktopRows">The rows an unconstrained device traces at once.</param>
	public static int AoStripRows(int width, int desktopRows) =>
		ConstrainedBake ? Math.Clamp(ConstrainedAoStripTexels / Math.Max(1, width), 1, desktopRows) : desktopRows;

	/// <summary>Columns of a ground-AO strip a bake traces in one GPU submission.</summary>
	/// <param name="width">The AO map's width in texels.</param>
	/// <param name="rows">The rows one trace covers (the strip and its halo).</param>
	public static int AoTraceColumns(int width, int rows) => ConstrainedBake ? ConstrainedAoTraceColumns(width, rows) : width;

	/// <summary>
	/// Traces one ground-AO strip in column pieces of <paramref name="columns"/>, each its own
	/// submission waited on before the next on the worker-owned local <see cref="Godot.RenderingDevice"/>,
	/// then filters the strip in one more. Reuses a single push-constant buffer across chunks.
	/// </summary>
	/// <returns>False once the device is lost.</returns>
	public static bool TraceAoInPieces(Godot.RenderingDevice rd, Godot.Rid tracePipeline, Godot.Rid traceSet, byte[] tracePush,
		int columns, int width, int traceGroupsY, Godot.Rid filterPipeline, Godot.Rid filterSet, byte[] filterPush,
		int filterGroupsX, int filterGroupsY)
	{
		byte[] push = new byte[tracePush.Length];
		Buffer.BlockCopy(tracePush, 0, push, 0, tracePush.Length);
		for (int offset = 0; offset < width; offset += columns)
		{
			if (Engine_RdHealth.IsDeviceLost) return false;
			int groupsX = (Math.Min(columns, width - offset) + 7) / 8;
			BitConverter.TryWriteBytes(push.AsSpan(60), offset);
			long list = rd.ComputeListBegin();
			rd.ComputeListBindComputePipeline(list, tracePipeline);
			rd.ComputeListBindUniformSet(list, traceSet, 0);
			rd.ComputeListSetPushConstant(list, push, (uint)push.Length);
			rd.ComputeListDispatch(list, (uint)groupsX, (uint)traceGroupsY, 1);
			rd.ComputeListEnd();
			rd.Submit();
			rd.Sync();
		}

		if (Engine_RdHealth.IsDeviceLost) return false;
		long filterList = rd.ComputeListBegin();
		rd.ComputeListBindComputePipeline(filterList, filterPipeline);
		rd.ComputeListBindUniformSet(filterList, filterSet, 0);
		rd.ComputeListSetPushConstant(filterList, filterPush, (uint)filterPush.Length);
		rd.ComputeListDispatch(filterList, (uint)filterGroupsX, (uint)filterGroupsY, 1);
		rd.ComputeListEnd();
		rd.Submit();
		return true;
	}

	/// <summary>A constrained bake's piece of an AO strip: whole 8-wide shader groups covering about
	/// <see cref="ConstrainedAoTraceTexels"/> texels, at least one group, never wider than needed for the map.</summary>
	/// <param name="width">The AO map's width in texels.</param>
	/// <param name="rows">The rows one trace covers (the strip and its halo).</param>
	public static int ConstrainedAoTraceColumns(int width, int rows) =>
		Math.Clamp(ConstrainedAoTraceTexels / Math.Max(1, rows) / 8 * 8, 8, Math.Max(8, width));

	/// <summary>Lamps a shadow-atlas bake traces in one GPU submission.</summary>
	/// <param name="desktopLights">The unconstrained batch.</param>
	public static long ShadowBatchLights(long desktopLights) =>
		ConstrainedBake ? Math.Min(desktopLights, ConstrainedShadowBatchLights) : desktopLights;

	/// <summary>On constrained devices, compacts freed bake arrays between heavy bake phases.</summary>
	public static void BetweenSteps()
	{
		if (!ConstrainedBake) return;
		TryArmLohCompactionOnce();
		GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
	}

	/// <summary>Logs a step of a bake with the memory it holds when running a constrained bake.</summary>
	/// <param name="step">What just happened.</param>
	/// <param name="count">A count for the step (triangles, lights), or -1.</param>
	public static void Stage(string step, long count = -1)
	{
		if (!ConstrainedBake || Engine_AppRoot.IsTestHost) return;
		GCMemoryInfo info = GC.GetGCMemoryInfo();
		long heap = info.HeapSizeBytes >> 20;
		long committed = info.TotalCommittedBytes >> 20;
		long working = Environment.WorkingSet >> 20;
		Godot.GD.Print($"[bake-memory] {step}{(count >= 0 ? $" ({count:N0})" : "")}: managed heap {heap} MB, committed {committed} MB, process {working} MB");
	}

	/// <summary>Whether Play has to run the sweep first. Only Fable 2, the title the bake was made for.</summary>
	/// <param name="wanted">The option's value.</param>
	/// <param name="title">The title about to start.</param>
	/// <param name="settled">The sweep already finished, stopped or failed since the launcher opened.</param>
	public static bool ShouldBake(bool wanted, Engine_Title title, bool settled) =>
		wanted && !settled && ReferenceEquals(title, Engine_Title.Fable2);

	/// <summary>The launcher's line for the sweep's progress.</summary>
	/// <param name="progress">The sweep's latest report.</param>
	public static string Line(Engine_LevelShadowPrebuild.Progress progress) =>
		progress.Total == 0 || progress.Built == 0 && progress.Done == progress.UpToDate
			? "Checking baked lamp shadows..."
			: $"Baking lamp shadows: {progress.Done:N0} of {progress.Total:N0} areas. "
			  + "This can take a long time. You can cancel from the File menu and carry on next time.";

	/// <summary>The launcher's line after a sweep that did not reach the game.</summary>
	/// <param name="progress">The sweep's result.</param>
	public static string Stopped(Engine_LevelShadowPrebuild.Progress progress) =>
		$"Baking stopped at {progress.Done:N0} of {progress.Total:N0} areas. "
		+ "Press Play to start without the rest, or reopen the launcher to carry on baking.";
}
