using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Godot;
using Refii.Core;
using Refii.Level;

namespace Refii.Lighting;

/// <summary>Light descriptor fed into GPU/CPU multi-bounce static GI baking.</summary>
public readonly record struct BakeGiLightSpec(
	ulong Key,
	Vector3 WorldOrigin,
	float MaxRange,
	Vector3 LinearColor,
	float EffectiveEnergy,
	bool IsSpot,
	Vector3 SpotForward,
	float SpotCosLimit,
	bool IsIndoor,
	Engine_LevelLights.LightBakeRole Role);

/// <summary>Bake-time per-light air visibility metadata derived from the octahedral shadow atlas or BVH.</summary>
public readonly record struct BakedLightVolumetricMeta(
	ulong LightKey,
	float OpenAirFraction,
	float EffectiveAirRadius);

/// <summary>BVH-pruned playable-bounds 3D spatial light-index grid covering all active baked lights.</summary>
public readonly record struct SpatialLightGrid(
	int CellsX,
	int CellsY,
	int CellsZ,
	Vector3 GridMin,
	Vector3 GridSize,
	ushort[] CellLightIndices,
	ulong[] LightKeys,
	bool HasSecondSlice);

/// <summary>
/// Deserialized sparse 3D Directional L1-SH brickmap static lighting container (<c>.lgi</c> v5) for one scenario.
/// Combines a cropped indirect-only GI brickmap (indoor/night/sky bounce) with a BVH-pruned 3D spatial
/// light-index grid and per-light volumetric air metadata.
/// </summary>
public sealed class StaticLightingContainer
{
	public required BakeQualityTier Quality { get; init; }
	public BakeHeaderFlags Flags { get; set; }
	public required int CellsX { get; init; }
	public required int CellsY { get; init; }
	public required int CellsZ { get; init; }
	public required int BrickCount { get; init; }
	public required int PoolSideBricks { get; init; }
	public required Vector3 BoundsMin { get; init; }
	public required Vector3 BoundsSize { get; init; }
	public bool HasSky { get; init; } = true;

	/// <summary>CellsX * CellsY * CellsZ RGBA8 indirection entries.</summary>
	public required byte[] IndirectionRgba8 { get; set; }

	/// <summary>BrickCount * 64 packed RGB9E5 words for indirect indoor/always-on lamp bounce.</summary>
	public required uint[] IndoorRgb9E5 { get; set; }

	/// <summary>BrickCount * 64 packed RGB9E5 words for indirect outdoor/night lamp bounce.</summary>
	public required uint[] NightRgb9E5 { get; set; }

	/// <summary>BrickCount * 64 packed RGB9E5 words for normalized indirect sky bounce.</summary>
	public required uint[] SkyRgb9E5 { get; set; }

	/// <summary>BrickCount * 64 packed RGBA8 dominant incoming light direction + strength.</summary>
	public required byte[] DirRgba8 { get; set; }

	/// <summary>Deterministic 64-bit light keys indexed by <see cref="LightGridIndices"/> (slot + 1).</summary>
	public ulong[] LightKeys { get; init; } = Array.Empty<ulong>();

	public int LightGridCellsX { get; init; }
	public int LightGridCellsY { get; init; }
	public int LightGridCellsZ { get; init; }
	public Vector3 LightGridMin { get; init; }
	public Vector3 LightGridSize { get; init; }
	public bool LightGridHasSecondSlice { get; init; }

	/// <summary>LightGridCellsX * LightGridCellsY * LightGridCellsZ * 8 packed indices (0 = empty, 1..N = slot + 1).</summary>
	public ushort[] LightGridIndices { get; set; } = Array.Empty<ushort>();

	/// <summary>Bake-time volumetric air-visibility metadata aligned with <see cref="LightKeys"/>.</summary>
	public BakedLightVolumetricMeta[] VolumetricMeta { get; init; } = Array.Empty<BakedLightVolumetricMeta>();

	private Dictionary<ulong, int>? _keyToSlot;

	public bool TryGetLightSlot(ulong key, out int slot)
	{
		if (key == 0UL || LightKeys.Length == 0)
		{
			slot = -1;
			return false;
		}

		Dictionary<ulong, int>? map = _keyToSlot;
		if (map is null)
		{
			map = new Dictionary<ulong, int>(LightKeys.Length);
			for (int i = 0; i < LightKeys.Length; i++)
			{
				if (LightKeys[i] != 0UL)
				{
					map[LightKeys[i]] = i;
				}
			}

			_keyToSlot = map;
		}

		return map.TryGetValue(key, out slot);
	}

	public bool TryGetVolumetricMeta(ulong key, out BakedLightVolumetricMeta meta)
	{
		if (TryGetLightSlot(key, out int slot) && (uint)slot < (uint)VolumetricMeta.Length)
		{
			meta = VolumetricMeta[slot];
			return true;
		}

		meta = default;
		return false;
	}

	public ImageTexture3D? RuntimeIndirectionTex { get; set; }
	public ImageTexture3D? RuntimeIndoorTex { get; set; }
	public ImageTexture3D? RuntimeNightTex { get; set; }
	public ImageTexture3D? RuntimeSkyTex { get; set; }
	public ImageTexture3D? RuntimeDirTex { get; set; }
	public ImageTexture3D? RuntimeLightGrid0Tex { get; set; }
	public ImageTexture3D? RuntimeLightGrid1Tex { get; set; }
}

/// <summary>
/// Full GPU-BVH hybrid baked lighting engine (<c>.lgi</c> sparse 3D Directional L1-SH brickmap):
/// replaces coarse voxel SDFGI with leak-free multi-bounce lamp &amp; sky GI while keeping dynamic sun/moon
/// and <see cref="Engine_LevelLights.LightBakeRole.StationaryHero"/> lights live for shadows and HDR speculars.
/// </summary>
public static class Engine_LevelStaticLighting
{
	public const uint Magic = 0x49474652u; // "RFGI" little-endian
	public const uint Version = 6u;
	public const int BrickDim = 4;
	public const int BrickVoxels = BrickDim * BrickDim * BrickDim;
	public const int MaxBakedLightsPerCell = 8;
	private const int HeaderBytes = 64;
	private const int V5ExtensionHeaderBytes = 44;

	public readonly record struct SparseBrickLayout(
		int CellsX,
		int CellsY,
		int CellsZ,
		Vector3 BoundsMin,
		Vector3 BoundsSize,
		float CellSize,
		int PoolSideBricks,
		byte[] IndirectionRgba8,
		Vector3[] ProbePositions,
		int BrickCount);

	private static readonly object ActiveScenarioGate = new();
	private static string _activeScenarioKey = string.Empty;
	private static string _loadedGiScenarioKey = string.Empty;
	private static BakeQualityTier _loadedGiQuality;
	private static bool _loadedGiFromPrebaked;
	private static bool _loadedGiUpToDate;
	private static Vector4 _lastDynamicWeights = new(1.0f, 1.0f, 1.0f, 0.0f);

	private static StringName? _paramIndirection;
	private static StringName? _paramIndoor;
	private static StringName? _paramNight;
	private static StringName? _paramSky;
	private static StringName? _paramDir;
	private static StringName? _paramBoundsMin;
	private static StringName? _paramBoundsInv;
	private static StringName? _paramGrid;
	private static StringName? _paramWeights;
	private static StringName? _paramSkyTint;
	private static StringName? _paramLightGrid0;
	private static StringName? _paramLightGrid1;
	private static StringName? _paramLightGridMin;
	private static StringName? _paramLightGridInv;
	private static StringName? _paramLightGridDims;

	private static StringName ParamIndirection => _paramIndirection ??= new StringName("fable_baked_gi_indirection");
	private static StringName ParamIndoor => _paramIndoor ??= new StringName("fable_baked_gi_indoor");
	private static StringName ParamNight => _paramNight ??= new StringName("fable_baked_gi_night");
	private static StringName ParamSky => _paramSky ??= new StringName("fable_baked_gi_sky");
	private static StringName ParamDir => _paramDir ??= new StringName("fable_baked_gi_dir");
	private static StringName ParamBoundsMin => _paramBoundsMin ??= new StringName("fable_baked_gi_bounds_min");
	private static StringName ParamBoundsInv => _paramBoundsInv ??= new StringName("fable_baked_gi_bounds_inv");
	private static StringName ParamGrid => _paramGrid ??= new StringName("fable_baked_gi_grid");
	private static StringName ParamWeights => _paramWeights ??= new StringName("fable_baked_gi_weights");
	private static StringName ParamSkyTint => _paramSkyTint ??= new StringName("fable_baked_gi_sky_tint");
	private static StringName ParamLightGrid0 => _paramLightGrid0 ??= new StringName("fable_baked_light_grid_0");
	private static StringName ParamLightGrid1 => _paramLightGrid1 ??= new StringName("fable_baked_light_grid_1");
	private static StringName ParamLightGridMin => _paramLightGridMin ??= new StringName("fable_baked_light_grid_min");
	private static StringName ParamLightGridInv => _paramLightGridInv ??= new StringName("fable_baked_light_grid_inv");
	private static StringName ParamLightGridDims => _paramLightGridDims ??= new StringName("fable_baked_light_grid_dims");

	private static ImageTexture3D? _fallback3dRgba8;
	private static ImageTexture3D? _fallback3dRgbe;
	private static ImageTexture3D? _fallback3dRgba16f;
	private static Vector4 _boundLightGridMin;
	private static Vector4 _boundLightGridDims;
	private static bool _lightGridActive;
	private static int _boundLightGridZoneMask = 3;

	private static StaticLightingContainer? _current;

	public static StaticLightingContainer? Current => _current;

	public static bool Enabled =>
		Engine_LightingFrame.ModernModel &&
		!Refii.Models.Engine_ClassicMaterial.Active;

	public static bool HasActiveVolume =>
		_current is not null && Enabled;

	public static bool HasActiveBakedLights =>
		_current is not null &&
		Enabled &&
		_current.LightKeys.Length > 0 &&
		_current.LightGridCellsX > 0;

	public static string CacheLightingDirectory =>
		Path.Combine(Engine_Title.Active.CacheDirectory, "lighting");

	public static string GetScenarioRelativePath(LevelEntry level, string gdbPath)
	{
		string shadowRel = Engine_LevelShadowMaps.GetShadowMapRelativePath(level, gdbPath);
		return Path.ChangeExtension(shadowRel, ".lgi");
	}

	public static string GetScenarioDiskPath(LevelEntry level, string gdbPath) =>
		Path.Combine(CacheLightingDirectory, GetScenarioRelativePath(level, gdbPath).Replace('/', Path.DirectorySeparatorChar));

	public static (float CellSize, int RayCount, int Bounces, int MaxCellsPerAxis, int MaxBricks) GetPresetSettings(BakeQualityTier tier) =>
		tier switch
		{
			BakeQualityTier.Low => (1.8f, 32, 1, 112, 8192),
			BakeQualityTier.High => (0.95f, 128, 2, 176, 24576),
			BakeQualityTier.Ultra => (0.75f, 256, 2, 192, 32768),
			_ => (1.25f, 64, 1, 144, 16384),
		};

	public static void ReloadConfig()
	{
		Engine_BakePackResolver.ReloadConfig();
		if (Refii.Core.Engine_AppRoot.IsTestHost)
		{
			return;
		}

		Engine_LevelLights.RefreshAllLightScales();
		Vector4 weights = _lastDynamicWeights with { W = HasActiveVolume ? 1.0f : 0.0f };
		_lastDynamicWeights = weights;
		if (OS.GetThreadCallerId() == OS.GetMainThreadId())
		{
			RenderingServer.GlobalShaderParameterSet(ParamWeights, weights);
		}
		else
		{
			Callable.From(() => RenderingServer.GlobalShaderParameterSet(ParamWeights, weights)).CallDeferred();
		}
	}

	public static List<BakeGiLightSpec> CollectGiLights(
		IReadOnlyList<Engine_LevelLights.ResolvedLightInstance> resolvedLights,
		bool isFable3,
		bool modernModel)
	{
		var result = new List<BakeGiLightSpec>(resolvedLights.Count);
		for (int i = 0; i < resolvedLights.Count; i++)
		{
			Engine_LevelLights.ResolvedLightInstance item = resolvedLights[i];
			if (item.Light.Range <= 0.05f || item.Light.Intensity <= 0.0f)
			{
				continue;
			}

			Vector3 localOrigin = item.Transform.Origin;
			Vector3 worldOrigin = new(-localOrigin.X, localOrigin.Y, localOrigin.Z);
			bool isIndoorLight = !item.Light.IgnoreZoning &&
				Refii.Level.Engine_BuildingVolumes.TryFindContaining(worldOrigin, out _, out _);

			bool includeInBake = item.Light.Active || (!isIndoorLight && !item.Light.IsFloatingAmbient);
			if (!includeInBake)
			{
				continue;
			}

			Engine_LevelLights.ComputeEffectiveLightValues(
				item.Light.Intensity,
				item.Light.Range,
				isIndoorLight,
				isFable3,
				modernModel,
				out float effectiveEnergy,
				out float authoredRange);
			if (effectiveEnergy <= 1e-4f || authoredRange <= 0.05f)
			{
				continue;
			}

			bool hasFlicker = Engine_LevelLights.IsProminentFlicker(
				item.Light.FlickerBrightnessRange,
				item.Light.FlickerRadiusRange,
				item.Light.FlickerRate);
			bool isSpot = item.Light.Type == Engine_LevelLights.LightTypeSpot;
			Engine_LevelLights.LightBakeRole role = Engine_LevelLights.ClassifyLightBakeRole(
				initialActive: true,
				hasFlicker,
				item.Light.CastShadows,
				isSpot,
				item.Light.IsFloatingAmbient,
				isDynamicTarget: false);
			if (role == Engine_LevelLights.LightBakeRole.FullyDynamic)
			{
				continue;
			}

			Vector3 localForward = -item.Transform.Basis.Z;
			Vector3 worldForward = new Vector3(-localForward.X, localForward.Y, localForward.Z).Normalized();
			float halfAngle = Mathf.Clamp(item.Light.HalfAngleRadians, 0.05f, MathF.PI * 0.49f);
			float spotCosLimit = MathF.Cos(MathF.Min(MathF.PI * 0.5f, halfAngle));

			bool isFlameFixture = Engine_LevelLights.IsAlwaysOnFlameFixture(item.EntityName);
			bool isAlwaysOnChannel = item.Light.Active && Engine_LevelLights.IsBakedAlwaysOnChannel(
				isIndoorLight,
				item.Light.IsSyntheticFlame,
				isFlameFixture,
				item.Light.Active);

			result.Add(new BakeGiLightSpec(
				item.LightKey,
				worldOrigin,
				authoredRange,
				item.Light.ColourLinear,
				effectiveEnergy,
				isSpot,
				worldForward,
				spotCosLimit,
				isAlwaysOnChannel,
				role));
		}

		return result;
	}

