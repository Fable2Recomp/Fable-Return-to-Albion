using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime;
using System.Threading;
using Godot;
using Refii.Assets;
using Refii.Bnk;
using Refii.Core;
using Refii.Level;
using Refii.Models;

namespace Refii.Lighting;

/// <summary>
/// Warmup-screen background prebuild pass for static octahedral shadow depth atlases (<c>.shadows</c>).
/// Inspects the self-contained binary header of each scenario's <c>.shadows</c> file to
/// avoid re-baking when resolution, lights per map, and CVar reach scales are unchanged.
/// </summary>
public static class Engine_LevelShadowPrebuild
{
	internal sealed class ShadowBakeManifest
	{
		public int Resolution { get; set; }
		public int LightsPerMap { get; set; }
		public float PlacedReachScale { get; set; }
		public float InteriorReachScale { get; set; }
		public int ShadowMapVersion { get; set; }
	}

	public readonly record struct Progress(int Done, int Total, int Built, int UpToDate, int Failed, string Current);

	private static readonly object AsyncBakeGate = new();
	private static int _asyncBakeGeneration;
	private static int _loadBakePendingGeneration;
	private static string _loadBakeStatus = string.Empty;
	private static LevelEntry? _activeScenarioLevel;
	private static string _activeScenarioGdbPath = string.Empty;

	/// <summary>
	/// True while an uncached during-load GPU shadow/AO bake launched for the active scenario is still
	/// running and should hold the loading screen (<c>GameWorld.ReleaseWhenPropsHaveStreamed</c>).
	/// </summary>
	public static bool IsLoadBakePending
	{
		get
		{
			int pendingGen = Volatile.Read(ref _loadBakePendingGeneration);
			return pendingGen != 0 &&
				pendingGen == Volatile.Read(ref _asyncBakeGeneration) &&
				!Refii.Core.Engine_RdHealth.IsDeviceLost;
		}
	}

	/// <summary>Human-readable phase description for diagnostic hold logs while <see cref="IsLoadBakePending"/> is true.</summary>
	public static string LoadBakeStatus => Volatile.Read(ref _loadBakeStatus);

