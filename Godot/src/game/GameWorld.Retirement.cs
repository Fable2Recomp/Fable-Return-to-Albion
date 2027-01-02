using Godot;
using Refii.Host;

namespace Refii.Game;

/// <summary>
/// Unified region retirement pump: holds native preload while the outgoing region and its producers
/// retire across frames, then releases caches and runs bounded collection/finalizer passes before the
/// next build begins. Borrowed resources are never disposed here.
/// </summary>
public partial class GameWorld
{
	private const int EntityReportFrames = 30;
	private const int EntityReportLimit = 1;

	private bool _applicationPaused;

	/// <summary>Pauses retirement's active deadline when the application stops drawing in the background.</summary>
	/// <param name="what">Godot's application lifecycle notification.</param>
	public override void _Notification(int what)
	{
		if (what != NotificationApplicationPaused && what != NotificationApplicationResumed) return;
		_applicationPaused = what == NotificationApplicationPaused;
		if (_retirement?.SetApplicationPaused(_applicationPaused, Time.GetTicksMsec() / 1000.0) == RegionRetirementWork.Failed)
			GD.PrintErr("[region-retirement] " + _retirement.Status.Error + "; next build remains blocked; relaunch the app to recover");
	}

	/// <summary>
	/// When LOH compaction is disabled (e.g., `android_loh_compaction` off on low-end mobile), collects
	/// unreferenced decode buffers and trims shared caches without compacting LOH.
	/// </summary>
	/// <param name="before">Live managed bytes before the collection.</param>
	/// <returns>True when the collection ran here and the caller must not compact.</returns>
	private static bool CollectWithoutCompaction(long before)
	{
		if (CompactsLargeObjects())
		{
			return false;
		}

		Refii.Hero.Engine_HeroTextureMorph.TrimDecodedSources();
		Refii.Level.Engine_TerrainSplatMaterial.ClearSharedCache();
		System.GC.Collect(2, System.GCCollectionMode.Forced, blocking: true, compacting: false);
		System.GC.WaitForPendingFinalizers();
		long lohAfter = ReadLohLiveBytes(System.GC.GetGCMemoryInfo());
		if (lohAfter >= 0)
		{
			_lohBaselineBytes = lohAfter;
		}
		GD.Print($"[game-world] collected region-load buffers without LOH compaction: " +
			$"{before / 1048576.0:0} MB -> {System.GC.GetTotalMemory(false) / 1048576.0:0} MB live");
		if (Refii.Level.LevelReads.LastCompleted is { } reads)
			GD.Print($"[level-reads] release boundary; completed-build snapshot (not live bytes): {reads}");
		return true;
	}

	/// <summary>Whether `loh_compaction` requests LOH compaction; on when unset.</summary>
	private static bool CompactsLargeObjects()
	{
		try
		{
			return Refii.Core.Engine_RefiiConfig.Bool(
				Refii.Core.Engine_RefiiConfig.Read(out _), "loh_compaction", true);
		}
		catch (System.Exception)
		{
			return true;
		}
	}

	/// <summary>Last retirement observations; these are diagnostics, not proof of complete reclamation.</summary>
	/// <param name="Gate">Ordering, deadline and producer observation.</param>
	/// <param name="ManagedBeforeBytes">Managed live-byte estimate before reference retirement.</param>
	/// <param name="ManagedAfterBytes">Latest estimate after a pass or completion.</param>
	/// <param name="TextureBeforeBytes">Renderer-reported texture bytes before retirement.</param>
	/// <param name="TextureAfterBytes">Latest renderer-reported texture bytes.</param>
	/// <param name="BufferBeforeBytes">Renderer-reported buffer bytes before retirement.</param>
	/// <param name="BufferAfterBytes">Latest renderer-reported buffer bytes.</param>
	public readonly record struct RegionRetirementDiagnostics(GameRegionRetirement.Snapshot Gate,
		long ManagedBeforeBytes, long ManagedAfterBytes, long TextureBeforeBytes, long TextureAfterBytes,
		long BufferBeforeBytes, long BufferAfterBytes);