	/// <summary>
	/// Computes tight playable bake bounds matching playable terrain (<see cref="GhfHeights"/>) and
	/// active light spheres while excluding distant vista geometry. Pure.
	/// </summary>
	public static (Vector3 Min, Vector3 Max) ComputePlayableBakeBounds(
		Engine_LevelShadowMaps.BvhTree worldBvh,
		GhfHeights? primaryTerrain = null,
		IReadOnlyList<BakeGiLightSpec>? lights = null)
	{
		Vector3 infMin = new(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity);
		Vector3 infMax = new(float.NegativeInfinity, float.NegativeInfinity, float.NegativeInfinity);

		bool hasLights = lights is { Count: > 0 };
		Vector3 lightMin = infMin;
		Vector3 lightMax = infMax;
		if (hasLights)
		{
			for (int i = 0; i < lights!.Count; i++)
			{
				BakeGiLightSpec l = lights[i];
				Vector3 reach = new(l.MaxRange, l.MaxRange, l.MaxRange);
				lightMin = lightMin.Min(l.WorldOrigin - reach);
				lightMax = lightMax.Max(l.WorldOrigin + reach);
			}
		}

		bool hasTerrain = primaryTerrain is { Width: >= 2, Height: >= 2, Spacing: > 0.0f } validGhf &&
		                  validGhf.Values.Length >= validGhf.Width * validGhf.Height;
		Vector3 terrainMin = infMin;
		Vector3 terrainMax = infMax;
		if (hasTerrain)
		{
			GhfHeights ghf = primaryTerrain!;
			float spanX = (ghf.Width - 1) * ghf.Spacing;
			float spanZ = (ghf.Height - 1) * ghf.Spacing;
			float minH = float.PositiveInfinity;
			float maxH = float.NegativeInfinity;
			for (int i = 0; i < ghf.Values.Length; i++)
			{
				float h = ghf.Values[i];
				if (float.IsFinite(h))
				{
					if (h < minH) minH = h;
					if (h > maxH) maxH = h;
				}
			}

			if (!float.IsFinite(minH)) minH = 0.0f;
			if (!float.IsFinite(maxH)) maxH = 0.0f;

			// MirrorX convention: worldX = -localX.
			terrainMin = new Vector3(-(ghf.OriginX + spanX), minH - 4.0f, ghf.OriginZ);
			terrainMax = new Vector3(-ghf.OriginX, maxH + 36.0f, ghf.OriginZ + spanZ);

			// If a level heightfield includes >550 m of outer sea/hill vista while lights define
			// the playable settlement, crop the heightfield XZ to the lit zone + margin.
			if (hasLights && (spanX > 550.0f || spanZ > 550.0f))
			{
				Vector3 padLMin = lightMin - new Vector3(64.0f, 32.0f, 64.0f);
				Vector3 padLMax = lightMax + new Vector3(64.0f, 48.0f, 64.0f);
				terrainMin = new Vector3(MathF.Max(terrainMin.X, padLMin.X), terrainMin.Y, MathF.Max(terrainMin.Z, padLMin.Z));
				terrainMax = new Vector3(MathF.Min(terrainMax.X, padLMax.X), terrainMax.Y, MathF.Min(terrainMax.Z, padLMax.Z));
				if (terrainMax.X <= terrainMin.X || terrainMax.Z <= terrainMin.Z)
				{
					hasTerrain = false;
				}
			}
		}

		// Collect non-vista triangles anchored inside the playable region.
		Vector3 anchorMin = hasLights
			? (hasTerrain ? lightMin.Min(terrainMin) : lightMin) - new Vector3(48.0f, 24.0f, 48.0f)
			: (hasTerrain ? terrainMin - new Vector3(16.0f, 24.0f, 16.0f) : infMin);
		Vector3 anchorMax = hasLights
			? (hasTerrain ? lightMax.Max(terrainMax) : lightMax) + new Vector3(48.0f, 36.0f, 48.0f)
			: (hasTerrain ? terrainMax + new Vector3(16.0f, 36.0f, 16.0f) : infMax);

		bool hasGeom = false;
		Vector3 geomMin = infMin;
		Vector3 geomMax = infMax;
		ReadOnlySpan<Engine_LevelShadowMaps.BvhTriangle> tris = worldBvh.Triangles;
		for (int i = 0; i < tris.Length; i++)
		{
			ref readonly Engine_LevelShadowMaps.BvhTriangle tri = ref tris[i];
			if ((tri.Flags & Engine_LevelShadowMaps.BvhTriangle.FlagVista) != 0u)
			{
				continue;
			}

			Vector3 tMin = tri.Min;
			Vector3 tMax = tri.Max;
			if ((hasLights || hasTerrain) &&
			    (tMax.X < anchorMin.X || tMin.X > anchorMax.X ||
			     tMax.Z < anchorMin.Z || tMin.Z > anchorMax.Z))
			{
				continue;
			}

			geomMin = geomMin.Min(tMin);
			geomMax = geomMax.Max(tMax);
			hasGeom = true;
		}

		Vector3 rawMin = infMin;
		Vector3 rawMax = infMax;
		if (hasTerrain)
		{
			rawMin = rawMin.Min(terrainMin);
			rawMax = rawMax.Max(terrainMax);
		}
		if (hasLights)
		{
			rawMin = rawMin.Min(lightMin);
			rawMax = rawMax.Max(lightMax);
		}
		if (hasGeom)
		{
			rawMin = rawMin.Min(geomMin);
			rawMax = rawMax.Max(geomMax);
		}

		if (!float.IsFinite(rawMin.X) || !float.IsFinite(rawMax.X))
		{
			if (worldBvh.TriangleCount == 0)
			{
				return (Vector3.Zero, Vector3.One * 4.0f);
			}

			rawMin = worldBvh.HasPropBounds ? worldBvh.PropMin : worldBvh.RootMin;
			rawMax = worldBvh.HasPropBounds ? worldBvh.PropMax : worldBvh.RootMax;
			Vector3 center = (rawMin + rawMax) * 0.5f;
			Vector3 halfSpan = (rawMax - rawMin) * 0.5f;
			Vector3 cappedHalf = new(
				MathF.Min(halfSpan.X, 250.0f),
				MathF.Min(halfSpan.Y, 125.0f),
				MathF.Min(halfSpan.Z, 250.0f));
			rawMin = center - cappedHalf;
			rawMax = center + cappedHalf;
		}

		return (rawMin, rawMax);
	}

	/// <summary>
	/// Allocates a sparse 3D brickmap over grid cells within reach of playable world geometry so
	/// empty sky voids and distant vistas consume zero brick pool memory.
	/// </summary>
	public static SparseBrickLayout AllocateSparseBricks(
		Engine_LevelShadowMaps.BvhTree worldBvh,
		BakeQualityTier tier,
		IReadOnlyList<BakeGiLightSpec>? lights = null) =>
		AllocateSparseBricks(worldBvh, tier, lights, primaryTerrain: null);

	public static SparseBrickLayout AllocateSparseBricks(
		Engine_LevelShadowMaps.BvhTree worldBvh,
		BakeQualityTier tier,
		IReadOnlyList<BakeGiLightSpec>? lights,
		GhfHeights? primaryTerrain)
	{
		(float baseCell, _, _, int maxCellsPerAxis, int maxBricks) = GetPresetSettings(tier);
		(Vector3 rawMin, Vector3 rawMax) = ComputePlayableBakeBounds(worldBvh, primaryTerrain, lights);

		Vector3 bMin = rawMin - new Vector3(2.0f, 2.0f, 2.0f);
		Vector3 bMax = rawMax + new Vector3(2.0f, 4.0f, 2.0f);
		Vector3 extent = new(
			MathF.Max(bMax.X - bMin.X, baseCell),
			MathF.Max(bMax.Y - bMin.Y, baseCell),
			MathF.Max(bMax.Z - bMin.Z, baseCell));

		float maxAxis = MathF.Max(extent.X, MathF.Max(extent.Y, extent.Z));
		float cellSize = MathF.Max(baseCell, maxAxis / Math.Max(maxCellsPerAxis, 8));

		int cellsX = 1;
		int cellsY = 1;
		int cellsZ = 1;
		Vector3 gridSize = Vector3.One;
		bool[] occupied = Array.Empty<bool>();
		int activeBricks = 0;

		void RasterizeOccupancy(float size)
		{
			cellsX = Math.Clamp((int)MathF.Ceiling(extent.X / size), 1, maxCellsPerAxis);
			cellsY = Math.Clamp((int)MathF.Ceiling(extent.Y / size), 1, maxCellsPerAxis);
			cellsZ = Math.Clamp((int)MathF.Ceiling(extent.Z / size), 1, maxCellsPerAxis);
			gridSize = new Vector3(cellsX * size, cellsY * size, cellsZ * size);
			occupied = new bool[cellsX * cellsY * cellsZ];
			ReadOnlySpan<Engine_LevelShadowMaps.BvhTriangle> tris = worldBvh.Triangles;
			float pad = size * 0.25f;
			for (int i = 0; i < tris.Length; i++)
			{
				ref readonly Engine_LevelShadowMaps.BvhTriangle tri = ref tris[i];
				if ((tri.Flags & Engine_LevelShadowMaps.BvhTriangle.FlagVista) != 0u)
				{
					continue;
				}

				Vector3 tMin = tri.Min;
				Vector3 tMax = tri.Max;
				if (tMax.X + pad < bMin.X || tMin.X - pad > bMin.X + gridSize.X ||
				    tMax.Y + pad < bMin.Y || tMin.Y - pad > bMin.Y + gridSize.Y ||
				    tMax.Z + pad < bMin.Z || tMin.Z - pad > bMin.Z + gridSize.Z)
				{
					continue;
				}

				int x0 = Math.Clamp((int)MathF.Floor(((tMin.X - pad) - bMin.X) / size), 0, cellsX - 1);
				int x1 = Math.Clamp((int)MathF.Floor(((tMax.X + pad) - bMin.X) / size), 0, cellsX - 1);
				int y0 = Math.Clamp((int)MathF.Floor(((tMin.Y - pad) - bMin.Y) / size), 0, cellsY - 1);
				int y1 = Math.Clamp((int)MathF.Floor(((tMax.Y + pad) - bMin.Y) / size), 0, cellsY - 1);
				int z0 = Math.Clamp((int)MathF.Floor(((tMin.Z - pad) - bMin.Z) / size), 0, cellsZ - 1);
				int z1 = Math.Clamp((int)MathF.Floor(((tMax.Z + pad) - bMin.Z) / size), 0, cellsZ - 1);

				for (int cz = z0; cz <= z1; cz++)
				{
					int zOff = cz * cellsX * cellsY;
					for (int cy = y0; cy <= y1; cy++)
					{
						int yOff = zOff + (cy * cellsX);
						for (int cx = x0; cx <= x1; cx++)
						{
							occupied[yOff + cx] = true;
						}
					}
				}
			}

			if (lights is { Count: > 0 })
			{
				for (int i = 0; i < lights.Count; i++)
				{
					Vector3 o = lights[i].WorldOrigin;
					if (o.X + 2.0f < bMin.X || o.X - 2.0f > bMin.X + gridSize.X ||
					    o.Y + 2.0f < bMin.Y || o.Y - 2.0f > bMin.Y + gridSize.Y ||
					    o.Z + 2.0f < bMin.Z || o.Z - 2.0f > bMin.Z + gridSize.Z)
					{
						continue;
					}

					int x0 = Math.Clamp((int)MathF.Floor(((o.X - 2.0f) - bMin.X) / size), 0, cellsX - 1);
					int x1 = Math.Clamp((int)MathF.Floor(((o.X + 2.0f) - bMin.X) / size), 0, cellsX - 1);
					int y0 = Math.Clamp((int)MathF.Floor(((o.Y - 2.0f) - bMin.Y) / size), 0, cellsY - 1);
					int y1 = Math.Clamp((int)MathF.Floor(((o.Y + 2.0f) - bMin.Y) / size), 0, cellsY - 1);
					int z0 = Math.Clamp((int)MathF.Floor(((o.Z - 2.0f) - bMin.Z) / size), 0, cellsZ - 1);
					int z1 = Math.Clamp((int)MathF.Floor(((o.Z + 2.0f) - bMin.Z) / size), 0, cellsZ - 1);
					for (int cz = z0; cz <= z1; cz++)
					{
						int zOff = cz * cellsX * cellsY;
						for (int cy = y0; cy <= y1; cy++)
						{
							int yOff = zOff + (cy * cellsX);
							for (int cx = x0; cx <= x1; cx++)
							{
								occupied[yOff + cx] = true;
							}
						}
					}
				}
			}

			activeBricks = 0;
			for (int i = 0; i < occupied.Length; i++)
			{
				if (occupied[i])
				{
					activeBricks++;
				}
			}
		}

		RasterizeOccupancy(cellSize);
		if (activeBricks == 0)
		{
			occupied[0] = true;
			activeBricks = 1;
		}
		else
		{
			for (int iter = 0; iter < 5 && activeBricks > maxBricks; iter++)
			{
				float grow = MathF.Cbrt((float)activeBricks / maxBricks) * 1.08f;
				cellSize *= MathF.Max(grow, 1.05f);
				RasterizeOccupancy(cellSize);
			}

			if (activeBricks == 0)
			{
				occupied[0] = true;
				activeBricks = 1;
			}
		}

		byte[] indirection = new byte[occupied.Length * 4];
		var probePositions = new Vector3[activeBricks * BrickVoxels];
		uint nextBrick = 0u;
		float step = cellSize / (BrickDim - 1);

		for (int cz = 0; cz < cellsZ; cz++)
		{
			for (int cy = 0; cy < cellsY; cy++)
			{
				for (int cx = 0; cx < cellsX; cx++)
				{
					int cellIdx = ((cz * cellsY) + cy) * cellsX + cx;
					if (!occupied[cellIdx])
					{
						continue;
					}

					uint brickIdx = nextBrick++;
					int indOff = cellIdx * 4;
					indirection[indOff] = (byte)(brickIdx & 0xFFu);
					indirection[indOff + 1] = (byte)((brickIdx >> 8) & 0xFFu);
					indirection[indOff + 2] = (byte)((brickIdx >> 16) & 0xFFu);
					indirection[indOff + 3] = 255;

					Vector3 cellOrigin = bMin + new Vector3(cx * cellSize, cy * cellSize, cz * cellSize);
					int baseProbe = (int)brickIdx * BrickVoxels;
					for (int pz = 0; pz < BrickDim; pz++)
					{
						for (int py = 0; py < BrickDim; py++)
						{
							for (int px = 0; px < BrickDim; px++)
							{
								int local = ((pz * BrickDim) + py) * BrickDim + px;
								probePositions[baseProbe + local] = cellOrigin + new Vector3(px * step, py * step, pz * step);
							}
						}
					}
				}
			}
		}

		int poolSideBricks = Math.Max(1, (int)MathF.Ceiling(MathF.Cbrt(activeBricks)));
		return new SparseBrickLayout(
			cellsX, cellsY, cellsZ, bMin, gridSize, cellSize,
			poolSideBricks, indirection, probePositions, (int)nextBrick);
	}

