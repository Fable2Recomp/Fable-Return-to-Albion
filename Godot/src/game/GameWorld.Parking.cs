using Godot;
using Refii.Core;
using Refii.Host;

namespace Refii.Game;

public partial class GameWorld
{
	private readonly GameRegionPark _regionPark = new();
	private bool _mountedFromPark;

	/// <summary>
	/// Detaches and parks the standing Fable 3 region on a resident Sanctuary ↔ world transition
	/// instead of freeing its scene tree, terrain, streamed props, and baked lighting resources.
	/// </summary>
	private void ParkStandingRegion(string destination)
	{
		if (_region is null || !GodotObject.IsInstanceValid(_region))
		{
			TearDownRegion();
			return;
		}

		long started = System.Diagnostics.Stopwatch.GetTimestamp();
		string levelName = _standing;
		int slash = _standing.LastIndexOf('/');
		if (slash >= 0 && slash + 1 < _standing.Length)
		{
			levelName = _standing[(slash + 1)..];
		}

		Refii.Core.Engine_FreeCamera.DevFreeCamActive = false;
		GameDevTabLua.ReleaseWorldPause();
		Refii.Level.Engine_PropStreamer.StopAll();

		Refii.Level.Engine_StaticHiZCuller.ParkedEntries? hiZEntries =
			Refii.Level.Engine_StaticHiZCuller.ParkEntries();
		Refii.Entities.Engine_StaticWorldRegistry.RestoreAllForPark();
		Refii.Level.Engine_GpuIndirectFoliage.ParkedBatches? indirectFoliage =
			Refii.Level.Engine_GpuIndirectFoliage.ParkActiveBatches();

		(Refii.Lighting.StaticShadowMapContainer? Container, string ScenarioKey) shadowMaps =
			Refii.Lighting.Engine_LevelShadowMaps.DetachCurrentForPark();
		(Refii.Lighting.StaticAoContainer? Container, string ScenarioKey) ao =
			Refii.Lighting.Engine_LevelAmbientOcclusion.DetachCurrentForPark();

		object? runtimeLights = Refii.Lighting.Engine_LevelLights.ParkRuntimeLightIndex();
		object? lampHosts = Refii.Lighting.Engine_LevelLights.ParkHostRecords();
		Refii.Level.Engine_BuildingVolumes.Entry[] buildingVolumes = Refii.Level.Engine_BuildingVolumes.Snapshot();
		object? classicRoofs = Refii.Level.Engine_ClassicRoofs.SnapshotStatic();
		var mistVolumes = Refii.Level.Engine_ModernMist.SnapshotLevelVolumes();
		Refii.Lighting.LightProbeField? probes = Refii.Lighting.Engine_LevelBakedLighting.CurrentProbes;
		ImageTexture? objectAtlas = Refii.Lighting.Engine_LevelBakedLighting.BoundObjectAtlas;

		if (_entities is not null)
		{
			RemoveChild(_entities);
			_entities.QueueFree();
			_entities = null;
		}
		Refii.Entities.Engine_CorpsePolicy.SetActiveLevelGdb(null);
		HostBridge.ResetEntityWalkState();
		HostBridge.ClearEntityTextureLayers();
		Refii.Entities.Engine_EntitySkeleton.ClearTopologyCache();

		if (_fx is not null)
		{
			RemoveChild(_fx);
			_fx.QueueFree();
			_fx = null;
		}

		if (_reflections is not null)
		{
			RemoveChild(_reflections);
			_reflections.QueueFree();
			_reflections = null;
		}

		Node3D parkedNode = _region;
		bool meshCopiesForgotten = ReferenceEquals(_meshCopiesForgottenForRegion, parkedNode);
		RemoveChild(parkedNode);
		_region = null;
		_meshCopiesForgottenForRegion = null;

		var entry = new GameRegionPark.GameParkedRegion
		{
			Key = _standingKey,
			Scenario = _standingScenario,
			Standing = _standing,
			LevelName = levelName,
			Region = parkedNode,
			MeshCopiesForgotten = meshCopiesForgotten,
			SawNotReadyWhileLoaded = _sawNotReadyWhileLoaded,
			Probes = probes,
			ObjectAtlas = objectAtlas,
			ShadowMaps = shadowMaps,
			AmbientOcclusion = ao,
			IndirectFoliage = indirectFoliage,
			HiZEntries = hiZEntries,
			RuntimeLights = runtimeLights,
			LampHosts = lampHosts,
			BuildingVolumes = buildingVolumes,
			ClassicRoofs = classicRoofs,
			MistVolumes = mistVolumes,
		};

		_regionPark.Store(entry, out GameRegionPark.GameParkedRegion? evicted);
		if (evicted is not null)
		{
			DisposeParkedRegion(evicted);
		}

		Refii.Core.Engine_VisibilityOracle.Clear();
		Refii.Lighting.Engine_LightZones.Clear();
		Refii.Lighting.Engine_LevelBakedLighting.CurrentProbes = null;
		Refii.Level.Engine_ModernMist.SetLevelVolumesRaw(null);
		Refii.Level.Engine_BuildingVolumes.Clear();
		Refii.Level.Engine_ClassicRoofs.ClearStatic();
		Refii.Level.Engine_WeatherShelter.Reset();
		Refii.Models.Engine_ClassicLoad.End();
		Refii.Models.Engine_PipelineWarmup.End();

		EndHostAim(forwardResidualDelta: false);
		_cameraDirty = true;
		LastMouseLook = null;

		string previousStanding = _standing;
		_loaded = false;
		HasActiveWorld = false;
		ReadyForWarmupAndSettle = false;
		System.Threading.Interlocked.Exchange(ref _activeWorldFrames, 0);
		System.Threading.Interlocked.Exchange(ref _settleFrames, 0);
		_standing = string.Empty;
		_standingKey = 0u;
		_standingScenario = string.Empty;
		_buildingScenario = string.Empty;
		_sawNotReadyWhileLoaded = false;
		_waitingForGuest = false;
		_holdingForProps = false;
		_mountedFromPark = false;
		Refii.Lighting.Engine_GiRefresh.HoldForWorldLoad = false;

		_entityWaitFrames = 0;
		_build = null;
		_buildError = string.Empty;
		_announced = false;
		_scenarioReported = false;
		_entityReports = 0;
		_entityTicks = 0;

		GD.Print($"[game-world] parked {previousStanding} for swap to {destination} in " +
			$"{System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds:0} ms");
	}