	/// <summary>
	/// Runs the static shadow prebuild sweep across all discovered levels and scenarios.
	/// Blocking; must be called from a background worker thread.
	/// </summary>
	public static Progress Run(
		string gameDirectory,
		Action<Progress>? report = null,
		CancellationToken cancel = default,
		Lazy<BnkFileSystem>? mount = null)
	{
		if (string.IsNullOrEmpty(gameDirectory) || !Directory.Exists(gameDirectory))
		{
			return new Progress(0, 0, 0, 0, 0, "no game data");
		}

		if (Refii.Models.Engine_ClassicMaterial.Active)
		{
			return new Progress(0, 0, 0, 0, 0, "classic lighting active (shadow maps disabled)");
		}

		using BnkFileSystem? owned = mount is null ? BnkFileSystem.Mount(gameDirectory) : null;
		BnkFileSystem banks = mount?.Value ?? owned!;
		Func<string, byte[]?> read = path => banks.TryGetFile(path, out BnkFile file) ? file.ReadAllBytes() : null;

		List<LevelEntry> levels = Engine_LevelIndex.Discover(banks);
		if (levels.Count == 0)
		{
			return new Progress(0, 0, 0, 0, 0, "no levels discovered");
		}

		int resolution = Engine_LevelShadowMaps.ConfiguredAtlasResolution;
		int lightsPerMap = Engine_LevelShadowMaps.ConfiguredLightsPerMap;
		float placedReach = Engine_LevelLights.PlacedRange;
		float interiorReach = Engine_LevelLights.BuildingInteriorReachScale;
		bool bakeAo = Engine_LevelAmbientOcclusion.BakedAoEnabled;
		int aoRes = Engine_LevelAmbientOcclusion.TerrainAoResolution;
		bool bakeGi = Engine_LevelStaticLighting.Enabled;
		BakeQualityTier giTier = Engine_BakePackResolver.BakedLightingQuality;

		// Clean up any legacy manifest file if present
		try
		{
			string legacyManifest = Path.Combine(Engine_LevelShadowMaps.CacheShadowsDirectory, "shadow_bake_manifest.json");
			if (File.Exists(legacyManifest))
			{
				File.Delete(legacyManifest);
			}
		}
		catch (Exception)
		{
		}

		// Collect all valid level scenario work items
		var scenarios = new List<(LevelEntry Entry, string ScenarioName)>();
		foreach (LevelEntry level in levels)
		{
			IReadOnlyList<string> list = level.Scenarios;
			if (list.Count == 0)
			{
				scenarios.Add((level, level.Scenario.Length != 0 ? level.Scenario : "defaultscenario"));
				continue;
			}

			for (int s = 0; s < list.Count; s++)
			{
				scenarios.Add((level, list[s]));
			}
		}

		int total = scenarios.Count;
		int done = 0;
		int built = 0;
		int upToDate = 0;
		int failed = 0;

		report?.Invoke(new Progress(0, total, 0, 0, 0, "Checking static shadows, AO & GI..."));

		// Fast check: verify every scenario file exists and matches current settings directly in its header
		bool allExistAndValid = true;
		if (bakeAo)
		{
			try
			{
				if (!Directory.Exists(Engine_ModelSelfAo.CacheModelsAoDirectory) ||
				    Directory.GetFiles(Engine_ModelSelfAo.CacheModelsAoDirectory, "*.selfao").Length == 0)
				{
					allExistAndValid = false;
				}
			}
			catch (Exception)
			{
				allExistAndValid = false;
			}
		}

		if (allExistAndValid)
		{
			foreach ((LevelEntry level, string scenario) in scenarios)
			{
				var entry = CloneWithScenario(level, scenario);
				Engine_LevelGdb.TryRead(entry, read, out string gdbPath);
				if (!IsShadowSatisfied(entry, gdbPath, resolution, lightsPerMap, placedReach, interiorReach, out _) ||
				    !IsAoSatisfied(entry, gdbPath, bakeAo, out _) ||
				    !IsGiSatisfied(entry, gdbPath, bakeGi, giTier, out _))
				{
					allExistAndValid = false;
					break;
				}
			}
		}

		if (allExistAndValid)
		{
			upToDate = total;
			done = total;
			Progress fast = new(done, total, built, upToDate, failed, "All static shadows, AO & GI up to date");
			report?.Invoke(fast);
			return fast;
		}

		// Ensure cache directories exist
		try
		{
			Directory.CreateDirectory(Engine_LevelShadowMaps.CacheShadowsDirectory);
			if (bakeAo)
			{
				Directory.CreateDirectory(Engine_LevelAmbientOcclusion.CacheAoDirectory);
			}
			if (bakeGi)
			{
				Directory.CreateDirectory(Engine_LevelStaticLighting.CacheLightingDirectory);
			}
		}
		catch (Exception)
		{
		}

		var bakedShadowPathCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
		var bakedAoPathCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
		var bakedGiPathCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
		string lastLevelPath = string.Empty;

		try
		{
			for (int i = 0; i < scenarios.Count; i++)
			{
				if (cancel.IsCancellationRequested)
				{
					break;
				}

				(LevelEntry level, string scenario) = scenarios[i];
				var scenarioEntry = CloneWithScenario(level, scenario);

				if (!Engine_LevelManifest.TryResolve(
					scenarioEntry, read, out _, out _, out string scenarioUsed))
				{
					done++;
					failed++;
					continue;
				}

				if (scenarioEntry.Scenario.Length == 0)
				{
					scenarioEntry.Scenario = scenarioUsed;
				}

				Engine_LevelGdb.TryRead(scenarioEntry, read, out string gdbPath);
				string shadowSig = $"{scenarioEntry.HeightfieldPath}|{gdbPath}|{resolution}|{lightsPerMap}";
				string aoSig = $"{scenarioEntry.HeightfieldPath}|{gdbPath}|{aoRes}";
				string giSig = $"{scenarioEntry.HeightfieldPath}|{gdbPath}|{giTier}";

				bool shadowValid = IsShadowSatisfied(scenarioEntry, gdbPath, resolution, lightsPerMap, placedReach, interiorReach, out string diskPath);
				bool aoValid = IsAoSatisfied(scenarioEntry, gdbPath, bakeAo, out string aoDiskPath);
				bool giValid = IsGiSatisfied(scenarioEntry, gdbPath, bakeGi, giTier, out string giDiskPath);
				if (shadowValid && gdbPath.Length != 0 && File.Exists(diskPath))
				{
					bakedShadowPathCache[shadowSig] = diskPath;
				}

				if (aoValid && bakeAo && gdbPath.Length != 0 && File.Exists(aoDiskPath))
				{
					bakedAoPathCache[aoSig] = aoDiskPath;
				}

				if (giValid && bakeGi && gdbPath.Length != 0 && File.Exists(giDiskPath))
				{
					bakedGiPathCache[giSig] = giDiskPath;
				}

				if (shadowValid && aoValid && giValid)
				{
					done++;
					upToDate++;
					report?.Invoke(new Progress(done, total, built, upToDate, failed, scenarioEntry.Name));
					continue;
				}

				report?.Invoke(new Progress(done, total, built, upToDate, failed, $"Baking {scenarioEntry.Name} ({scenario})..."));

				if (!shadowValid && gdbPath.Length != 0 &&
				    bakedShadowPathCache.TryGetValue(shadowSig, out string? existingShadowPath) &&
				    !string.Equals(existingShadowPath, diskPath, StringComparison.OrdinalIgnoreCase) &&
				    File.Exists(existingShadowPath))
				{
					shadowValid = TryCopyCachedFile(existingShadowPath, diskPath);
				}

				if (!aoValid && gdbPath.Length != 0 &&
				    bakedAoPathCache.TryGetValue(aoSig, out string? existingAoPath) &&
				    !string.Equals(existingAoPath, aoDiskPath, StringComparison.OrdinalIgnoreCase) &&
				    File.Exists(existingAoPath))
				{
					aoValid = TryCopyCachedFile(existingAoPath, aoDiskPath);
				}

				if (!giValid && gdbPath.Length != 0 &&
				    bakedGiPathCache.TryGetValue(giSig, out string? existingGiPath) &&
				    !string.Equals(existingGiPath, giDiskPath, StringComparison.OrdinalIgnoreCase) &&
				    File.Exists(existingGiPath))
				{
					giValid = TryCopyCachedFile(existingGiPath, giDiskPath);
				}

				StaticShadowMapContainer? shadowContainer = null;
				StaticAoContainer? aoContainer = null;
				StaticLightingContainer? giContainer = null;
				string resolvedGdb = gdbPath;

				if (!shadowValid || !aoValid || !giValid)
				{
					if (Engine_LevelShadowMaps.TryBuildWorldGeometry(
						scenarioEntry,
						read,
						out Engine_LevelShadowMaps.BvhTree? worldBvh,
						out List<Engine_LevelProps.StaticShadowPropBlock> propBlocks,
						out HashSet<uint> lightHosts,
						out HashSet<string> fixtureModelPaths,
						out List<Engine_LevelShadowMaps.BakeLightSpec> bakeLights,
						out List<GhfHeights> terrainHeights,
						out resolvedGdb,
						out int _,
						out string _,
						out List<Engine_LevelLights.ResolvedLightInstance> resolvedLights) && worldBvh is not null)
					{
						int passesNeeded = (shadowValid ? 0 : 1) + (aoValid ? 0 : 1) + (giValid ? 0 : 1);
						using Engine_GpuBvhBaker.GpuBakeSession? gpuSession =
							passesNeeded > 1 ? Engine_GpuBvhBaker.TryCreateSession(worldBvh) : null;

						Engine_BakePolicy.BetweenSteps();
						if (!shadowValid)
						{
							shadowContainer = Engine_LevelShadowMaps.BakeFromBvh(
								worldBvh, bakeLights, resolution, lightsPerMap, placedReach, interiorReach,
								() => cancel.IsCancellationRequested, liveGameplayPaced: false, gpuSession);
						}

						Engine_BakePolicy.BetweenSteps();

						if (!aoValid)
						{
							GhfHeights? primaryTerrain = Engine_LevelAmbientOcclusion.SelectPrimaryTerrain(terrainHeights);
							aoContainer = Engine_LevelAmbientOcclusion.BakeFromBvh(
								worldBvh, propBlocks, lightHosts, fixtureModelPaths, primaryTerrain, read,
								() => cancel.IsCancellationRequested, liveGameplayPaced: false, gpuSession);
						}

						Engine_BakePolicy.BetweenSteps();

						if (!giValid)
						{
							bool hasSky = InferLevelHasSky(scenarioEntry, read);
							List<BakeGiLightSpec> giLights = Engine_LevelStaticLighting.CollectGiLights(
								resolvedLights,
								isFable3: Engine_Title.Active == Engine_Title.Fable3,
								modernModel: true);
							GhfHeights? primaryTerrain = Engine_LevelAmbientOcclusion.SelectPrimaryTerrain(terrainHeights);
							giContainer = Engine_LevelStaticLighting.BakeFromBvh(
								worldBvh, giLights, giTier, hasSky,
								() => cancel.IsCancellationRequested, liveGameplayPaced: false, gpuSession,
								primaryTerrain: primaryTerrain, shadowContainer: shadowContainer);
						}
					}
				}

				bool scenarioSucceeded = true;

				if (!shadowValid)
				{
					if (shadowContainer is not null)
					{
						try
						{
							Engine_LevelShadowMaps.WriteToFileAtomic(diskPath, shadowContainer);
							shadowContainer.Texels = Array.Empty<ushort>();
							if (resolvedGdb.Length != 0)
							{
								bakedShadowPathCache[$"{scenarioEntry.HeightfieldPath}|{resolvedGdb}|{resolution}|{lightsPerMap}"] = diskPath;
							}
						}
						catch (Exception ex)
						{
							GD.PrintErr($"[shadow-prebuild] failed to write {diskPath}: {ex.Message}");
							scenarioSucceeded = false;
						}
					}
					else
					{
						scenarioSucceeded = false;
					}
				}

				if (!aoValid)
				{
					if (aoContainer is not null)
					{
						try
						{
							Engine_LevelAmbientOcclusion.WriteToFileAtomic(aoDiskPath, aoContainer);
							aoContainer.PropAoBytes = Array.Empty<byte>();
							aoContainer.TerrainAoBytes = Array.Empty<byte>();
							if (resolvedGdb.Length != 0)
							{
								bakedAoPathCache[$"{scenarioEntry.HeightfieldPath}|{resolvedGdb}|{aoRes}"] = aoDiskPath;
							}
						}
						catch (Exception ex)
						{
							GD.PrintErr($"[ao-prebuild] failed to write {aoDiskPath}: {ex.Message}");
							scenarioSucceeded = false;
						}
					}
					else
					{
						scenarioSucceeded = false;
					}
				}

				if (!giValid)
				{
					if (giContainer is not null)
					{
						try
						{
							Engine_LevelStaticLighting.WriteToFileAtomic(giDiskPath, giContainer);
							giContainer.IndirectionRgba8 = Array.Empty<byte>();
							giContainer.IndoorRgb9E5 = Array.Empty<uint>();
							giContainer.NightRgb9E5 = Array.Empty<uint>();
							giContainer.SkyRgb9E5 = Array.Empty<uint>();
							giContainer.DirRgba8 = Array.Empty<byte>();
							giContainer.LightGridIndices = Array.Empty<ushort>();
							if (resolvedGdb.Length != 0)
							{
								bakedGiPathCache[$"{scenarioEntry.HeightfieldPath}|{resolvedGdb}|{giTier}"] = giDiskPath;
							}
						}
						catch (Exception ex)
						{
							GD.PrintErr($"[gi-prebuild] failed to write {giDiskPath}: {ex.Message}");
							scenarioSucceeded = false;
						}
					}
					else
					{
						scenarioSucceeded = false;
					}
				}

				if (scenarioSucceeded)
				{
					built++;
				}
				else
				{
					failed++;
				}

				Engine_BakePolicy.AfterArea();
				done++;
				report?.Invoke(new Progress(done, total, built, upToDate, failed, scenarioEntry.Name));
			}
		}
		finally
		{
			Engine_LevelShadowMaps.ClearBakeCaches();
			Engine_LevelAmbientOcclusion.ClearBakeCaches();
			Engine_ModelSelfAo.ClearMemoryCache();
			if (built > 0)
			{
				Engine_BakePolicy.TryArmLohCompactionOnce();
				GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
			}
		}

		Progress result = new(done, total, built, upToDate, failed, "Static shadows, AO & GI prebuild complete");
		report?.Invoke(result);
		return result;
	}