	/// <summary>
	/// Builds a BVH-pruned 3D spatial light-index grid covering all active baked lights (<see cref="MaxBakedLightsPerCell"/>
	/// sorted slots per cell, 0-terminated). Pure.
	/// </summary>
	internal static bool IsHitInsideCell(
		Vector3 hitPos,
		Vector3 cellMin,
		Vector3 cellMax,
		float margin = 0.15f) =>
		hitPos.X >= cellMin.X - margin && hitPos.X <= cellMax.X + margin &&
		hitPos.Y >= cellMin.Y - margin && hitPos.Y <= cellMax.Y + margin &&
		hitPos.Z >= cellMin.Z - margin && hitPos.Z <= cellMax.Z + margin;

	public static SpatialLightGrid BuildSpatialLightGrid(
		Engine_LevelShadowMaps.BvhTree worldBvh,
		IReadOnlyList<BakeGiLightSpec> lights,
		BakeQualityTier tier)
	{
		if (lights.Count == 0)
		{
			return new SpatialLightGrid(0, 0, 0, Vector3.Zero, Vector3.One, Array.Empty<ushort>(), Array.Empty<ulong>(), false);
		}

		int lightCount = Math.Min(lights.Count, Engine_BakedLightTable.Capacity);
		var keys = new ulong[lightCount];
		Vector3 gridMin = new(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity);
		Vector3 gridMax = new(float.NegativeInfinity, float.NegativeInfinity, float.NegativeInfinity);

		for (int i = 0; i < lightCount; i++)
		{
			BakeGiLightSpec l = lights[i];
			keys[i] = l.Key;
			Vector3 r = new(l.MaxRange + 0.5f, l.MaxRange + 0.5f, l.MaxRange + 0.5f);
			gridMin = gridMin.Min(l.WorldOrigin - r);
			gridMax = gridMax.Max(l.WorldOrigin + r);
		}

		Vector3 span = (gridMax - gridMin).Max(Vector3.One);
		float targetCell = tier >= BakeQualityTier.High ? 3.0f : 3.5f;
		const int maxX = 128;
		const int maxY = 48;
		const int maxZ = 128;

		float cellX = MathF.Max(targetCell, span.X / maxX);
		float cellY = MathF.Max(targetCell, span.Y / maxY);
		float cellZ = MathF.Max(targetCell, span.Z / maxZ);
		float cellSize = MathF.Max(cellX, MathF.Max(cellY, cellZ));

		int cellsX = Math.Clamp((int)MathF.Ceiling(span.X / cellSize), 1, maxX);
		int cellsY = Math.Clamp((int)MathF.Ceiling(span.Y / cellSize), 1, maxY);
		int cellsZ = Math.Clamp((int)MathF.Ceiling(span.Z / cellSize), 1, maxZ);
		Vector3 gridSize = new(cellsX * cellSize, cellsY * cellSize, cellsZ * cellSize);

		int totalCells = cellsX * cellsY * cellsZ;
		var cellSlots = new ushort[totalCells * MaxBakedLightsPerCell];
		var cellScores = new float[totalCells * MaxBakedLightsPerCell];
		var cellCounts = new byte[totalCells];
		bool checkBvh = worldBvh.TriangleCount > 0;
		bool hasSecondSlice = false;

		Span<Vector3> sampleOffsets = stackalloc Vector3[9];
		sampleOffsets[0] = new Vector3(0.5f, 0.5f, 0.5f);
		sampleOffsets[1] = new Vector3(0.05f, 0.05f, 0.05f);
		sampleOffsets[2] = new Vector3(0.95f, 0.05f, 0.95f);
		sampleOffsets[3] = new Vector3(0.05f, 0.95f, 0.95f);
		sampleOffsets[4] = new Vector3(0.95f, 0.95f, 0.05f);
		sampleOffsets[5] = new Vector3(0.95f, 0.05f, 0.05f);
		sampleOffsets[6] = new Vector3(0.05f, 0.05f, 0.95f);
		sampleOffsets[7] = new Vector3(0.05f, 0.95f, 0.05f);
		sampleOffsets[8] = new Vector3(0.95f, 0.95f, 0.95f);

		for (int li = 0; li < lightCount; li++)
		{
			BakeGiLightSpec l = lights[li];
			float range = MathF.Max(l.MaxRange, 0.1f);
			float rangeSq = range * range;
			float peakRgb = MathF.Max(l.LinearColor.X, MathF.Max(l.LinearColor.Y, l.LinearColor.Z)) * MathF.Max(l.EffectiveEnergy, 0.0f);
			if (peakRgb <= 1e-5f)
			{
				continue;
			}

			int x0 = Math.Clamp((int)MathF.Floor(((l.WorldOrigin.X - range) - gridMin.X) / cellSize), 0, cellsX - 1);
			int x1 = Math.Clamp((int)MathF.Floor(((l.WorldOrigin.X + range) - gridMin.X) / cellSize), 0, cellsX - 1);
			int y0 = Math.Clamp((int)MathF.Floor(((l.WorldOrigin.Y - range) - gridMin.Y) / cellSize), 0, cellsY - 1);
			int y1 = Math.Clamp((int)MathF.Floor(((l.WorldOrigin.Y + range) - gridMin.Y) / cellSize), 0, cellsY - 1);
			int z0 = Math.Clamp((int)MathF.Floor(((l.WorldOrigin.Z - range) - gridMin.Z) / cellSize), 0, cellsZ - 1);
			int z1 = Math.Clamp((int)MathF.Floor(((l.WorldOrigin.Z + range) - gridMin.Z) / cellSize), 0, cellsZ - 1);

			int startNode = 0;
			if (checkBvh)
			{
				Vector3 reach = new(range, range, range);
				startNode = worldBvh.FindLocalSubtreeRoot(l.WorldOrigin - reach, l.WorldOrigin + reach, Engine_LevelShadowMaps.BvhTree.SubtreeHasShadowCaster);
			}

			for (int cz = z0; cz <= z1; cz++)
			{
				float cellMinZ = gridMin.Z + (cz * cellSize);
				float cellMaxZ = cellMinZ + cellSize;
				float dzBox = l.WorldOrigin.Z < cellMinZ ? cellMinZ - l.WorldOrigin.Z : (l.WorldOrigin.Z > cellMaxZ ? l.WorldOrigin.Z - cellMaxZ : 0.0f);
				int zOff = cz * cellsY * cellsX;
				for (int cy = y0; cy <= y1; cy++)
				{
					float cellMinY = gridMin.Y + (cy * cellSize);
					float cellMaxY = cellMinY + cellSize;
					float dyBox = l.WorldOrigin.Y < cellMinY ? cellMinY - l.WorldOrigin.Y : (l.WorldOrigin.Y > cellMaxY ? l.WorldOrigin.Y - cellMaxY : 0.0f);
					int yOff = zOff + (cy * cellsX);
					for (int cx = x0; cx <= x1; cx++)
					{
						float cellMinX = gridMin.X + (cx * cellSize);
						float cellMaxX = cellMinX + cellSize;
						float dxBox = l.WorldOrigin.X < cellMinX ? cellMinX - l.WorldOrigin.X : (l.WorldOrigin.X > cellMaxX ? l.WorldOrigin.X - cellMaxX : 0.0f);
						float minDistSq = (dxBox * dxBox) + (dyBox * dyBox) + (dzBox * dzBox);
						if (minDistSq >= rangeSq)
						{
							continue;
						}

						if (checkBvh && startNode >= 0)
						{
							bool anyUnoccluded = false;
							var cellMin = new Vector3(cellMinX, cellMinY, cellMinZ);
							var cellMax = new Vector3(cellMaxX, cellMaxY, cellMaxZ);
							for (int s = 0; s < sampleOffsets.Length; s++)
							{
								Vector3 samplePt = new(
									cellMinX + (sampleOffsets[s].X * cellSize),
									cellMinY + (sampleOffsets[s].Y * cellSize),
									cellMinZ + (sampleOffsets[s].Z * cellSize));
								Vector3 delta = samplePt - l.WorldOrigin;
								float segLen = delta.Length();
								if (segLen <= 0.30f)
								{
									anyUnoccluded = true;
									break;
								}

								Vector3 dir = delta / segLen;
								float tLimit = segLen - 0.15f;
								if (tLimit <= 0.15f ||
									!worldBvh.TraceClosestHit(
									    l.WorldOrigin,
									    dir,
									    0.15f,
									    tLimit,
									    out float hitDist,
									    out _,
									    Engine_LevelShadowMaps.BvhTriangle.FlagShadowCaster,
									    Engine_LevelShadowMaps.BvhTriangle.FlagShadowCaster,
									    startNode,
									    Engine_LevelShadowMaps.BvhTree.SubtreeHasShadowCaster) ||
									IsHitInsideCell(l.WorldOrigin + (dir * hitDist), cellMin, cellMax))
								{
									anyUnoccluded = true;
									break;
								}
							}

							if (!anyUnoccluded)
							{
								continue;
							}
						}

						float minDist = MathF.Sqrt(minDistSq);
						float u = minDist / range;
						float u2 = u * u;
						float win = MathF.Max(1.0f - (u2 * u2), 0.0f);
						float score = peakRgb * (win * win) / MathF.Max(minDist, 0.25f);

						int cellIdx = yOff + cx;
						int count = cellCounts[cellIdx];
						int baseOff = cellIdx * MaxBakedLightsPerCell;
						ushort encodedSlot = (ushort)(li + 1);

						if (count < MaxBakedLightsPerCell)
						{
							int insertAt = count;
							while (insertAt > 0 && cellScores[baseOff + insertAt - 1] < score)
							{
								cellScores[baseOff + insertAt] = cellScores[baseOff + insertAt - 1];
								cellSlots[baseOff + insertAt] = cellSlots[baseOff + insertAt - 1];
								insertAt--;
							}

							cellScores[baseOff + insertAt] = score;
							cellSlots[baseOff + insertAt] = encodedSlot;
							count++;
							cellCounts[cellIdx] = (byte)count;
							if (count > 4)
							{
								hasSecondSlice = true;
							}
						}
						else if (score > cellScores[baseOff + MaxBakedLightsPerCell - 1])
						{
							int insertAt = MaxBakedLightsPerCell - 1;
							while (insertAt > 0 && cellScores[baseOff + insertAt - 1] < score)
							{
								cellScores[baseOff + insertAt] = cellScores[baseOff + insertAt - 1];
								cellSlots[baseOff + insertAt] = cellSlots[baseOff + insertAt - 1];
								insertAt--;
							}

							cellScores[baseOff + insertAt] = score;
							cellSlots[baseOff + insertAt] = encodedSlot;
						}
					}
				}
			}
		}

		return new SpatialLightGrid(cellsX, cellsY, cellsZ, gridMin, gridSize, cellSlots, keys, hasSecondSlice);
	}