	/// <summary>The latest value-only gate observation, preserving a completed gate until the next transition.</summary>
	public RegionRetirementDiagnostics? RetirementStatus => _retirement is null ? null : new(
		_retirement.Status, _retirementManagedBefore, _retirementManagedAfter,
		_retirementTextureBefore, _retirementTextureAfter, _retirementBufferBefore, _retirementBufferAfter);

	private bool _buildWasHeld;
	private Node? _meshCopiesForgottenForRegion;

	/// <summary>Returns true when build-time CPU mesh copies for the current region still need releasing.</summary>
	public static bool ShouldForgetRegionMeshCopies(bool alreadyForgotten, bool timedOutHold) =>
		!alreadyForgotten && !timedOutHold;
	private GameRegionRetirement? _retirement;
	private System.Threading.Tasks.Task? _retiringBuild;
	private System.Threading.Tasks.Task? _retirementCollection;
	private long _retirementManagedBefore, _retirementManagedAfter;
	private long _retirementTextureBefore, _retirementTextureAfter;
	private long _retirementBufferBefore, _retirementBufferAfter;
	private Refii.Core.Engine_VideoMemory.Reading? _retirementVideoMemory;

	/// <summary>Whether a retirement still holds the next build back.</summary>
	private bool RetirementBlocksBuild => _retirement?.Status.NewBuildBlocked == true;

	/// <summary>
	/// Starts the retirement of the standing region, at the top of <see cref="TearDownRegion"/>:
	/// before the nodes go, so the before-counters are the region's, and before the in-flight build
	/// is forgotten, so the pump can wait for its worker.
	/// </summary>
	private void BeginRegionRetirement()
	{
		_retirement = new GameRegionRetirement(unchecked((uint)Engine.GetFramesDrawn()), Time.GetTicksMsec() / 1000.0, _applicationPaused);
		_retiringBuild = _build;
		ObserveRetirementMemory();
		_retirementManagedBefore = _retirementManagedAfter;
		_retirementTextureBefore = _retirementTextureAfter;
		_retirementBufferBefore = _retirementBufferAfter;
		_retirementVideoMemory = Refii.Core.Engine_VideoMemory.Read();
		SetWorldBuildHeld(true);
		GD.Print($"[region-retirement] started: managed {_retirementManagedBefore} B, textures {_retirementTextureBefore} B, " +
			$"buffers {_retirementBufferBefore} B; " +
			(_retirementVideoMemory is { } memory ? $"graphics memory {memory.Used} of {memory.Budget} B granted; " : string.Empty) +
			_standing);
	}

	/// <summary>
	/// The guest has left the game. A completed boundary can have kept the destination fence while
	/// assets were unavailable. Its later title edge must release it even with no mounted region.
	/// </summary>
	private void ReleaseRetiredFence()
	{
		if (_retirement is { } gate && !gate.Status.NewBuildBlocked)
			SetWorldBuildHeld(false);
	}