	/// <summary>
	/// Ensures all static lighting assets for <paramref name="gameDirectory"/> exist on disk and packages them
	/// into a native compressed <c>.rfbake</c> pack for distribution under <c>prebaked/</c>.
	/// </summary>
	public static Progress ExportBakePack(
		string gameDirectory,
		string outputRfbakePath,
		BakeQualityTier quality,
		Action<Progress>? report = null,
		CancellationToken cancel = default,
		Lazy<BnkFileSystem>? mount = null)
	{
		Progress sweep = Run(gameDirectory, report, cancel, mount);
		if (cancel.IsCancellationRequested)
		{
			return sweep;
		}

		var entries = new List<BakePackInput>();
		CollectBakeEntriesFromDirectory(BakeAssetKind.Shadows, Engine_LevelShadowMaps.CacheShadowsDirectory, "*.shadows", entries);
		CollectBakeEntriesFromDirectory(BakeAssetKind.AmbientOcclusion, Engine_LevelAmbientOcclusion.CacheAoDirectory, "*.ao", entries);
		CollectBakeEntriesFromDirectory(BakeAssetKind.StaticLighting, Engine_LevelStaticLighting.CacheLightingDirectory, "*.lgi", entries);
		CollectBakeEntriesFromDirectory(BakeAssetKind.ModelSelfAo, Engine_ModelSelfAo.CacheModelsAoDirectory, "*.selfao", entries);

		if (entries.Count > 0)
		{
			Engine_BakePackResolver.WriteBakePack(outputRfbakePath, entries, quality);
			Engine_BakePackResolver.ClearCache();
		}

		Progress packed = new(sweep.Done, sweep.Total, sweep.Built, sweep.UpToDate, sweep.Failed, $"Exported {entries.Count} prebaked assets");
		report?.Invoke(packed);
		return packed;
	}