	/// <summary>
	/// Remounts a previously parked region matching <paramref name="here"/> and
	/// <paramref name="targetScenario"/>, skipping worker scene rebuild, prop streaming, and shader warmup.
	/// </summary>
	private bool TryMountParkedRegion(HostBridge.CurrentLevel here, string targetScenario)
	{
		if (!_regionPark.TryTake(here.Key, targetScenario, out GameRegionPark.GameParkedRegion? parked) ||
			parked is null)
		{
			return false;
		}

		if (parked.Region is null || !GodotObject.IsInstanceValid(parked.Region))
		{
			DisposeParkedRegion(parked);
			return false;
		}

		long mountFrom = System.Diagnostics.Stopwatch.GetTimestamp();

		Refii.Lighting.Engine_LevelBakedLighting.CurrentProbes = parked.Probes;
		if (parked.ObjectAtlas is not null)
		{
			Refii.Lighting.Engine_LevelBakedLighting.BindObjectAtlas(parked.ObjectAtlas);
		}
		Refii.Lighting.Engine_LevelShadowMaps.RestoreParked(
			parked.ShadowMaps.Container, parked.ShadowMaps.ScenarioKey);
		Refii.Lighting.Engine_LevelAmbientOcclusion.RestoreParked(
			parked.AmbientOcclusion.Container, parked.AmbientOcclusion.ScenarioKey);
		Refii.Lighting.Engine_LevelLights.RestoreHostRecords(parked.LampHosts);
		Refii.Lighting.Engine_LevelLights.RestoreRuntimeLightIndex(parked.RuntimeLights);
		Refii.Level.Engine_BuildingVolumes.Restore(parked.BuildingVolumes);
		Refii.Level.Engine_ClassicRoofs.RestoreStatic(parked.ClassicRoofs);
		Refii.Level.Engine_ModernMist.SetLevelVolumesRaw(parked.MistVolumes);

		_loaded = true;
		_mountedFromPark = true;
		ReadyForWarmupAndSettle = false;
		System.Threading.Interlocked.Exchange(ref _activeWorldFrames, 0);
		System.Threading.Interlocked.Exchange(ref _settleFrames, 0);
		HasActiveWorld = true;
		_standing = $"{here.World}/{here.Level}";
		_standingKey = here.Key;
		_standingScenario = targetScenario;
		_hasMountedAnyRegion = true;
		_sawNotReadyWhileLoaded = false;
		_meshCopiesForgottenForRegion = parked.MeshCopiesForgotten ? parked.Region : null;
		_region = parked.Region;
		_holdingForProps = true;
		_propHoldFrames = 0;
		_readyFrames = 0;
		_heldSince = mountFrom;
		SetWorldBuildHeld(true);

		Dx12Skip3dMask skip3d = ResolveDx12Skip3d();
		ApplyDx12Skip3d(parked.Region, skip3d);
		AddChild(parked.Region);

		RebindSkyEnvironment(parked.Region);
		Refii.Level.Engine_StaticHiZCuller.RestoreParkedEntries(parked.HiZEntries);
		Refii.Level.Engine_GpuIndirectFoliage.RestoreParkedBatches(parked.IndirectFoliage);
		SetStreamBudget(parked.Region, HeldStreamMsPerFrame);

		if ((skip3d & (Dx12Skip3dMask.Water | Dx12Skip3dMask.Reflections)) == 0)
		{
			MountWaterReflections(parked.Region);
		}

		Refii.Entities.Engine_StaticWorldRegistry.MountRegion(here.Level, parked.Region);
		Refii.Level.Engine_LevelScene.TryGetLevelGdbView(parked.Region, out Refii.Gdb.GdbView? levelGdbView);
		Refii.Entities.Engine_CorpsePolicy.SetActiveLevelGdb(levelGdbView);

		if ((skip3d & Dx12Skip3dMask.Entities) == 0)
		{
			_entities = new GameEntities
			{
				Name = "GameEntities",
				ProcessPriority = 500,
			};
			AddChild(_entities);
		}

		if (!Refii.Core.Engine_RendererMode.ClassicActive && (skip3d & Dx12Skip3dMask.Fx) == 0)
		{
			_fx = new GameFx
			{
				Name = "GameFx",
				ProcessPriority = 510,
			};
			AddChild(_fx);
		}

		Refii.Renderer.Mobile.MobileStableLightCounts.Configure(Refii.Core.Engine_RefiiConfig.Read(out _));
		Refii.Renderer.Mobile.MobileStableLightCounts.Mount(this);

		GD.Print($"[game-world] restored parked region {_standing} ({_standingScenario}) in " +
			$"{System.Diagnostics.Stopwatch.GetElapsedTime(mountFrom).TotalMilliseconds:0} ms");
		return true;
	}

	private static void RebindSkyEnvironment(Node root)
	{
		if (root is Refii.Level.Engine_SkyEnvironmentNode sky)
		{
			sky.RebindActiveEnvironment();
			return;
		}

		int count = root.GetChildCount();
		for (int i = 0; i < count; i++)
		{
			if (root.GetChild(i) is Refii.Level.Engine_SkyEnvironmentNode childSky)
			{
				childSky.RebindActiveEnvironment();
				return;
			}
		}
	}

	private static void DisposeParkedRegion(GameRegionPark.GameParkedRegion parked)
	{
		Refii.Level.Engine_GpuIndirectFoliage.DiscardParkedBatches(parked.IndirectFoliage);
		Refii.Lighting.Engine_LevelShadowMaps.ReleaseParkedContainer(parked.ShadowMaps.Container);
		Refii.Lighting.Engine_LevelAmbientOcclusion.ReleaseParkedContainer(parked.AmbientOcclusion.Container);
		if (parked.Region is not null && GodotObject.IsInstanceValid(parked.Region))
		{
			parked.Region.QueueFree();
		}
	}
}