	/// <summary>Holds native preload while the old region and its producers retire, without blocking the Godot loop on finalizers.</summary>
	private bool PumpRegionRetirement()
	{
		if (_retirement is null || !_retirement.Status.NewBuildBlocked)
		{
			Refii.Core.Engine_MemoryTier.PumpLoad(WorldBuildHeld);
			// A hold that gave up can still have bakes reading this metadata on their workers, so it keeps the copies.
			if (_buildWasHeld && !WorldBuildHeld && _region is not null &&
				ShouldForgetRegionMeshCopies(ReferenceEquals(_meshCopiesForgottenForRegion, _region), _propHoldFrames >= PropHoldFrameLimit))
			{
				Refii.Core.Engine_MemoryHygiene.ForgetMeshCopies(_region);
				_meshCopiesForgottenForRegion = _region;
			}
			_buildWasHeld = WorldBuildHeld;
			return true;
		}
		ulong frame = unchecked((uint)Engine.GetFramesDrawn());
		int workers = Refii.Core.Engine_RegionWorkers.GlobalActive;
		if (_retiringBuild is { IsCompleted: false }) ++workers;
		else
		{
			_retiringBuild = null;
			if (_builtRegion is { } abandoned)
			{
				_builtRegion = null;
				abandoned.QueueFree();
				_retirement.RequireDeletionFrame(frame);
				GD.Print("[region-retirement] queued the abandoned worker's detached region for deletion");
			}
			_buildError = string.Empty;
		}
		bool finished = _retirementCollection is { IsCompleted: true };
		string error = string.Empty;
		if (finished)
		{
			try { _retirementCollection!.GetAwaiter().GetResult(); }
			catch (System.Exception exception) { error = $"collection failed: {exception.GetType().Name}: {exception.Message}"; }
			_retirementCollection = null;
			ObserveRetirementMemory();
			GD.Print($"[region-retirement] pass {_retirement.Status.FinalizerPasses + 1}: managed {_retirementManagedAfter} B, " +
				$"textures {_retirementTextureAfter} B, buffers {_retirementBufferAfter} B; renderer counters, not OS residency");
		}
		RegionRetirementWork work = _retirement.Advance(frame, Time.GetTicksMsec() / 1000.0, workers, finished, error);
		if (work is RegionRetirementWork.ClearAndCollect or RegionRetirementWork.Collect)
		{
			try
			{
				if (work == RegionRetirementWork.ClearAndCollect) Refii.Core.Engine_LevelCaches.ReleaseRegion(_retirementVideoMemory?.Free);
				// The last pass forces a real compaction while the loading cover is opaque and the
				// outgoing region's assets are released, avoiding multi-second mid-gameplay stalls.
				bool compact = _retirement.NextCollectionIsLast && CompactsLargeObjectsOnRetirement();
				// Waiting on the finalizer thread from _Process can block engine progress needed by
				// native destructors. A separate task permits rendered frames while it finishes.
				_retirementCollection = System.Threading.Tasks.Task.Run(() =>
				{
					if (compact)
					{
						Compact(System.GC.GetTotalMemory(false), forceBlocking: true);
						return;
					}
					System.GC.Collect();
					System.GC.WaitForPendingFinalizers();
				});
			}
			catch (System.Exception exception)
			{
				_retirementCollection = System.Threading.Tasks.Task.FromException(exception);
			}
		}
		else if (work == RegionRetirementWork.Complete)
		{
			ObserveRetirementMemory();
			GD.Print($"[region-retirement] completed in {_retirement.Status.ElapsedSeconds:0.00}s after {_retirement.Status.FinalizerPasses} pass(es): " +
				$"managed {_retirementManagedBefore}->{_retirementManagedAfter} B, textures {_retirementTextureBefore}->{_retirementTextureAfter} B, " +
				$"buffers {_retirementBufferBefore}->{_retirementBufferAfter} B; unreferenced retirement measured, allocation release not guaranteed");
			bool inGame = HostBridge.IsInGame;
			HostBridge.LevelChange? change = inGame ? HostBridge.GetLevelChange() : null;
			HostBridge.CurrentLevel? current = inGame ? HostBridge.GetCurrentLevel() : null;
			uint? currentKey = current is { } destination && destination.Level.Length != 0 ? destination.Key : null;
			uint? fullLoadState = change is { FullLoad: true } command ? command.State : null;
			string? currentScenario = inGame && currentKey is { } key && key == _torndownKey
				? ReadLiveScenario(allowStartFallback: false)
				: null;
			bool preserve = GameRegionRetirement.PreservePreloadHold(
				inGame, currentKey, _torndownKey, fullLoadState, currentScenario, _torndownScenario);
			SetWorldBuildHeld(preserve);
			GD.Print(preserve ? "[region-retirement] destination exists; preload hold transfers to its build" :
				"[region-retirement] released preload hold so the guest can advance to a destination or title");
			return true;
		}
		else if (work == RegionRetirementWork.Failed)
		{
			GD.PrintErr("[region-retirement] " + _retirement.Status.Error + "; next build remains blocked; relaunch the app to recover");
		}
		return false;
	}

	/// <summary>Captures main-thread scalar counters without retaining native resources or reading back pixels.</summary>
	private void ObserveRetirementMemory()
	{
		_retirementManagedAfter = System.GC.GetTotalMemory(false);
		_retirementTextureAfter = (long)Performance.GetMonitor(Performance.Monitor.RenderTextureMemUsed);
		_retirementBufferAfter = (long)Performance.GetMonitor(Performance.Monitor.RenderBufferMemUsed);
	}
}