	private static void CollectBakeEntriesFromDirectory(
		BakeAssetKind kind,
		string rootDir,
		string pattern,
		List<BakePackInput> entries)
	{
		if (string.IsNullOrEmpty(rootDir) || !Directory.Exists(rootDir))
		{
			return;
		}

		foreach (string file in Directory.EnumerateFiles(rootDir, pattern, SearchOption.AllDirectories))
		{
			string rel = Path.GetRelativePath(rootDir, file).Replace('\\', '/');
			byte[] payload = File.ReadAllBytes(file);
			entries.Add(new BakePackInput(kind, rel, payload));
		}
	}

	private static bool TryCopyCachedFile(string sourcePath, string destPath)
	{
		try
		{
			string? dir = Path.GetDirectoryName(destPath);
			if (!string.IsNullOrEmpty(dir))
			{
				Directory.CreateDirectory(dir);
			}

			File.Copy(sourcePath, destPath, overwrite: true);
			return true;
		}
		catch (Exception)
		{
			return false;
		}
	}

	private static bool IsShadowSatisfied(
		LevelEntry level,
		string gdbPath,
		int resolution,
		int lightsPerMap,
		float placedReach,
		float interiorReach,
		out string diskPath)
	{
		diskPath = Engine_LevelShadowMaps.GetShadowMapDiskPath(level, gdbPath);
		if (Engine_LevelShadowMaps.IsFileValid(diskPath, resolution, lightsPerMap, placedReach, interiorReach))
		{
			return true;
		}

		return Engine_BakePackResolver.PreferPrebakedPacks &&
		       Engine_BakePackResolver.HasPrebakedEntry(
			       BakeAssetKind.Shadows,
			       Engine_LevelShadowMaps.GetShadowMapRelativePath(level, gdbPath));
	}

	private static bool IsAoSatisfied(
		LevelEntry level,
		string gdbPath,
		bool bakeAo,
		out string aoDiskPath)
	{
		aoDiskPath = Engine_LevelAmbientOcclusion.GetScenarioAoDiskPath(level, gdbPath);
		if (!bakeAo || Engine_LevelAmbientOcclusion.IsFileValid(aoDiskPath))
		{
			return true;
		}

		return Engine_BakePackResolver.PreferPrebakedPacks &&
		       Engine_BakePackResolver.HasPrebakedEntry(
			       BakeAssetKind.AmbientOcclusion,
			       Engine_LevelAmbientOcclusion.GetScenarioAoRelativePath(level, gdbPath));
	}

	private static bool IsGiSatisfied(
		LevelEntry level,
		string gdbPath,
		bool bakeGi,
		BakeQualityTier giTier,
		out string giDiskPath)
	{
		giDiskPath = Engine_LevelStaticLighting.GetScenarioDiskPath(level, gdbPath);
		if (!bakeGi || Engine_LevelStaticLighting.IsFileValid(giDiskPath, giTier))
		{
			return true;
		}

		return Engine_BakePackResolver.PreferPrebakedPacks &&
		       Engine_BakePackResolver.HasPrebakedEntry(
			       BakeAssetKind.StaticLighting,
			       Engine_LevelStaticLighting.GetScenarioRelativePath(level, gdbPath));
	}

	private static bool InferLevelHasSky(LevelEntry level, Func<string, byte[]?> read)
	{
		try
		{
			List<byte[]> gdbs = Engine_SkyEnvironment.BuildGdbChain(level, read);
			if (gdbs.Count == 0 || !Engine_ThemeTimeline.TryExtractSkyBlended(gdbs, 0.5f, out SkyTheme sky))
			{
				return true;
			}

			SkyFrame skyFrame = Engine_SkyFrame.Evaluate(sky, 0.5f);
			if (!Engine_ThemeTimeline.TryExtractLightingBlended(gdbs, 0.5f, out LightingTheme lightingTheme))
			{
				float skySum = (skyFrame.SkyTop[0] + skyFrame.SkyTop[1] + skyFrame.SkyTop[2]) +
				               (skyFrame.SkyBottom[0] + skyFrame.SkyBottom[1] + skyFrame.SkyBottom[2]);
				return skySum > 1e-4f;
			}

			LightingFrame eval = Engine_LightingFrame.Evaluate(sky, lightingTheme, skyFrame);
			return eval.HasSky;
		}
		catch (Exception)
		{
			return true;
		}
	}