	/// <summary>Builds a lookup dictionary of volumetric air-visibility metadata from a populated shadow atlas before its CPU texels are freed. Pure.</summary>
	public static Dictionary<ulong, BakedLightVolumetricMeta> BuildVolumetricMetaLookup(
		IReadOnlyList<BakeGiLightSpec> lights,
		StaticShadowMapContainer shadowContainer)
	{
		BakedLightVolumetricMeta[] items = BuildVolumetricMeta(lights, shadowContainer, worldBvh: null, precomputed: null);
		var lookup = new Dictionary<ulong, BakedLightVolumetricMeta>(items.Length);
		for (int i = 0; i < items.Length; i++)
		{
			lookup[items[i].LightKey] = items[i];
		}

		return lookup;
	}

	/// <summary>
	/// Computes per-light volumetric air-visibility metadata directly from an already-baked octahedral
	/// shadow atlas (<paramref name="shadowContainer"/>), falling back to a fast 16-ray Fibonacci BVH
	/// probe when <paramref name="shadowContainer"/> texels are unavailable. Pure.
	/// </summary>
	public static BakedLightVolumetricMeta[] BuildVolumetricMeta(
		IReadOnlyList<BakeGiLightSpec> lights,
		StaticShadowMapContainer? shadowContainer,
		Engine_LevelShadowMaps.BvhTree? worldBvh,
		IReadOnlyDictionary<ulong, BakedLightVolumetricMeta>? precomputed = null)
	{
		if (lights.Count == 0)
		{
			return Array.Empty<BakedLightVolumetricMeta>();
		}

		int lightCount = Math.Min(lights.Count, Engine_BakedLightTable.Capacity);
		var result = new BakedLightVolumetricMeta[lightCount];
		bool hasAtlasTexels = shadowContainer is not null &&
		                      shadowContainer.AtlasSize >= 4 &&
		                      shadowContainer.Texels.Length >= Math.Max(1, shadowContainer.SliceCount) * shadowContainer.AtlasSize * shadowContainer.AtlasSize;

		Span<float> distSamples = stackalloc float[64];

		for (int i = 0; i < lightCount; i++)
		{
			BakeGiLightSpec l = lights[i];
			if (precomputed is not null && precomputed.TryGetValue(l.Key, out BakedLightVolumetricMeta cached))
			{
				result[i] = cached;
				continue;
			}

			float range = MathF.Max(l.MaxRange, 0.1f);
			float threshold = MathF.Min(1.5f, range * 0.25f);

			if (hasAtlasTexels && shadowContainer!.LightRects.TryGetValue(l.Key, out Vector4 rect) && rect.Z > 0.0f)
			{
				int atlasSize = shadowContainer.AtlasSize;
				int sliceIdx = Math.Clamp((int)MathF.Round(rect.W), 0, Math.Max(0, shadowContainer.SliceCount - 1));
				int xStart = Math.Clamp((int)MathF.Round(rect.X * atlasSize), 0, atlasSize - 1);
				int yStart = Math.Clamp((int)MathF.Round(rect.Y * atlasSize), 0, atlasSize - 1);
				int inner = Math.Clamp((int)MathF.Round(rect.Z * atlasSize), 1, atlasSize);
				int step = Math.Max(1, inner / 8);
				int sliceOff = sliceIdx * atlasSize * atlasSize;

				int n = 0;
				int open = 0;
				for (int dy = 0; dy < inner && n < distSamples.Length; dy += step)
				{
					int py = Math.Min(yStart + dy, atlasSize - 1);
					int rowOff = sliceOff + (py * atlasSize);
					for (int dx = 0; dx < inner && n < distSamples.Length; dx += step)
					{
						int px = Math.Min(xStart + dx, atlasSize - 1);
						float hDist = (float)BitConverter.UInt16BitsToHalf(shadowContainer.Texels[rowOff + px]);
						float clamped = float.IsFinite(hDist) ? Math.Clamp(hDist, 0.0f, range) : range;
						distSamples[n++] = clamped;
						if (clamped >= threshold)
						{
							open++;
						}
					}
				}

				result[i] = FinalizeVolumetricMeta(l.Key, distSamples.Slice(0, n), open, range);
				continue;
			}

			if (worldBvh is not null && worldBvh.TriangleCount > 0)
			{
				Vector3 reach = new(range, range, range);
				int startNode = worldBvh.FindLocalSubtreeRoot(l.WorldOrigin - reach, l.WorldOrigin + reach, Engine_LevelShadowMaps.BvhTree.SubtreeHasShadowCaster);
				int n = 16;
				int open = 0;
				for (int r = 0; r < n; r++)
				{
					float fi = r + 0.5f;
					float z = 1.0f - (2.0f * fi / n);
					float rad = MathF.Sqrt(MathF.Max(1.0f - z * z, 0.0f));
					float phi = 2.39996323f * fi;
					Vector3 dir = new(rad * MathF.Cos(phi), z, rad * MathF.Sin(phi));
					float d = range;
					if (startNode >= 0 && worldBvh.TraceClosestHit(
						    l.WorldOrigin,
						    dir,
						    0.15f,
						    range,
						    out float hitDist,
						    out _,
						    Engine_LevelShadowMaps.BvhTriangle.FlagShadowCaster,
						    Engine_LevelShadowMaps.BvhTriangle.FlagShadowCaster,
						    startNode,
						    Engine_LevelShadowMaps.BvhTree.SubtreeHasShadowCaster))
					{
						d = Math.Clamp(hitDist, 0.0f, range);
					}

					distSamples[r] = d;
					if (d >= threshold)
					{
						open++;
					}
				}

				result[i] = FinalizeVolumetricMeta(l.Key, distSamples.Slice(0, n), open, range);
				continue;
			}

			result[i] = new BakedLightVolumetricMeta(l.Key, 1.0f, range);
		}

		return result;
	}

	private static BakedLightVolumetricMeta FinalizeVolumetricMeta(
		ulong key,
		Span<float> samples,
		int openCount,
		float range)
	{
		if (samples.Length == 0)
		{
			return new BakedLightVolumetricMeta(key, 1.0f, range);
		}

		samples.Sort();
		int idx90 = Math.Clamp((int)MathF.Floor((samples.Length - 1) * 0.90f), 0, samples.Length - 1);
		return new BakedLightVolumetricMeta(
			key,
			Math.Clamp((float)openCount / samples.Length, 0.0f, 1.0f),
			Math.Clamp(samples[idx90], 0.0f, range));
	}

	/// <summary>
	/// Bakes a <see cref="StaticLightingContainer"/> using the GPU BVH session when available,
	/// falling back to the CPU BVH raytracer in headless test hosts or software renderers.
	/// </summary>
	public static StaticLightingContainer BakeFromBvh(
		Engine_LevelShadowMaps.BvhTree worldBvh,
		IReadOnlyList<BakeGiLightSpec> lights,
		BakeQualityTier tier,
		bool hasSky,
		Func<bool>? isCancelled = null) =>
		BakeFromBvh(worldBvh, lights, tier, hasSky, isCancelled, liveGameplayPaced: false, gpuSession: null, primaryTerrain: null, shadowContainer: null, precomputedVolMeta: null);

	internal static StaticLightingContainer BakeFromBvh(
		Engine_LevelShadowMaps.BvhTree worldBvh,
		IReadOnlyList<BakeGiLightSpec> lights,
		BakeQualityTier tier,
		bool hasSky,
		Func<bool>? isCancelled,
		bool liveGameplayPaced,
		Engine_GpuBvhBaker.GpuBakeSession? gpuSession,
		GhfHeights? primaryTerrain = null,
		StaticShadowMapContainer? shadowContainer = null,
		IReadOnlyDictionary<ulong, BakedLightVolumetricMeta>? precomputedVolMeta = null)
	{
		SparseBrickLayout layout = AllocateSparseBricks(worldBvh, tier, lights, primaryTerrain);
		SpatialLightGrid lightGrid = BuildSpatialLightGrid(worldBvh, lights, tier);
		BakedLightVolumetricMeta[] volMeta = BuildVolumetricMeta(lights, shadowContainer, worldBvh, precomputedVolMeta);
		(_, int rayCount, int bounces, _, _) = GetPresetSettings(tier);
		int probeCount = layout.ProbePositions.Length;
		float[] gpuProbeResults = new float[probeCount * 16]; // 4 vec4s per probe

		bool gpuOk = !Refii.Core.Engine_AppRoot.IsTestHost &&
			Engine_GpuBvhBaker.BakeStaticLighting(
				worldBvh,
				lights,
				layout.ProbePositions,
				rayCount,
				bounces,
				hasSky,
				liveGameplayPaced,
				isCancelled,
				gpuProbeResults,
				gpuSession);

		if (!gpuOk)
		{
			BakeProbesCpu(worldBvh, lights, layout.ProbePositions, rayCount, bounces, hasSky, isCancelled, gpuProbeResults);
		}

		InfillBuriedBrickProbes(layout.BrickCount, gpuProbeResults);
		return BuildContainerFromFloatProbes(layout, tier, hasSky, gpuProbeResults, in lightGrid, volMeta);
	}

	/// <summary>Deterministic CPU reference fallback matching <c>bvh_static_gi.glsl</c> for tests &amp; non-GPU hosts.</summary>
	internal static void BakeProbesCpu(
		Engine_LevelShadowMaps.BvhTree worldBvh,
		IReadOnlyList<BakeGiLightSpec> lights,
		Vector3[] probePositions,
		int rayCount,
		int bounces,
		bool hasSky,
		Func<bool>? isCancelled,
		float[] outFloats)
	{
		const float bounceGain = 0.72f;
		const float skyGiGain = 0.55f;
		int rays = Math.Max(8, rayCount);
		var triArray = worldBvh.Triangles;
		for (int p = 0; p < probePositions.Length; p++)
		{
			if ((p & 63) == 0 && isCancelled?.Invoke() == true)
			{
				return;
			}

			Vector3 origin = probePositions[p];
			Vector3 dirAcc = Vector3.Zero;
			float dirW = 0.0f;

			// .lgi v5 stores pure multi-bounce indirect lamp light and sky bounce (direct lighting
			// is evaluated per pixel at full surface resolution via fable_baked_light_grid).
			Vector3 bounceIndoor = Vector3.Zero;
			Vector3 bounceNight = Vector3.Zero;
			Vector3 skyAcc = Vector3.Zero;
			int valid = 0;
			int backface = 0;

			float seed = ((origin.X * 12.9898f + origin.Y * 78.233f + origin.Z * 37.719f) % 1.0f) * 6.2831853f;
			for (int r = 0; r < rays; r++)
			{
				float fi = r + 0.5f;
				float z = 1.0f - (2.0f * fi / rays);
				float rad = MathF.Sqrt(MathF.Max(1.0f - z * z, 0.0f));
				float phi = (2.39996323f * fi) + seed;
				Vector3 rayDir = new(rad * MathF.Cos(phi), z, rad * MathF.Sin(phi));

				if (!TraceClosestCpu(triArray, origin, rayDir, 64.0f, out float hDist, out Vector3 hNorm, out Vector3 hAlb))
				{
					valid++;
					if (hasSky)
					{
						float skyW = 0.30f + (0.70f * Math.Clamp(rayDir.Y, 0.0f, 1.0f));
						skyAcc += new Vector3(skyW, skyW, skyW);
						dirAcc += rayDir * (skyW * 0.25f);
						dirW += skyW * 0.25f;
					}
					continue;
				}

				if (rayDir.Dot(hNorm) > 0.0f)
				{
					backface++;
					continue;
				}

				valid++;
				Vector3 hitPos = origin + (rayDir * hDist) + (hNorm * 0.04f);
				Vector3 unusedDir = Vector3.Zero;
				float unusedW = 0.0f;
				EvalDirectLightsCpu(triArray, lights, hitPos, hNorm, directStaticOnly: false, useNormal: true,
					out Vector3 sIn, out Vector3 sNi, ref unusedDir, ref unusedW);

				float albLum = (0.2125f * hAlb.X) + (0.7154f * hAlb.Y) + (0.0721f * hAlb.Z);
				float multiMul = bounces >= 2 ? (1.0f + (0.45f * albLum)) : 1.0f;
				Vector3 bIn = sIn * hAlb * bounceGain * multiMul;
				Vector3 bNi = sNi * hAlb * bounceGain * multiMul;
				bounceIndoor += bIn;
				bounceNight += bNi;

				if (hasSky && !TraceAnyCpu(triArray, hitPos, Vector3.Up, 18.0f))
				{
					float upW = 0.35f + (0.65f * Math.Clamp(hNorm.Y, 0.0f, 1.0f));
					skyAcc += hAlb * (upW * skyGiGain * multiMul);
				}

				float bLum = (0.2125f * (bIn.X + bNi.X)) + (0.7154f * (bIn.Y + bNi.Y)) + (0.0721f * (bIn.Z + bNi.Z));
				dirAcc += rayDir * bLum;
				dirW += bLum;
			}

			float isValid = (valid > 0 && valid >= backface) ? 1.0f : 0.0f;
			float inv = 1.0f / Math.Max(valid, 1);
			Vector3 finalIn = bounceIndoor * inv * 2.5f;
			Vector3 finalNi = bounceNight * inv * 2.5f;
			Vector3 finalSky = skyAcc * inv;
			Vector3 domDir = dirW > 1e-5f ? dirAcc.Normalized() : Vector3.Up;
			float dirStrength = dirW > 1e-5f ? Math.Clamp(dirAcc.Length() / dirW, 0.0f, 1.0f) : 0.0f;

			int o = p * 16;
			outFloats[o + 0] = MathF.Max(finalIn.X, 0.0f);
			outFloats[o + 1] = MathF.Max(finalIn.Y, 0.0f);
			outFloats[o + 2] = MathF.Max(finalIn.Z, 0.0f);
			outFloats[o + 3] = isValid;
			outFloats[o + 4] = MathF.Max(finalNi.X, 0.0f);
			outFloats[o + 5] = MathF.Max(finalNi.Y, 0.0f);
			outFloats[o + 6] = MathF.Max(finalNi.Z, 0.0f);
			outFloats[o + 7] = 1.0f;
			outFloats[o + 8] = MathF.Max(finalSky.X, 0.0f);
			outFloats[o + 9] = MathF.Max(finalSky.Y, 0.0f);
			outFloats[o + 10] = MathF.Max(finalSky.Z, 0.0f);
			outFloats[o + 11] = 1.0f;
			outFloats[o + 12] = domDir.X * 0.5f + 0.5f;
			outFloats[o + 13] = domDir.Y * 0.5f + 0.5f;
			outFloats[o + 14] = domDir.Z * 0.5f + 0.5f;
			outFloats[o + 15] = dirStrength;
		}
	}