	/// <summary>
	/// Ensures that the current scenario's static shadow atlas (<c>.shadows</c>) and cropped ground contact AO (<c>.ao</c>)
	/// exist on disk and match the active quality preset settings, baking them on-demand on the GPU during level load when needed.
	/// </summary>
	public static void EnsureScenarioBuilt(LevelEntry level, string gdbPath, Func<string, byte[]?> read)
	{
		if (Refii.Core.Engine_AppRoot.IsTestHost ||
		    Refii.Models.Engine_ClassicMaterial.Active ||
		    Engine_BakePolicy.LevelsIgnoreBakes)
		{
			return;
		}

		int resolution = Engine_LevelShadowMaps.ConfiguredAtlasResolution;
		int lightsPerMap = Engine_LevelShadowMaps.ConfiguredLightsPerMap;
		float placedReach = Engine_LevelLights.PlacedRange;
		float interiorReach = Engine_LevelLights.BuildingInteriorReachScale;
		bool bakeAo = Engine_LevelAmbientOcclusion.BakedAoEnabled;
		bool bakeGi = Engine_LevelStaticLighting.Enabled;
		BakeQualityTier giTier = Engine_BakePackResolver.BakedLightingQuality;

		bool shadowValid = IsShadowSatisfied(level, gdbPath, resolution, lightsPerMap, placedReach, interiorReach, out string diskPath);
		bool aoValid = IsAoSatisfied(level, gdbPath, bakeAo, out string aoDiskPath);
		bool giValid = IsGiSatisfied(level, gdbPath, bakeGi, giTier, out string giDiskPath);
		if (shadowValid && aoValid && giValid)
		{
			return;
		}

		var sw = Stopwatch.StartNew();
		try
		{
			if (!Engine_LevelShadowMaps.TryBuildWorldGeometry(
				level,
				read,
				out Engine_LevelShadowMaps.BvhTree? worldBvh,
				out List<Engine_LevelProps.StaticShadowPropBlock> propBlocks,
				out HashSet<uint> lightHosts,
				out HashSet<string> fixtureModelPaths,
				out List<Engine_LevelShadowMaps.BakeLightSpec> bakeLights,
				out List<GhfHeights> terrainHeights,
				out string _,
				out int _,
				out string _,
				out List<Engine_LevelLights.ResolvedLightInstance> resolvedLights) || worldBvh is null)
			{
				return;
			}

			int passesNeeded = (shadowValid ? 0 : 1) + (aoValid ? 0 : 1) + (giValid ? 0 : 1);
			using Engine_GpuBvhBaker.GpuBakeSession? gpuSession =
				passesNeeded > 1 ? Engine_GpuBvhBaker.TryCreateSession(worldBvh) : null;

			StaticShadowMapContainer? giShadowContainer = null;
			if (!shadowValid)
			{
				StaticShadowMapContainer shadowContainer = Engine_LevelShadowMaps.BakeFromBvh(
					worldBvh, bakeLights, resolution, lightsPerMap, placedReach, interiorReach,
					isCancelled: null, liveGameplayPaced: false, gpuSession: gpuSession);
				if (!giValid)
				{
					giShadowContainer = shadowContainer;
				}
				try
				{
					Engine_LevelShadowMaps.WriteToFileAtomic(diskPath, shadowContainer);
					if (giShadowContainer is null)
					{
						shadowContainer.Texels = Array.Empty<ushort>();
					}
				}
				catch (Exception ex)
				{
					GD.PrintErr($"[shadow-bake] failed to write {diskPath}: {ex.Message}");
				}
			}

			GhfHeights? primaryTerrain = Engine_LevelAmbientOcclusion.SelectPrimaryTerrain(terrainHeights);
			if (!aoValid)
			{
				StaticAoContainer aoContainer = Engine_LevelAmbientOcclusion.BakeFromBvh(
					worldBvh, propBlocks, lightHosts, fixtureModelPaths, primaryTerrain, read,
					isCancelled: null, liveGameplayPaced: false, gpuSession: gpuSession);
				try
				{
					Engine_LevelAmbientOcclusion.WriteToFileAtomic(aoDiskPath, aoContainer);
					aoContainer.PropAoBytes = Array.Empty<byte>();
					aoContainer.TerrainAoBytes = Array.Empty<byte>();
				}
				catch (Exception ex)
				{
					GD.PrintErr($"[ao-bake] failed to write {aoDiskPath}: {ex.Message}");
				}
			}

			if (!giValid)
			{
				bool hasSky = InferLevelHasSky(level, read);
				List<BakeGiLightSpec> giLights = Engine_LevelStaticLighting.CollectGiLights(
					resolvedLights,
					isFable3: Engine_Title.Active == Engine_Title.Fable3,
					modernModel: true);
				StaticLightingContainer giContainer = Engine_LevelStaticLighting.BakeFromBvh(
					worldBvh, giLights, giTier, hasSky,
					isCancelled: null, liveGameplayPaced: false, gpuSession: gpuSession,
					primaryTerrain: primaryTerrain, shadowContainer: giShadowContainer);
				if (giShadowContainer is not null)
				{
					giShadowContainer.Texels = Array.Empty<ushort>();
				}
				try
				{
					Engine_LevelStaticLighting.WriteToFileAtomic(giDiskPath, giContainer);
					giContainer.IndirectionRgba8 = Array.Empty<byte>();
					giContainer.IndoorRgb9E5 = Array.Empty<uint>();
					giContainer.NightRgb9E5 = Array.Empty<uint>();
					giContainer.SkyRgb9E5 = Array.Empty<uint>();
					giContainer.DirRgba8 = Array.Empty<byte>();
					giContainer.LightGridIndices = Array.Empty<ushort>();
				}
				catch (Exception ex)
				{
					GD.PrintErr($"[gi-bake] failed to write {giDiskPath}: {ex.Message}");
				}
			}

			sw.Stop();
			GD.Print($"[lighting-bake] {level.Name} ({level.Scenario}): on-demand GPU bake completed in {sw.ElapsedMilliseconds} ms (shadows={!shadowValid}, ao={!aoValid}, gi={!giValid})");
		}
		catch (Exception ex)
		{
			GD.PrintErr($"[lighting-bake] {level.Name}: failed on-demand bake ({ex.Message})");
		}
		finally
		{
			Engine_LevelShadowMaps.ClearBakeCaches();
			Engine_LevelAmbientOcclusion.ClearBakeCaches();
		}
	}

	public static bool ShouldHoldLoadCoverForBake(
		bool loadCoverActive,
		bool shadowValid,
		bool hasFallbackShadow,
		bool bakeAo,
		bool aoValid,
		bool hasFallbackAo) =>
		ShouldHoldLoadCoverForBake(
			loadCoverActive, shadowValid, hasFallbackShadow,
			bakeAo, aoValid, hasFallbackAo,
			bakeGi: false, giValid: true, hasFallbackGi: true);

	public static bool ShouldHoldLoadCoverForBake(
		bool loadCoverActive,
		bool shadowValid,
		bool hasFallbackShadow,
		bool bakeAo,
		bool aoValid,
		bool hasFallbackAo,
		bool bakeGi,
		bool giValid,
		bool hasFallbackGi) =>
		loadCoverActive &&
		((!shadowValid && !hasFallbackShadow) ||
		 (bakeAo && !aoValid && !hasFallbackAo) ||
		 (bakeGi && !giValid && !hasFallbackGi));

	/// <summary>
	/// Records the active loaded scenario and launches a non-blocking background GPU bake when
	/// either the static shadow atlas (<c>.shadows</c>) or ground contact AO (<c>.ao</c>) is missing
	/// or out-of-date for the active quality preset. Runs immediately during the loading screen when
	/// <c>LoadCoverActive</c> is set and no valid fallback cache is bound.
	/// </summary>
	public static void EnsureScenarioBuiltAsync(
		LevelEntry level,
		string gdbPath,
		Engine_LevelProps.StaticLightingBakeSnapshot? prebuiltSnapshot = null)
	{
		LevelEntry snapshot = CloneWithScenario(level, level.Scenario);
		int generation = Interlocked.Increment(ref _asyncBakeGeneration);
		Volatile.Write(ref _loadBakePendingGeneration, 0);
		Volatile.Write(ref _loadBakeStatus, string.Empty);

		lock (AsyncBakeGate)
		{
			_activeScenarioLevel = snapshot;
			_activeScenarioGdbPath = gdbPath ?? string.Empty;
		}

		if (Refii.Core.Engine_AppRoot.IsTestHost ||
		    Refii.Models.Engine_ClassicMaterial.Active ||
		    Engine_BakePolicy.LevelsIgnoreBakes)
		{
			return;
		}

		int resolution = Engine_LevelShadowMaps.ConfiguredAtlasResolution;
		int lightsPerMap = Engine_LevelShadowMaps.ConfiguredLightsPerMap;
		float placedReach = Engine_LevelLights.PlacedRange;
		float interiorReach = Engine_LevelLights.BuildingInteriorReachScale;
		bool bakeAo = Engine_LevelAmbientOcclusion.BakedAoEnabled && Engine_BakePolicy.InGameBakesAo;
		bool bakeGi = Engine_LevelStaticLighting.Enabled;
		BakeQualityTier giTier = Engine_BakePackResolver.BakedLightingQuality;

		string safeGdbPath = gdbPath ?? string.Empty;
		bool shadowValid = IsShadowSatisfied(snapshot, safeGdbPath, resolution, lightsPerMap, placedReach, interiorReach, out string diskPath);
		bool aoValid = IsAoSatisfied(snapshot, safeGdbPath, bakeAo, out string aoDiskPath);
		bool giValid = IsGiSatisfied(snapshot, safeGdbPath, bakeGi, giTier, out string giDiskPath);
		if (shadowValid && aoValid && giValid)
		{
			return;
		}

		bool hasFallbackShadow = shadowValid || Engine_LevelShadowMaps.Current is not null;
		bool hasFallbackAo = aoValid || Engine_LevelAmbientOcclusion.Current is not null;
		bool hasFallbackGi = giValid || Engine_LevelStaticLighting.Current is not null;
		bool holdLoadCover = ShouldHoldLoadCoverForBake(
			Refii.Core.Engine_ServerSyncs.LoadCoverActive,
			shadowValid,
			hasFallbackShadow,
			bakeAo,
			aoValid,
			hasFallbackAo,
			bakeGi,
			giValid,
			hasFallbackGi);
		if (holdLoadCover)
		{
			Volatile.Write(ref _loadBakeStatus, "assembling BVH");
			Volatile.Write(ref _loadBakePendingGeneration, generation);
		}

		Engine_LevelProps.StaticLightingBakeSnapshot? capturedSnapshot = prebuiltSnapshot;
		var bakeThread = new Thread(() =>
		{
			bool IsCancelled() =>
				Volatile.Read(ref _asyncBakeGeneration) != generation ||
				Refii.Core.Engine_RdHealth.IsDeviceLost;

			void SetStatus(string phase)
			{
				if (Volatile.Read(ref _loadBakePendingGeneration) == generation)
				{
					Volatile.Write(ref _loadBakeStatus, phase);
				}
			}

			System.Threading.Tasks.Task? shadowDiskWriteTask = null;
			StaticShadowMapContainer? pendingShadowBind = null;
			IReadOnlyDictionary<ulong, BakedLightVolumetricMeta>? precomputedVolMeta = null;
			List<BakeGiLightSpec>? preCollectedGiLights = null;

			try
			{
				if (IsCancelled())
				{
					return;
				}

				Engine_GameAssets? assets = Engine_GameAssets.Instance;
				BnkFileSystem? banks = assets?.WaitForArchives();
				if (banks is null || assets is null || IsCancelled())
				{
					return;
				}

				Func<string, byte[]?> read = assets.ReadAllBytes;
				var sw = Stopwatch.StartNew();

				Engine_LevelShadowMaps.BvhTree? worldBvh;
				List<Engine_LevelProps.StaticShadowPropBlock> propBlocks;
				HashSet<uint> lightHosts;
				HashSet<string> fixtureModelPaths;
				List<Engine_LevelShadowMaps.BakeLightSpec> bakeLights;
				List<GhfHeights> terrainHeights;
				List<Engine_LevelLights.ResolvedLightInstance> resolvedLights;

				bool builtOk = capturedSnapshot is not null
					? Engine_LevelShadowMaps.TryBuildWorldGeometryFromSnapshot(
						snapshot,
						capturedSnapshot,
						read,
						IsCancelled,
						out worldBvh,
						out propBlocks,
						out lightHosts,
						out fixtureModelPaths,
						out bakeLights,
						out terrainHeights,
						out string _,
						out int _,
						out string _,
						out resolvedLights)
					: Engine_LevelShadowMaps.TryBuildWorldGeometry(
						snapshot,
						read,
						out worldBvh,
						out propBlocks,
						out lightHosts,
						out fixtureModelPaths,
						out bakeLights,
						out terrainHeights,
						out string _,
						out int _,
						out string _,
						out resolvedLights);
				capturedSnapshot = null;

				if (!builtOk || worldBvh is null || IsCancelled())
				{
					return;
				}

				int passesNeeded = (shadowValid ? 0 : 1) + (aoValid ? 0 : 1) + (giValid ? 0 : 1);
				using Engine_GpuBvhBaker.GpuBakeSession? gpuSession =
					passesNeeded > 1 ? Engine_GpuBvhBaker.TryCreateSession(worldBvh) : null;

				if (!shadowValid && !IsCancelled())
				{
					if (!Refii.Core.Engine_ServerSyncs.LoadCoverActive &&
					    Thread.CurrentThread.Priority != ThreadPriority.BelowNormal)
					{
						Thread.CurrentThread.Priority = ThreadPriority.BelowNormal;
					}

					SetStatus($"baking {bakeLights.Count} lamp shadows");
					StaticShadowMapContainer shadowContainer = Engine_LevelShadowMaps.BakeFromBvh(
						worldBvh,
						bakeLights,
						resolution,
						lightsPerMap,
						placedReach,
						interiorReach,
						IsCancelled,
						liveGameplayPaced: true,
						gpuSession);
					if (!IsCancelled())
					{
						if (!giValid)
						{
							preCollectedGiLights ??= Engine_LevelStaticLighting.CollectGiLights(
								resolvedLights,
								isFable3: Engine_Title.Active == Engine_Title.Fable3,
								modernModel: Engine_LightingFrame.ModernModel);
							precomputedVolMeta = Engine_LevelStaticLighting.BuildVolumetricMetaLookup(preCollectedGiLights, shadowContainer);
						}

						if (!aoValid)
						{
							// Overlap streaming .shadows to disk while Ground AO traces on the GPU.
							pendingShadowBind = shadowContainer;
							shadowDiskWriteTask = System.Threading.Tasks.Task.Run(() =>
							{
								try
								{
									Engine_LevelShadowMaps.WriteToFileAtomic(diskPath, shadowContainer);
								}
								catch (Exception ex)
								{
									GD.PrintErr($"[shadow-bake] failed to write {diskPath}: {ex.Message}");
								}
							});
						}
						else
						{
							try
							{
								Engine_LevelShadowMaps.WriteToFileAtomic(diskPath, shadowContainer);
							}
							catch (Exception ex)
							{
								GD.PrintErr($"[shadow-bake] failed to write {diskPath}: {ex.Message}");
							}

							SetStatus("binding lamp shadows");
							Engine_LevelShadowMaps.HotBindIfActive(snapshot, safeGdbPath, shadowContainer);
						}
					}
					else
					{
						shadowContainer.Texels = Array.Empty<ushort>();
					}
				}

				if (!aoValid && !IsCancelled())
				{
					if (!Refii.Core.Engine_ServerSyncs.LoadCoverActive &&
					    Thread.CurrentThread.Priority != ThreadPriority.BelowNormal)
					{
						Thread.CurrentThread.Priority = ThreadPriority.BelowNormal;
					}

					SetStatus("baking ground AO");
					Engine_BakePolicy.Stage("in-game ground AO start");
					GhfHeights? primaryTerrain = Engine_LevelAmbientOcclusion.SelectPrimaryTerrain(terrainHeights);
					StaticAoContainer aoContainer = Engine_LevelAmbientOcclusion.BakeFromBvh(
						worldBvh,
						propBlocks,
						lightHosts,
						fixtureModelPaths,
						primaryTerrain,
						read,
						IsCancelled,
						liveGameplayPaced: true,
						gpuSession);
					Engine_BakePolicy.Stage("in-game ground AO done");

					if (shadowDiskWriteTask is not null)
					{
						try { shadowDiskWriteTask.GetAwaiter().GetResult(); } catch { }
						shadowDiskWriteTask = null;
					}

					if (pendingShadowBind is not null)
					{
						if (!IsCancelled())
						{
							SetStatus("binding lamp shadows");
							Engine_LevelShadowMaps.HotBindIfActive(snapshot, safeGdbPath, pendingShadowBind);
						}
						else
						{
							pendingShadowBind.Texels = Array.Empty<ushort>();
						}

						pendingShadowBind = null;
					}

					if (!IsCancelled())
					{
						try
						{
							Engine_LevelAmbientOcclusion.WriteToFileAtomic(aoDiskPath, aoContainer);
						}
						catch (Exception ex)
						{
							GD.PrintErr($"[ao-bake] failed to write {aoDiskPath}: {ex.Message}");
						}

						SetStatus("binding ground AO");
						Engine_LevelAmbientOcclusion.HotBindIfActive(snapshot, safeGdbPath, aoContainer);
					}
					else
					{
						aoContainer.PropAoBytes = Array.Empty<byte>();
						aoContainer.TerrainAoBytes = Array.Empty<byte>();
					}
				}

				if (!giValid && !IsCancelled())
				{
					if (!Refii.Core.Engine_ServerSyncs.LoadCoverActive &&
					    Thread.CurrentThread.Priority != ThreadPriority.BelowNormal)
					{
						Thread.CurrentThread.Priority = ThreadPriority.BelowNormal;
					}

					SetStatus($"baking static GI ({giTier})");
					Engine_BakePolicy.Stage("in-game static GI start");
					bool hasSky = InferLevelHasSky(snapshot, read);
					List<BakeGiLightSpec> giLights = preCollectedGiLights ?? Engine_LevelStaticLighting.CollectGiLights(
						resolvedLights,
						isFable3: Engine_Title.Active == Engine_Title.Fable3,
						modernModel: Engine_LightingFrame.ModernModel);
					GhfHeights? primaryTerrain = Engine_LevelAmbientOcclusion.SelectPrimaryTerrain(terrainHeights);
					StaticLightingContainer giContainer = Engine_LevelStaticLighting.BakeFromBvh(
						worldBvh,
						giLights,
						giTier,
						hasSky,
						IsCancelled,
						liveGameplayPaced: true,
						gpuSession,
						primaryTerrain: primaryTerrain,
						shadowContainer: null,
						precomputedVolMeta: precomputedVolMeta);
					Engine_BakePolicy.Stage("in-game static GI done");

					if (!IsCancelled())
					{
						try
						{
							Engine_LevelStaticLighting.WriteToFileAtomic(giDiskPath, giContainer);
						}
						catch (Exception ex)
						{
							GD.PrintErr($"[gi-bake] failed to write {giDiskPath}: {ex.Message}");
						}

						SetStatus("binding static GI");
						Engine_LevelStaticLighting.HotBindIfActive(snapshot, safeGdbPath, giContainer);
					}
					else
					{
						giContainer.IndirectionRgba8 = Array.Empty<byte>();
						giContainer.IndoorRgb9E5 = Array.Empty<uint>();
						giContainer.NightRgb9E5 = Array.Empty<uint>();
						giContainer.SkyRgb9E5 = Array.Empty<uint>();
						giContainer.DirRgba8 = Array.Empty<byte>();
						giContainer.LightGridIndices = Array.Empty<ushort>();
					}
				}

				sw.Stop();
				if (!IsCancelled())
				{
					GD.Print($"[lighting-bake] {snapshot.Name} ({snapshot.Scenario}): background GPU bake completed in {sw.ElapsedMilliseconds} ms (shadows={!shadowValid}, ao={!aoValid}, gi={!giValid})");
				}
			}
			catch (Exception ex)
			{
				GD.PrintErr($"[lighting-bake] {snapshot.Name}: failed background GPU bake ({ex.Message})");
			}
			finally
			{
				if (shadowDiskWriteTask is not null)
				{
					try { shadowDiskWriteTask.GetAwaiter().GetResult(); } catch { }
				}

				if (pendingShadowBind is not null)
				{
					pendingShadowBind.Texels = Array.Empty<ushort>();
				}

				if (Volatile.Read(ref _asyncBakeGeneration) == generation)
				{
					Engine_LevelShadowMaps.ClearBakeCaches();
					Engine_LevelAmbientOcclusion.ClearBakeCaches();
				}

				if (Interlocked.CompareExchange(ref _loadBakePendingGeneration, 0, generation) == generation)
				{
					Volatile.Write(ref _loadBakeStatus, string.Empty);
				}

				Engine_BakePolicy.AfterInGameBake();
			}
		})
		{
			IsBackground = true,
			Name = "Refii.LightingBake",
			Priority = holdLoadCover ? ThreadPriority.Normal : ThreadPriority.BelowNormal,
		};
		bakeThread.Start();
	}