	private static void EvalDirectLightsCpu(
		ReadOnlySpan<Engine_LevelShadowMaps.BvhTriangle> tris,
		IReadOnlyList<BakeGiLightSpec> lights,
		Vector3 pos,
		Vector3 normal,
		bool directStaticOnly,
		bool useNormal,
		out Vector3 indoor,
		out Vector3 night,
		ref Vector3 dirAcc,
		ref float dirW)
	{
		indoor = Vector3.Zero;
		night = Vector3.Zero;
		for (int i = 0; i < lights.Count; i++)
		{
			BakeGiLightSpec l = lights[i];
			float roleShare = 1.0f;
			if (directStaticOnly)
			{
				roleShare = l.Role switch
				{
					Engine_LevelLights.LightBakeRole.StaticBaked => 1.0f,
					Engine_LevelLights.LightBakeRole.StationaryHero => Engine_LevelLights.StationaryBakedDirectShare,
					_ => 0.0f,
				};
				if (roleShare <= 0.0f)
				{
					continue;
				}
			}

			Vector3 toLight = l.WorldOrigin - pos;
			float dist2 = toLight.LengthSquared();
			if (dist2 >= l.MaxRange * l.MaxRange)
			{
				continue;
			}

			float dist = MathF.Sqrt(MathF.Max(dist2, 1e-6f));
			Vector3 ldir = toLight / dist;
			float ndotl = useNormal ? Math.Clamp(normal.Dot(ldir), 0.0f, 1.0f) : 0.90f;
			if (ndotl <= 1e-4f)
			{
				continue;
			}

			float u = dist / MathF.Max(l.MaxRange, 1e-3f);
			float u2 = u * u;
			float win = MathF.Max(1.0f - (u2 * u2), 0.0f);
			win *= win;
			float rawAtten = win / MathF.Max(dist, 0.25f);
			float atten = rawAtten <= 1.0f ? rawAtten : 1.0f + (0.65f * (1.0f - MathF.Exp(-(rawAtten - 1.0f) * 0.65f)));
			if (l.IsSpot)
			{
				float cosA = (-ldir).Dot(l.SpotForward);
				atten *= Math.Clamp((cosA - l.SpotCosLimit) / MathF.Max(1.0f - l.SpotCosLimit, 1e-4f), 0.0f, 1.0f);
			}

			float bulbClearance = Math.Clamp(dist * 0.25f, 0.20f, 0.35f);
			if (atten <= 1e-4f || (dist > 0.35f && TraceAnyCpu(tris, pos, ldir, dist - bulbClearance)))
			{
				continue;
			}

			Vector3 col = l.LinearColor * (l.EffectiveEnergy * roleShare * atten * ndotl);
			if (l.IsIndoor)
			{
				indoor += col;
			}
			else
			{
				night += col;
			}

			float lum = (0.2125f * col.X) + (0.7154f * col.Y) + (0.0721f * col.Z);
			dirAcc += ldir * lum;
			dirW += lum;
		}
	}

	private static bool TraceAnyCpu(
		ReadOnlySpan<Engine_LevelShadowMaps.BvhTriangle> tris,
		Vector3 origin,
		Vector3 dir,
		float maxDist)
	{
		if (maxDist <= 0.04f)
		{
			return false;
		}

		for (int i = 0; i < tris.Length; i++)
		{
			ref readonly Engine_LevelShadowMaps.BvhTriangle tri = ref tris[i];
			if ((tri.Flags & Engine_LevelShadowMaps.BvhTriangle.FlagShadowCaster) == 0u)
			{
				continue;
			}

			if (IntersectTriangle(in tri, origin, dir, 0.04f, maxDist, out _))
			{
				return true;
			}
		}

		return false;
	}

	private static bool TraceClosestCpu(
		ReadOnlySpan<Engine_LevelShadowMaps.BvhTriangle> tris,
		Vector3 origin,
		Vector3 dir,
		float maxDist,
		out float hitDist,
		out Vector3 hitNormal,
		out Vector3 hitAlbedo)
	{
		hitDist = maxDist;
		hitNormal = Vector3.Up;
		hitAlbedo = new Vector3(0.25f, 0.25f, 0.25f);
		bool hit = false;
		const float inv255 = 1.0f / 255.0f;

		for (int i = 0; i < tris.Length; i++)
		{
			ref readonly Engine_LevelShadowMaps.BvhTriangle tri = ref tris[i];
			if ((tri.Flags & 5u) == 0u)
			{
				continue;
			}

			if (IntersectTriangle(in tri, origin, dir, 0.02f, hitDist, out float t))
			{
				hitDist = t;
				hitNormal = tri.Normal;
				uint rgb = tri.AlbedoRgb8;
				float ar = ((rgb >> 16) & 0xFFu) * inv255;
				float ag = ((rgb >> 8) & 0xFFu) * inv255;
				float ab = (rgb & 0xFFu) * inv255;
				hitAlbedo = new Vector3(ar * ar, ag * ag, ab * ab);
				hit = true;
			}
		}

		return hit;
	}

	private static bool IntersectTriangle(
		in Engine_LevelShadowMaps.BvhTriangle tri,
		Vector3 origin,
		Vector3 dir,
		float tMin,
		float tMax,
		out float tHit)
	{
		tHit = 0.0f;
		Vector3 e1 = tri.Edge1;
		Vector3 e2 = tri.Edge2;
		Vector3 pvec = dir.Cross(e2);
		float det = e1.Dot(pvec);
		if (MathF.Abs(det) < 1e-8f)
		{
			return false;
		}

		float invDet = 1.0f / det;
		Vector3 tvec = origin - tri.V0;
		float u = tvec.Dot(pvec) * invDet;
		if (u < 0.0f || u > 1.0f)
		{
			return false;
		}

		Vector3 qvec = tvec.Cross(e1);
		float v = dir.Dot(qvec) * invDet;
		if (v < 0.0f || (u + v) > 1.0f)
		{
			return false;
		}

		float t = e2.Dot(qvec) * invDet;
		if (t > tMin && t < tMax)
		{
			tHit = t;
			return true;
		}

		return false;
	}

	/// <summary>
	/// Infills probes trapped inside solid geometry from valid neighboring air probes within the same
	/// brick so hardware trilinear interpolation never bleeds black seam artifacts near walls or floors.
	/// </summary>
	internal static void InfillBuriedBrickProbes(int brickCount, float[] probes)
	{
		float[] copy = new float[probes.Length];
		Array.Copy(probes, copy, probes.Length);

		for (int b = 0; b < brickCount; b++)
		{
			int baseP = b * BrickVoxels;
			for (int pz = 0; pz < BrickDim; pz++)
			{
				for (int py = 0; py < BrickDim; py++)
				{
					for (int px = 0; px < BrickDim; px++)
					{
						int pIdx = baseP + ((pz * BrickDim) + py) * BrickDim + px;
						int o = pIdx * 16;
						if (copy[o + 3] >= 0.5f)
						{
							continue;
						}

						Vector3 sumIn = Vector3.Zero;
						Vector3 sumNi = Vector3.Zero;
						Vector3 sumSky = Vector3.Zero;
						Vector3 sumDir = Vector3.Zero;
						float sumStr = 0.0f;
						int count = 0;

						for (int dz = -1; dz <= 1; dz++)
						{
							int nz = pz + dz;
							if ((uint)nz >= BrickDim) continue;
							for (int dy = -1; dy <= 1; dy++)
							{
								int ny = py + dy;
								if ((uint)ny >= BrickDim) continue;
								for (int dx = -1; dx <= 1; dx++)
								{
									int nx = px + dx;
									if ((uint)nx >= BrickDim) continue;
									int nIdx = baseP + ((nz * BrickDim) + ny) * BrickDim + nx;
									int no = nIdx * 16;
									if (copy[no + 3] < 0.5f) continue;

									sumIn += new Vector3(copy[no + 0], copy[no + 1], copy[no + 2]);
									sumNi += new Vector3(copy[no + 4], copy[no + 5], copy[no + 6]);
									sumSky += new Vector3(copy[no + 8], copy[no + 9], copy[no + 10]);
									sumDir += new Vector3(copy[no + 12], copy[no + 13], copy[no + 14]);
									sumStr += copy[no + 15];
									count++;
								}
							}
						}

						if (count > 0)
						{
							float inv = 1.0f / count;
							probes[o + 0] = sumIn.X * inv;
							probes[o + 1] = sumIn.Y * inv;
							probes[o + 2] = sumIn.Z * inv;
							probes[o + 3] = 1.0f;
							probes[o + 4] = sumNi.X * inv;
							probes[o + 5] = sumNi.Y * inv;
							probes[o + 6] = sumNi.Z * inv;
							probes[o + 8] = sumSky.X * inv;
							probes[o + 9] = sumSky.Y * inv;
							probes[o + 10] = sumSky.Z * inv;
							probes[o + 12] = sumDir.X * inv;
							probes[o + 13] = sumDir.Y * inv;
							probes[o + 14] = sumDir.Z * inv;
							probes[o + 15] = sumStr * inv;
						}
					}
				}
			}
		}
	}

	private static StaticLightingContainer BuildContainerFromFloatProbes(
		SparseBrickLayout layout,
		BakeQualityTier tier,
		bool hasSky,
		float[] probes,
		in SpatialLightGrid lightGrid,
		BakedLightVolumetricMeta[] volMeta)
	{
		int total = layout.BrickCount * BrickVoxels;
		var indoor = new uint[total];
		var night = new uint[total];
		var sky = new uint[total];
		var dir = new byte[total * 4];

		for (int i = 0; i < total; i++)
		{
			int o = i * 16;
			indoor[i] = Engine_LevelBakedLighting.PackRgb9E5(probes[o + 0], probes[o + 1], probes[o + 2]);
			night[i] = Engine_LevelBakedLighting.PackRgb9E5(probes[o + 4], probes[o + 5], probes[o + 6]);
			sky[i] = Engine_LevelBakedLighting.PackRgb9E5(probes[o + 8], probes[o + 9], probes[o + 10]);

			int dOff = i * 4;
			dir[dOff + 0] = (byte)Math.Clamp((int)MathF.Round(probes[o + 12] * 255.0f), 0, 255);
			dir[dOff + 1] = (byte)Math.Clamp((int)MathF.Round(probes[o + 13] * 255.0f), 0, 255);
			dir[dOff + 2] = (byte)Math.Clamp((int)MathF.Round(probes[o + 14] * 255.0f), 0, 255);
			dir[dOff + 3] = (byte)Math.Clamp((int)MathF.Round(probes[o + 15] * 255.0f), 0, 255);
		}

		return new StaticLightingContainer
		{
			Quality = tier,
			Flags = BakeHeaderFlags.None,
			CellsX = layout.CellsX,
			CellsY = layout.CellsY,
			CellsZ = layout.CellsZ,
			BrickCount = layout.BrickCount,
			PoolSideBricks = layout.PoolSideBricks,
			BoundsMin = layout.BoundsMin,
			BoundsSize = layout.BoundsSize,
			HasSky = hasSky,
			IndirectionRgba8 = layout.IndirectionRgba8,
			IndoorRgb9E5 = indoor,
			NightRgb9E5 = night,
			SkyRgb9E5 = sky,
			DirRgba8 = dir,
			LightKeys = lightGrid.LightKeys,
			LightGridCellsX = lightGrid.CellsX,
			LightGridCellsY = lightGrid.CellsY,
			LightGridCellsZ = lightGrid.CellsZ,
			LightGridMin = lightGrid.GridMin,
			LightGridSize = lightGrid.GridSize,
			LightGridHasSecondSlice = lightGrid.HasSecondSlice,
			LightGridIndices = lightGrid.CellLightIndices,
			VolumetricMeta = volMeta,
		};
	}