	/// <summary>
	/// Re-evaluates the active scenario's cached static shadows and ground AO when lighting quality
	/// CVars change at runtime, hot-loading from cache or scheduling a background GPU bake without stalling.
	/// </summary>
	public static void OnLightingConfigReloaded()
	{
		if (Refii.Core.Engine_AppRoot.IsTestHost)
		{
			return;
		}

		LevelEntry? level;
		string gdbPath;
		lock (AsyncBakeGate)
		{
			level = _activeScenarioLevel;
			gdbPath = _activeScenarioGdbPath;
		}

		if (level is null)
		{
			return;
		}

		bool shadowOk = Engine_LevelShadowMaps.LoadOrClear(level, gdbPath);
		bool aoOk = Engine_LevelAmbientOcclusion.LoadOrClear(level, gdbPath);
		bool giOk = Engine_LevelStaticLighting.LoadOrClear(level, gdbPath);
		if (!shadowOk || !aoOk || !giOk)
		{
			EnsureScenarioBuiltAsync(level, gdbPath);
		}
	}

	/// <summary>Cancels any in-flight background bake when leaving all levels.</summary>
	public static void ClearActiveScenario()
	{
		Interlocked.Increment(ref _asyncBakeGeneration);
		Volatile.Write(ref _loadBakePendingGeneration, 0);
		Volatile.Write(ref _loadBakeStatus, string.Empty);
		lock (AsyncBakeGate)
		{
			_activeScenarioLevel = null;
			_activeScenarioGdbPath = string.Empty;
		}
	}

	public static LevelEntry CloneWithScenario(LevelEntry source, string scenario) =>
		new()
		{
			World = source.World,
			LevelPath = source.LevelPath,
			Group = source.Group,
			Name = source.Name,
			Scenarios = source.Scenarios,
			Scenario = scenario,
			HeightfieldPath = source.HeightfieldPath,
			HeightfieldSize = source.HeightfieldSize,
			AdjacentEhfPaths = source.AdjacentEhfPaths,
			MainEhfPath = source.MainEhfPath,
			Variant = source.Variant,
		};
}