	public static byte[] Serialize(StaticLightingContainer container)
	{
		int indBytes = container.CellsX * container.CellsY * container.CellsZ * 4;
		int poolVoxels = container.BrickCount * BrickVoxels;
		int lightCount = container.LightKeys.Length;
		int lgCells = container.LightGridCellsX * container.LightGridCellsY * container.LightGridCellsZ;
		int lgIndexBytes = lgCells * MaxBakedLightsPerCell * sizeof(ushort);
		int v5Bytes = V5ExtensionHeaderBytes + (lightCount * (sizeof(ulong) + 16)) + lgIndexBytes;

		int total = HeaderBytes + indBytes + (poolVoxels * 16) + v5Bytes;
		byte[] bytes = new byte[total];
		Span<byte> span = bytes.AsSpan();

		BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(0, 4), Magic);
		BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(4, 4), Version);
		BinaryPrimitives.WriteInt32LittleEndian(span.Slice(8, 4), (int)container.Quality);
		BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(12, 4), (uint)container.Flags);
		BinaryPrimitives.WriteInt32LittleEndian(span.Slice(16, 4), container.CellsX);
		BinaryPrimitives.WriteInt32LittleEndian(span.Slice(20, 4), container.CellsY);
		BinaryPrimitives.WriteInt32LittleEndian(span.Slice(24, 4), container.CellsZ);
		BinaryPrimitives.WriteInt32LittleEndian(span.Slice(28, 4), container.BrickCount);
		BinaryPrimitives.WriteInt32LittleEndian(span.Slice(32, 4), container.PoolSideBricks);
		BinaryPrimitives.WriteSingleLittleEndian(span.Slice(36, 4), container.BoundsMin.X);
		BinaryPrimitives.WriteSingleLittleEndian(span.Slice(40, 4), container.BoundsMin.Y);
		BinaryPrimitives.WriteSingleLittleEndian(span.Slice(44, 4), container.BoundsMin.Z);
		BinaryPrimitives.WriteSingleLittleEndian(span.Slice(48, 4), container.BoundsSize.X);
		BinaryPrimitives.WriteSingleLittleEndian(span.Slice(52, 4), container.BoundsSize.Y);
		BinaryPrimitives.WriteSingleLittleEndian(span.Slice(56, 4), container.BoundsSize.Z);
		BinaryPrimitives.WriteInt32LittleEndian(span.Slice(60, 4), container.HasSky ? 1 : 0);

		int off = HeaderBytes;
		container.IndirectionRgba8.AsSpan(0, indBytes).CopyTo(span.Slice(off, indBytes));
		off += indBytes;

		int wordBytes = poolVoxels * sizeof(uint);
		MemoryMarshal.AsBytes(container.IndoorRgb9E5.AsSpan(0, poolVoxels)).CopyTo(span.Slice(off, wordBytes));
		off += wordBytes;
		MemoryMarshal.AsBytes(container.NightRgb9E5.AsSpan(0, poolVoxels)).CopyTo(span.Slice(off, wordBytes));
		off += wordBytes;
		MemoryMarshal.AsBytes(container.SkyRgb9E5.AsSpan(0, poolVoxels)).CopyTo(span.Slice(off, wordBytes));
		off += wordBytes;
		container.DirRgba8.AsSpan(0, wordBytes).CopyTo(span.Slice(off, wordBytes));
		off += wordBytes;

		// v5 extension header (44 bytes)
		BinaryPrimitives.WriteInt32LittleEndian(span.Slice(off + 0, 4), lightCount);
		BinaryPrimitives.WriteInt32LittleEndian(span.Slice(off + 4, 4), container.LightGridCellsX);
		BinaryPrimitives.WriteInt32LittleEndian(span.Slice(off + 8, 4), container.LightGridCellsY);
		BinaryPrimitives.WriteInt32LittleEndian(span.Slice(off + 12, 4), container.LightGridCellsZ);
		BinaryPrimitives.WriteSingleLittleEndian(span.Slice(off + 16, 4), container.LightGridMin.X);
		BinaryPrimitives.WriteSingleLittleEndian(span.Slice(off + 20, 4), container.LightGridMin.Y);
		BinaryPrimitives.WriteSingleLittleEndian(span.Slice(off + 24, 4), container.LightGridMin.Z);
		BinaryPrimitives.WriteSingleLittleEndian(span.Slice(off + 28, 4), container.LightGridSize.X);
		BinaryPrimitives.WriteSingleLittleEndian(span.Slice(off + 32, 4), container.LightGridSize.Y);
		BinaryPrimitives.WriteSingleLittleEndian(span.Slice(off + 36, 4), container.LightGridSize.Z);
		BinaryPrimitives.WriteInt32LittleEndian(span.Slice(off + 40, 4), container.LightGridHasSecondSlice ? 1 : 0);
		off += V5ExtensionHeaderBytes;

		for (int i = 0; i < lightCount; i++)
		{
			BinaryPrimitives.WriteUInt64LittleEndian(span.Slice(off, 8), container.LightKeys[i]);
			off += 8;
		}

		for (int i = 0; i < lightCount; i++)
		{
			BakedLightVolumetricMeta meta = (uint)i < (uint)container.VolumetricMeta.Length
				? container.VolumetricMeta[i]
				: new BakedLightVolumetricMeta(container.LightKeys[i], 1.0f, 0.0f);
			BinaryPrimitives.WriteUInt64LittleEndian(span.Slice(off, 8), meta.LightKey);
			BinaryPrimitives.WriteSingleLittleEndian(span.Slice(off + 8, 4), meta.OpenAirFraction);
			BinaryPrimitives.WriteSingleLittleEndian(span.Slice(off + 12, 4), meta.EffectiveAirRadius);
			off += 16;
		}

		if (lgIndexBytes > 0)
		{
			MemoryMarshal.AsBytes(container.LightGridIndices.AsSpan(0, lgCells * MaxBakedLightsPerCell)).CopyTo(span.Slice(off, lgIndexBytes));
		}

		return bytes;
	}

	public static void WriteToFileAtomic(string diskPath, StaticLightingContainer container)
	{
		string? dir = Path.GetDirectoryName(diskPath);
		if (!string.IsNullOrEmpty(dir))
		{
			Directory.CreateDirectory(dir);
		}

		string tempPath = $"{diskPath}.{Guid.NewGuid():N}.tmp";
		try
		{
			File.WriteAllBytes(tempPath, Serialize(container));
			File.Move(tempPath, diskPath, overwrite: true);
		}
		catch
		{
			try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
			throw;
		}
	}

	public static bool TryDeserialize(ReadOnlySpan<byte> bytes, out StaticLightingContainer? container)
	{
		container = null;
		if (bytes.Length < HeaderBytes)
		{
			return false;
		}

		uint magic = BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(0, 4));
		uint version = BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(4, 4));
		int rawTier = BinaryPrimitives.ReadInt32LittleEndian(bytes.Slice(8, 4));
		var flags = (BakeHeaderFlags)BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(12, 4));
		int cx = BinaryPrimitives.ReadInt32LittleEndian(bytes.Slice(16, 4));
		int cy = BinaryPrimitives.ReadInt32LittleEndian(bytes.Slice(20, 4));
		int cz = BinaryPrimitives.ReadInt32LittleEndian(bytes.Slice(24, 4));
		int bricks = BinaryPrimitives.ReadInt32LittleEndian(bytes.Slice(28, 4));
		int poolSide = BinaryPrimitives.ReadInt32LittleEndian(bytes.Slice(32, 4));
		if (magic != Magic || version != Version || cx <= 0 || cy <= 0 || cz <= 0 || bricks <= 0 || poolSide <= 0)
		{
			return false;
		}

		long indBytesL = (long)cx * cy * cz * 4L;
		long poolVoxelsL = (long)bricks * BrickVoxels;
		long v4EndL = HeaderBytes + indBytesL + (poolVoxelsL * 16L);
		if (bytes.Length < v4EndL + V5ExtensionHeaderBytes)
		{
			return false;
		}

		int offV5 = (int)v4EndL;
		int lightCount = BinaryPrimitives.ReadInt32LittleEndian(bytes.Slice(offV5 + 0, 4));
		int lgCx = BinaryPrimitives.ReadInt32LittleEndian(bytes.Slice(offV5 + 4, 4));
		int lgCy = BinaryPrimitives.ReadInt32LittleEndian(bytes.Slice(offV5 + 8, 4));
		int lgCz = BinaryPrimitives.ReadInt32LittleEndian(bytes.Slice(offV5 + 12, 4));
		if (lightCount < 0 || lightCount > Engine_BakedLightTable.Capacity || lgCx < 0 || lgCy < 0 || lgCz < 0)
		{
			return false;
		}

		long lgCellsL = (long)lgCx * lgCy * lgCz;
		long lgIndexBytesL = lgCellsL * MaxBakedLightsPerCell * sizeof(ushort);
		long expectedTotal = v4EndL + V5ExtensionHeaderBytes + ((long)lightCount * 24L) + lgIndexBytesL;
		if (bytes.Length < expectedTotal)
		{
			return false;
		}

		var bMin = new Vector3(
			BinaryPrimitives.ReadSingleLittleEndian(bytes.Slice(36, 4)),
			BinaryPrimitives.ReadSingleLittleEndian(bytes.Slice(40, 4)),
			BinaryPrimitives.ReadSingleLittleEndian(bytes.Slice(44, 4)));
		var bSize = new Vector3(
			BinaryPrimitives.ReadSingleLittleEndian(bytes.Slice(48, 4)),
			BinaryPrimitives.ReadSingleLittleEndian(bytes.Slice(52, 4)),
			BinaryPrimitives.ReadSingleLittleEndian(bytes.Slice(56, 4)));
		bool hasSky = BinaryPrimitives.ReadInt32LittleEndian(bytes.Slice(60, 4)) != 0;

		var lgMin = new Vector3(
			BinaryPrimitives.ReadSingleLittleEndian(bytes.Slice(offV5 + 16, 4)),
			BinaryPrimitives.ReadSingleLittleEndian(bytes.Slice(offV5 + 20, 4)),
			BinaryPrimitives.ReadSingleLittleEndian(bytes.Slice(offV5 + 24, 4)));
		var lgSize = new Vector3(
			BinaryPrimitives.ReadSingleLittleEndian(bytes.Slice(offV5 + 28, 4)),
			BinaryPrimitives.ReadSingleLittleEndian(bytes.Slice(offV5 + 32, 4)),
			BinaryPrimitives.ReadSingleLittleEndian(bytes.Slice(offV5 + 36, 4)));
		bool hasSecondSlice = BinaryPrimitives.ReadInt32LittleEndian(bytes.Slice(offV5 + 40, 4)) != 0;

		int indBytes = (int)indBytesL;
		int poolVoxels = (int)poolVoxelsL;
		int wordBytes = poolVoxels * sizeof(uint);
		int off = HeaderBytes;

		byte[] indirection = bytes.Slice(off, indBytes).ToArray();
		off += indBytes;

		uint[] indoor = new uint[poolVoxels];
		bytes.Slice(off, wordBytes).CopyTo(MemoryMarshal.AsBytes(indoor.AsSpan()));
		off += wordBytes;

		uint[] night = new uint[poolVoxels];
		bytes.Slice(off, wordBytes).CopyTo(MemoryMarshal.AsBytes(night.AsSpan()));
		off += wordBytes;

		uint[] sky = new uint[poolVoxels];
		bytes.Slice(off, wordBytes).CopyTo(MemoryMarshal.AsBytes(sky.AsSpan()));
		off += wordBytes;

		byte[] dir = bytes.Slice(off, wordBytes).ToArray();
		off += wordBytes + V5ExtensionHeaderBytes;

		ulong[] lightKeys = lightCount > 0 ? new ulong[lightCount] : Array.Empty<ulong>();
		for (int i = 0; i < lightCount; i++)
		{
			lightKeys[i] = BinaryPrimitives.ReadUInt64LittleEndian(bytes.Slice(off, 8));
			off += 8;
		}

		BakedLightVolumetricMeta[] volMeta = lightCount > 0 ? new BakedLightVolumetricMeta[lightCount] : Array.Empty<BakedLightVolumetricMeta>();
		for (int i = 0; i < lightCount; i++)
		{
			ulong k = BinaryPrimitives.ReadUInt64LittleEndian(bytes.Slice(off, 8));
			float openFrac = BinaryPrimitives.ReadSingleLittleEndian(bytes.Slice(off + 8, 4));
			float effRad = BinaryPrimitives.ReadSingleLittleEndian(bytes.Slice(off + 12, 4));
			volMeta[i] = new BakedLightVolumetricMeta(k, openFrac, effRad);
			off += 16;
		}

		ushort[] lgIndices = lgCellsL > 0 ? new ushort[(int)lgCellsL * MaxBakedLightsPerCell] : Array.Empty<ushort>();
		if (lgIndexBytesL > 0)
		{
			bytes.Slice(off, (int)lgIndexBytesL).CopyTo(MemoryMarshal.AsBytes(lgIndices.AsSpan()));
		}

		container = new StaticLightingContainer
		{
			Quality = (BakeQualityTier)Math.Clamp(rawTier, (int)BakeQualityTier.Low, (int)BakeQualityTier.Ultra),
			Flags = flags,
			CellsX = cx,
			CellsY = cy,
			CellsZ = cz,
			BrickCount = bricks,
			PoolSideBricks = poolSide,
			BoundsMin = bMin,
			BoundsSize = bSize,
			HasSky = hasSky,
			IndirectionRgba8 = indirection,
			IndoorRgb9E5 = indoor,
			NightRgb9E5 = night,
			SkyRgb9E5 = sky,
			DirRgba8 = dir,
			LightKeys = lightKeys,
			LightGridCellsX = lgCx,
			LightGridCellsY = lgCy,
			LightGridCellsZ = lgCz,
			LightGridMin = lgMin,
			LightGridSize = lgSize,
			LightGridHasSecondSlice = hasSecondSlice,
			LightGridIndices = lgIndices,
			VolumetricMeta = volMeta,
		};
		return true;
	}

	public static bool IsFileValid(string filePath, BakeQualityTier expectedTier)
	{
		if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath))
		{
			return false;
		}

		try
		{
			using var fs = new FileStream(filePath, FileMode.Open, System.IO.FileAccess.Read, System.IO.FileShare.Read);
			if (fs.Length < HeaderBytes)
			{
				return false;
			}

			Span<byte> h = stackalloc byte[HeaderBytes];
			fs.ReadExactly(h);
			uint magic = BinaryPrimitives.ReadUInt32LittleEndian(h.Slice(0, 4));
			uint version = BinaryPrimitives.ReadUInt32LittleEndian(h.Slice(4, 4));
			int rawTier = BinaryPrimitives.ReadInt32LittleEndian(h.Slice(8, 4));
			var flags = (BakeHeaderFlags)BinaryPrimitives.ReadUInt32LittleEndian(h.Slice(12, 4));
			int cx = BinaryPrimitives.ReadInt32LittleEndian(h.Slice(16, 4));
			int cy = BinaryPrimitives.ReadInt32LittleEndian(h.Slice(20, 4));
			int cz = BinaryPrimitives.ReadInt32LittleEndian(h.Slice(24, 4));
			int bricks = BinaryPrimitives.ReadInt32LittleEndian(h.Slice(28, 4));
			int poolSide = BinaryPrimitives.ReadInt32LittleEndian(h.Slice(32, 4));
			if (magic != Magic || version != Version || cx <= 0 || cy <= 0 || cz <= 0 || bricks <= 0 || poolSide <= 0)
			{
				return false;
			}

			long v4EndLen = HeaderBytes + ((long)cx * cy * cz * 4L) + ((long)bricks * BrickVoxels * 16L);
			if (fs.Length < v4EndLen + V5ExtensionHeaderBytes)
			{
				return false;
			}

			fs.Seek(v4EndLen, SeekOrigin.Begin);
			Span<byte> v5h = stackalloc byte[V5ExtensionHeaderBytes];
			fs.ReadExactly(v5h);
			int lightCount = BinaryPrimitives.ReadInt32LittleEndian(v5h.Slice(0, 4));
			int lgCx = BinaryPrimitives.ReadInt32LittleEndian(v5h.Slice(4, 4));
			int lgCy = BinaryPrimitives.ReadInt32LittleEndian(v5h.Slice(8, 4));
			int lgCz = BinaryPrimitives.ReadInt32LittleEndian(v5h.Slice(12, 4));
			if (lightCount < 0 || lightCount > Engine_BakedLightTable.Capacity || lgCx < 0 || lgCy < 0 || lgCz < 0)
			{
				return false;
			}

			long expectedTotal = v4EndLen + V5ExtensionHeaderBytes + ((long)lightCount * 24L) + ((long)lgCx * lgCy * lgCz * MaxBakedLightsPerCell * sizeof(ushort));
			if (fs.Length < expectedTotal)
			{
				return false;
			}

			if (Engine_BakePackResolver.PreferPrebakedPacks && flags.HasFlag(BakeHeaderFlags.PrebakedPack))
			{
				return true;
			}

			return Engine_BakePackResolver.IsLocalCacheQualitySatisfied(rawTier, (int)expectedTier);
		}
		catch (Exception)
		{
			return false;
		}
	}

	public static bool LoadOrClear(LevelEntry level, string gdbPath)
	{
		if (Engine_AppRoot.IsTestHost)
		{
			return true;
		}

		if (!Enabled || Engine_BakePolicy.LevelsIgnoreBakes)
		{
			if (_current is not null)
			{
				Clear();
			}
			else
			{
				lock (ActiveScenarioGate)
				{
					_activeScenarioKey = string.Empty;
					_loadedGiScenarioKey = string.Empty;
				}
			}
			return true;
		}

		string relPath = GetScenarioRelativePath(level, gdbPath);
		string diskPath = GetScenarioDiskPath(level, gdbPath);
		BakeQualityTier requested = Engine_BakePackResolver.BakedLightingQuality;
		lock (ActiveScenarioGate)
		{
			_activeScenarioKey = diskPath;
			if (_current is not null &&
			    string.Equals(_loadedGiScenarioKey, diskPath, StringComparison.OrdinalIgnoreCase) &&
			    (_loadedGiFromPrebaked || _loadedGiQuality == requested))
			{
				return _loadedGiFromPrebaked || _loadedGiUpToDate;
			}
		}

		if (Engine_BakePackResolver.TryReadPrebakedBytes(
			    BakeAssetKind.StaticLighting, relPath, out byte[]? packRaw, out string packLoc, out _) &&
		    packRaw is not null &&
		    TryDeserialize(packRaw, out StaticLightingContainer? packContainer) &&
		    packContainer is not null)
		{
			lock (ActiveScenarioGate)
			{
				_loadedGiScenarioKey = diskPath;
				_loadedGiQuality = requested;
				_loadedGiFromPrebaked = true;
				_loadedGiUpToDate = true;
			}
			BindContainer(packContainer);
			GD.Print($"[lgi] {level}: loaded prebaked static GI ({packContainer.Quality}, {packContainer.BrickCount} bricks) from {packLoc}");
			return true;
		}

		bool upToDate = IsFileValid(diskPath, requested);
		if (!File.Exists(diskPath))
		{
			Clear(preserveActiveScenario: true);
			GD.Print($"[lgi] {level}: no baked static GI at {diskPath} (queuing background GPU bake)");
			return false;
		}

		try
		{
			byte[] raw = File.ReadAllBytes(diskPath);
			if (!TryDeserialize(raw, out StaticLightingContainer? container) || container is null)
			{
				Clear(preserveActiveScenario: true);
				return false;
			}

			lock (ActiveScenarioGate)
			{
				_loadedGiScenarioKey = diskPath;
				_loadedGiQuality = requested;
				_loadedGiFromPrebaked = false;
				_loadedGiUpToDate = upToDate;
			}
			BindContainer(container);
			GD.Print($"[lgi] {level}: loaded static GI ({container.Quality}, {container.BrickCount} bricks) from {diskPath}");
			return upToDate;
		}
		catch (Exception ex)
		{
			GD.PushWarning($"[lgi] Failed to load '{diskPath}': {ex.Message}");
			Clear(preserveActiveScenario: true);
			return false;
		}
	}

	public static void HotBindIfActive(LevelEntry level, string gdbPath, StaticLightingContainer container)
	{
		string expectedKey = GetScenarioDiskPath(level, gdbPath);
		bool stillActive;
		lock (ActiveScenarioGate)
		{
			stillActive = Enabled && !Engine_BakePolicy.LevelsIgnoreBakes &&
				string.Equals(_activeScenarioKey, expectedKey, StringComparison.OrdinalIgnoreCase);
		}

		if (!stillActive)
		{
			ReleasePayloadArrays(container);
			return;
		}

		lock (ActiveScenarioGate)
		{
			_loadedGiScenarioKey = expectedKey;
			_loadedGiQuality = container.Quality;
			_loadedGiFromPrebaked = false;
			_loadedGiUpToDate = true;
		}

		BindContainer(container);
		if (!Engine_AppRoot.IsTestHost)
		{
			GD.Print($"[lgi] {level}: hot-bound GPU baked GI ({container.Quality}, {container.BrickCount} bricks)");
		}
	}

	public static void Clear(bool preserveActiveScenario = false)
	{
		lock (ActiveScenarioGate)
		{
			_loadedGiScenarioKey = string.Empty;
			if (!preserveActiveScenario)
			{
				_activeScenarioKey = string.Empty;
			}
		}

		StaticLightingContainer? prev = _current;
		_current = null;
		if (prev is not null)
		{
			ReleasePayloadArrays(prev);
			ReleaseRuntimeTextures(prev);
		}

		if (!Engine_AppRoot.IsTestHost)
		{
			ApplyShaderClear();
			Engine_LevelLights.RefreshAllLightScales();
		}
	}

	private static void ReleaseRuntimeTextures(StaticLightingContainer c)
	{
		// Let RefCounted drop the Texture3D wrappers safely once replaced on RenderingServer.
		c.RuntimeIndirectionTex = null;
		c.RuntimeIndoorTex = null;
		c.RuntimeNightTex = null;
		c.RuntimeSkyTex = null;
		c.RuntimeDirTex = null;
		c.RuntimeLightGrid0Tex = null;
		c.RuntimeLightGrid1Tex = null;
	}

	private static void ReleasePayloadArrays(StaticLightingContainer c)
	{
		c.IndirectionRgba8 = Array.Empty<byte>();
		c.IndoorRgb9E5 = Array.Empty<uint>();
		c.NightRgb9E5 = Array.Empty<uint>();
		c.SkyRgb9E5 = Array.Empty<uint>();
		c.DirRgba8 = Array.Empty<byte>();
		c.LightGridIndices = Array.Empty<ushort>();
	}

	public static void EnsureFallbackTexturesBound()
	{
		if (Engine_AppRoot.IsTestHost || OS.GetThreadCallerId() != OS.GetMainThreadId())
		{
			return;
		}

		EnsureFallback3dTextures();
		Engine_BakedLightTable.EnsureFallbackBound();
		if (_current is null)
		{
			ApplyShaderClearOnMainThread();
		}
	}

	public static void UpdateDynamicWeights(LightingFrame frame)
	{
		if (Engine_AppRoot.IsTestHost)
		{
			return;
		}

		bool active = HasActiveVolume;
		float sunFactor = frame.HasSky ? Math.Clamp(frame.SunEnergy / 1.5f, 0.0f, 1.0f) : 0.0f;
		float skyNight = frame.HasSky ? Math.Clamp(1.0f - (sunFactor * 0.95f), 0.0f, 1.0f) : 1.0f;
		float liveOutdoor = Engine_LevelLights.ComputeLiveOutdoorLightRatio();
		float nightWeight = MathF.Max(skyNight, liveOutdoor);
		Vector4 weights = new(1.0f, nightWeight, frame.HasSky ? 1.0f : 0.0f, active ? 1.0f : 0.0f);
		_lastDynamicWeights = weights;
		Vector4 skyTint = frame.HasSky
			? new Vector4(
				frame.AmbientColour[0] * MathF.Max(frame.AmbientEnergy, 0.15f) * 0.65f,
				frame.AmbientColour[1] * MathF.Max(frame.AmbientEnergy, 0.15f) * 0.65f,
				frame.AmbientColour[2] * MathF.Max(frame.AmbientEnergy, 0.15f) * 0.65f,
				1.0f)
			: new Vector4(1.0f, 1.0f, 1.0f, 1.0f);

		if (OS.GetThreadCallerId() == OS.GetMainThreadId())
		{
			RenderingServer.GlobalShaderParameterSet(ParamWeights, weights);
			RenderingServer.GlobalShaderParameterSet(ParamSkyTint, skyTint);
		}
		else
		{
			Callable.From(() =>
			{
				RenderingServer.GlobalShaderParameterSet(ParamWeights, weights);
				RenderingServer.GlobalShaderParameterSet(ParamSkyTint, skyTint);
			}).CallDeferred();
		}
	}

	private static void BindContainer(StaticLightingContainer container)
	{
		if (OS.GetThreadCallerId() == OS.GetMainThreadId())
		{
			BindContainerOnMainThread(container);
		}
		else
		{
			Callable.From(() => BindContainerOnMainThread(container)).CallDeferred();
		}
	}

	private static void BindContainerOnMainThread(StaticLightingContainer container)
	{
		EnsureFallback3dTextures();
		byte[] packedIndirection = PackIndirectionBrickCoords(container.IndirectionRgba8, container.PoolSideBricks);
		container.RuntimeIndirectionTex = CreateTexture3D(container.CellsX, container.CellsY, container.CellsZ, Image.Format.Rgba8, packedIndirection);

		int poolVoxelsEdge = container.PoolSideBricks * BrickDim;
		int totalPoolVoxels = poolVoxelsEdge * poolVoxelsEdge * poolVoxelsEdge;
		byte[] indoorBytes = ExpandPoolToFullGridBytes(container.IndoorRgb9E5, container.BrickCount, container.PoolSideBricks, totalPoolVoxels);
		byte[] nightBytes = ExpandPoolToFullGridBytes(container.NightRgb9E5, container.BrickCount, container.PoolSideBricks, totalPoolVoxels);
		byte[] skyBytes = ExpandPoolToFullGridBytes(container.SkyRgb9E5, container.BrickCount, container.PoolSideBricks, totalPoolVoxels);
		byte[] dirBytes = ExpandPoolBytesToFullGrid(container.DirRgba8, container.BrickCount, container.PoolSideBricks, totalPoolVoxels);

		container.RuntimeIndoorTex = CreateTexture3D(poolVoxelsEdge, poolVoxelsEdge, poolVoxelsEdge, Image.Format.Rgbe9995, indoorBytes);
		container.RuntimeNightTex = CreateTexture3D(poolVoxelsEdge, poolVoxelsEdge, poolVoxelsEdge, Image.Format.Rgbe9995, nightBytes);
		container.RuntimeSkyTex = CreateTexture3D(poolVoxelsEdge, poolVoxelsEdge, poolVoxelsEdge, Image.Format.Rgbe9995, skyBytes);
		container.RuntimeDirTex = CreateTexture3D(poolVoxelsEdge, poolVoxelsEdge, poolVoxelsEdge, Image.Format.Rgba8, dirBytes);

		int lgCells = container.LightGridCellsX * container.LightGridCellsY * container.LightGridCellsZ;
		bool hasLightGrid = lgCells > 0 && container.LightGridIndices.Length >= lgCells * MaxBakedLightsPerCell;
		if (hasLightGrid)
		{
			PackLightGridSlicesRgba16F(
				container.LightGridIndices,
				lgCells,
				container.LightGridHasSecondSlice,
				out byte[] g0Bytes,
				out byte[]? g1Bytes);
			container.RuntimeLightGrid0Tex = CreateTexture3D(
				container.LightGridCellsX, container.LightGridCellsY, container.LightGridCellsZ,
				Image.Format.Rgbah, g0Bytes, bytesPerTexel: 8);
			container.RuntimeLightGrid1Tex = g1Bytes is not null
				? CreateTexture3D(container.LightGridCellsX, container.LightGridCellsY, container.LightGridCellsZ, Image.Format.Rgbah, g1Bytes, bytesPerTexel: 8)
				: _fallback3dRgba16f;
		}
		else
		{
			container.RuntimeLightGrid0Tex = _fallback3dRgba16f;
			container.RuntimeLightGrid1Tex = _fallback3dRgba16f;
		}

		StaticLightingContainer? prev = _current;
		_current = container;
		if (prev is not null && !ReferenceEquals(prev, container))
		{
			ReleasePayloadArrays(prev);
			ReleaseRuntimeTextures(prev);
		}
		ReleasePayloadArrays(container);

		Engine_BakedLightTable.BindBakedContainer(container);
		RenderingServer.GlobalShaderParameterSet(ParamIndirection, container.RuntimeIndirectionTex);
		RenderingServer.GlobalShaderParameterSet(ParamIndoor, container.RuntimeIndoorTex);
		RenderingServer.GlobalShaderParameterSet(ParamNight, container.RuntimeNightTex);
		RenderingServer.GlobalShaderParameterSet(ParamSky, container.RuntimeSkyTex);
		RenderingServer.GlobalShaderParameterSet(ParamDir, container.RuntimeDirTex);
		RenderingServer.GlobalShaderParameterSet(ParamLightGrid0, container.RuntimeLightGrid0Tex!);
		RenderingServer.GlobalShaderParameterSet(ParamLightGrid1, container.RuntimeLightGrid1Tex!);
		_boundLightGridMin = new Vector4(
			container.LightGridMin.X, container.LightGridMin.Y, container.LightGridMin.Z, 7.0f);
		_boundLightGridZoneMask = 3;
		RenderingServer.GlobalShaderParameterSet(ParamLightGridMin, _boundLightGridMin);
		RenderingServer.GlobalShaderParameterSet(ParamLightGridInv, new Vector4(
			1.0f / MathF.Max(container.LightGridSize.X, 1e-4f),
			1.0f / MathF.Max(container.LightGridSize.Y, 1e-4f),
			1.0f / MathF.Max(container.LightGridSize.Z, 1e-4f),
			0.0f));
		Vector4 lightGridDims = new(
			container.LightGridCellsX,
			container.LightGridCellsY,
			container.LightGridCellsZ,
			!hasLightGrid ? 0.0f : (container.LightGridHasSecondSlice ? 2.0f : 1.0f));
		_boundLightGridDims = lightGridDims;
		_lightGridActive = hasLightGrid;
		RenderingServer.GlobalShaderParameterSet(ParamLightGridDims, lightGridDims);
		RenderingServer.GlobalShaderParameterSet(ParamBoundsMin, new Vector4(container.BoundsMin.X, container.BoundsMin.Y, container.BoundsMin.Z, BrickDim));
		float invPoolVoxelsEdge = 1.0f / MathF.Max(poolVoxelsEdge, 4);
		RenderingServer.GlobalShaderParameterSet(ParamBoundsInv, new Vector4(
			1.0f / MathF.Max(container.BoundsSize.X, 1e-4f),
			1.0f / MathF.Max(container.BoundsSize.Y, 1e-4f),
			1.0f / MathF.Max(container.BoundsSize.Z, 1e-4f),
			invPoolVoxelsEdge));
		RenderingServer.GlobalShaderParameterSet(ParamGrid, new Vector4(
			container.CellsX, container.CellsY, container.CellsZ, container.PoolSideBricks));
		Vector4 initialWeights = new(1.0f, 1.0f, container.HasSky ? 1.0f : 0.0f, 1.0f);
		_lastDynamicWeights = initialWeights;
		RenderingServer.GlobalShaderParameterSet(ParamWeights, initialWeights);

		Engine_LevelLights.RefreshAllLightScales();
	}

	private static byte[] ExpandPoolToFullGridBytes(uint[] srcWords, int brickCount, int poolSide, int totalVoxels)
	{
		byte[] dst = new byte[totalVoxels * 4];
		ReadOnlySpan<byte> srcBytes = MemoryMarshal.AsBytes(srcWords.AsSpan());
		CopyBricksToPool(srcBytes, dst, brickCount, poolSide);
		return dst;
	}

	private static byte[] ExpandPoolBytesToFullGrid(byte[] srcBytes, int brickCount, int poolSide, int totalVoxels)
	{
		byte[] dst = new byte[totalVoxels * 4];
		CopyBricksToPool(srcBytes, dst, brickCount, poolSide);
		return dst;
	}

	/// <summary>
	/// Pre-unpacks linear brick indices stored in <c>IndirectionRgba8</c> into explicit
	/// 3D brick grid coordinates <c>(bx, by, bz, alpha)</c> so <c>fable_sample_baked_gi_ao</c>
	/// avoids per-pixel 32-bit uint div/mod operations on the GPU.
	/// </summary>
	public static byte[] PackIndirectionBrickCoords(ReadOnlySpan<byte> linearIndirection, int poolSideBricks)
	{
		byte[] packed = new byte[linearIndirection.Length];
		if (poolSideBricks <= 0 || linearIndirection.Length < 4)
		{
			linearIndirection.CopyTo(packed);
			return packed;
		}
		uint side = (uint)poolSideBricks;
		int len = linearIndirection.Length & ~3;
		for (int i = 0; i < len; i += 4)
		{
			byte a = linearIndirection[i + 3];
			if (a == 0)
			{
				continue;
			}
			uint brickIdx = (uint)linearIndirection[i]
				| ((uint)linearIndirection[i + 1] << 8)
				| ((uint)linearIndirection[i + 2] << 16);
			uint bx = brickIdx % side;
			uint rem = brickIdx / side;
			uint by = rem % side;
			uint bz = rem / side;
			packed[i] = (byte)Math.Min(bx, 255u);
			packed[i + 1] = (byte)Math.Min(by, 255u);
			packed[i + 2] = (byte)Math.Min(bz, 255u);
			packed[i + 3] = a;
		}
		return packed;
	}

	private static void CopyBricksToPool(ReadOnlySpan<byte> src, byte[] dst, int brickCount, int poolSide)
	{
		int texWidth = poolSide * BrickDim;
		int sliceSize = texWidth * texWidth;
		for (int b = 0; b < brickCount; b++)
		{
			int bx = b % poolSide;
			int rem = b / poolSide;
			int by = rem % poolSide;
			int bz = rem / poolSide;

			int srcBrickBase = b * BrickVoxels * 4;
			for (int pz = 0; pz < BrickDim; pz++)
			{
				int z = (bz * BrickDim) + pz;
				for (int py = 0; py < BrickDim; py++)
				{
					int y = (by * BrickDim) + py;
					int dstRowByte = ((z * sliceSize) + (y * texWidth) + (bx * BrickDim)) * 4;
					int srcRowByte = srcBrickBase + (((pz * BrickDim) + py) * BrickDim * 4);
					src.Slice(srcRowByte, BrickDim * 4).CopyTo(dst.AsSpan(dstRowByte, BrickDim * 4));
				}
			}
		}
	}

	private static void PackLightGridSlicesRgba16F(
		ushort[] indices,
		int cellCount,
		bool includeSecondSlice,
		out byte[] slice0Bytes,
		out byte[]? slice1Bytes)
	{
		slice0Bytes = new byte[cellCount * 8];
		Span<ushort> dst0 = MemoryMarshal.Cast<byte, ushort>(slice0Bytes.AsSpan());
		slice1Bytes = includeSecondSlice ? new byte[cellCount * 8] : null;
		Span<ushort> dst1 = slice1Bytes is not null ? MemoryMarshal.Cast<byte, ushort>(slice1Bytes.AsSpan()) : Span<ushort>.Empty;

		for (int i = 0; i < cellCount; i++)
		{
			int s = i * MaxBakedLightsPerCell;
			int d = i * 4;
			dst0[d + 0] = BitConverter.HalfToUInt16Bits((Half)indices[s + 0]);
			dst0[d + 1] = BitConverter.HalfToUInt16Bits((Half)indices[s + 1]);
			dst0[d + 2] = BitConverter.HalfToUInt16Bits((Half)indices[s + 2]);
			dst0[d + 3] = BitConverter.HalfToUInt16Bits((Half)indices[s + 3]);

			if (includeSecondSlice)
			{
				dst1[d + 0] = BitConverter.HalfToUInt16Bits((Half)indices[s + 4]);
				dst1[d + 1] = BitConverter.HalfToUInt16Bits((Half)indices[s + 5]);
				dst1[d + 2] = BitConverter.HalfToUInt16Bits((Half)indices[s + 6]);
				dst1[d + 3] = BitConverter.HalfToUInt16Bits((Half)indices[s + 7]);
			}
		}
	}

	private static ImageTexture3D CreateTexture3D(int w, int h, int d, Image.Format fmt, byte[] bytes, int bytesPerTexel = 4)
	{
		var slices = new Godot.Collections.Array<Image>();
		int sliceBytes = w * h * bytesPerTexel;
		for (int z = 0; z < d; z++)
		{
			byte[] sliceData = new byte[sliceBytes];
			Buffer.BlockCopy(bytes, z * sliceBytes, sliceData, 0, sliceBytes);
			slices.Add(Image.CreateFromData(w, h, false, fmt, sliceData));
		}

		var tex = new ImageTexture3D();
		tex.Create(fmt, w, h, d, false, slices);
		return tex;
	}

	private static void EnsureFallback3dTextures()
	{
		if (_fallback3dRgba8 is null)
		{
			_fallback3dRgba8 = CreateTexture3D(1, 1, 1, Image.Format.Rgba8, new byte[] { 0, 0, 0, 0 });
		}
		if (_fallback3dRgbe is null)
		{
			_fallback3dRgbe = CreateTexture3D(1, 1, 1, Image.Format.Rgbe9995, new byte[] { 0, 0, 0, 0 });
		}
		if (_fallback3dRgba16f is null)
		{
			_fallback3dRgba16f = CreateTexture3D(1, 1, 1, Image.Format.Rgbah, new byte[8], bytesPerTexel: 8);
		}
	}

	private static void ApplyShaderClear()
	{
		Engine_BakedLightTable.BindBakedContainer(null);
		if (OS.GetThreadCallerId() == OS.GetMainThreadId())
		{
			ApplyShaderClearOnMainThread();
		}
		else
		{
			Callable.From(ApplyShaderClearOnMainThread).CallDeferred();
		}
	}

	/// <summary>
	/// Publishes whether the baked spatial light grid has any live non-zero slots so shaders
	/// early-out uniformly in <c>fable_baked_grid_fetch_cell</c> when <c>active == false</c>.
	/// </summary>
	public static void SetBakedLightGridActive(bool active, int activeZoneMask = 3)
	{
		if (Refii.Core.Engine_AppRoot.IsTestHost || _boundLightGridDims.W <= 0.5f)
		{
			return;
		}

		int clampedMask = activeZoneMask & 3;
		bool activeChanged = _lightGridActive != active;
		bool zoneChanged = _boundLightGridZoneMask != clampedMask;
		if (!activeChanged && !zoneChanged)
		{
			return;
		}

		_lightGridActive = active;
		_boundLightGridZoneMask = clampedMask;
		Vector4 publishedDims = active
			? _boundLightGridDims
			: new Vector4(_boundLightGridDims.X, _boundLightGridDims.Y, _boundLightGridDims.Z, 0.0f);
		Vector4 publishedMin = new(
			_boundLightGridMin.X,
			_boundLightGridMin.Y,
			_boundLightGridMin.Z,
			4.0f + clampedMask);
		if (OS.GetThreadCallerId() == OS.GetMainThreadId())
		{
			if (activeChanged)
			{
				RenderingServer.GlobalShaderParameterSet(ParamLightGridDims, publishedDims);
			}
			if (zoneChanged)
			{
				RenderingServer.GlobalShaderParameterSet(ParamLightGridMin, publishedMin);
			}
		}
		else
		{
			Callable.From(() =>
			{
				if (activeChanged)
				{
					RenderingServer.GlobalShaderParameterSet(ParamLightGridDims, publishedDims);
				}
				if (zoneChanged)
				{
					RenderingServer.GlobalShaderParameterSet(ParamLightGridMin, publishedMin);
				}
			}).CallDeferred();
		}
	}

	private static void ApplyShaderClearOnMainThread()
	{
		EnsureFallback3dTextures();
		Engine_BakedLightTable.EnsureFallbackBound();
		_boundLightGridMin = Vector4.Zero;
		_boundLightGridDims = Vector4.Zero;
		_lightGridActive = false;
		_boundLightGridZoneMask = 3;
		RenderingServer.GlobalShaderParameterSet(ParamIndirection, _fallback3dRgba8!);
		RenderingServer.GlobalShaderParameterSet(ParamIndoor, _fallback3dRgbe!);
		RenderingServer.GlobalShaderParameterSet(ParamNight, _fallback3dRgbe!);
		RenderingServer.GlobalShaderParameterSet(ParamSky, _fallback3dRgbe!);
		RenderingServer.GlobalShaderParameterSet(ParamDir, _fallback3dRgba8!);
		RenderingServer.GlobalShaderParameterSet(ParamLightGrid0, _fallback3dRgba16f!);
		RenderingServer.GlobalShaderParameterSet(ParamLightGrid1, _fallback3dRgba16f!);
		RenderingServer.GlobalShaderParameterSet(ParamLightGridMin, Vector4.Zero);
		RenderingServer.GlobalShaderParameterSet(ParamLightGridInv, Vector4.Zero);
		RenderingServer.GlobalShaderParameterSet(ParamLightGridDims, Vector4.Zero);
		RenderingServer.GlobalShaderParameterSet(ParamWeights, Vector4.Zero);
	}
}
