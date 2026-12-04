using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using Godot;
using Refii.Core;

namespace Refii.Level;

/// <summary>
/// Occlusion culling from the buildings' own walls (<c>occlusion_culling</c>: off, on, or auto),
/// and the occlusion buffer's own settings. Auto keeps building occluders but turns the viewport's
/// occlusion culling on only while an occluder stands within <c>occlusion_auto_metres</c> of the camera.
/// </summary>
public static class Engine_BuildingOccluders
{
	/// <summary>The shared refii.toml setting: "false", "true" or "auto".</summary>
	public const string Key = "occlusion_culling";

	/// <summary>Auto's switch-on distance in metres.</summary>
	public const string MetresKey = "occlusion_auto_metres";

	/// <summary>Godot's rendering/occlusion_culling/occlusion_rays_per_thread.</summary>
	public const string RaysKey = "occlusion_rays_per_thread";

	/// <summary>Godot's rendering/occlusion_culling/bvh_build_quality: 0 low, 1 medium, 2 high.</summary>
	public const string BuildQualityKey = "occlusion_bvh_quality";

	public const float DefaultMetres = 50f;
	public const int DefaultRays = 512;
	public const int DefaultBuildQuality = 2;

	/// <summary>Auto switches off past this many times its switch-on distance.</summary>
	public const float OffFactor = 1.5f;

	/// <summary>Seconds between auto's distance checks.</summary>
	private const double CheckSeconds = 0.25;

	public enum Mode
	{
		Off,
		On,
		Auto,
	}

	private sealed record Settings(Mode Mode, float Metres, int Rays, int BuildQuality);

	private static readonly Lazy<Settings> Read = new(() =>
	{
		try
		{
			IReadOnlyDictionary<string, string> values = Engine_RefiiConfig.Read(out _);
			return new Settings(ModeFor(values), Metres(values), Rays(values), BuildQuality(values));
		}
		catch (Exception)
		{
			return new Settings(Mode.Off, DefaultMetres, DefaultRays, DefaultBuildQuality);
		}
	});

	internal enum OccluderKind
	{
		None,
		ArchitectureMesh,
		ConservativeBoxOrSlabs,
	}

	private sealed record PendingTerrainMesh(Vector3[] Vertices, int[] Indices);

	/// <summary>World-space edge length of each merged static Embree occluder chunk (metres).</summary>
	public const float ChunkSizeMetres = 64f;

	public readonly record struct OccluderChunkKey(int ChunkX, int ChunkZ, uint LayerHash);

	public readonly record struct MergedChunkData(
		OccluderChunkKey Key,
		Vector3[] Vertices,
		int[] Triangles,
		Aabb WorldBounds);

	/// <summary>
	/// Stages prop and terrain occluders into 64 m × 64 m world-space spatial buckets (with
	/// toggleable non-AlwaysOn layer isolation) so Godot Embree builds one merged BVH per chunk
	/// on region settle instead of churning per-prop child nodes during streaming.
	/// </summary>
	public sealed class StaticOccluderChunkBuilder
	{
		private sealed class Bucket
		{
			public readonly List<Vector3> Vertices = new();
			public readonly List<int> Triangles = new();
			public Aabb WorldBounds;
			public bool HasBounds;
			public bool Dirty;
		}

		private static readonly Vector3[] BoxCorners =
		{
			new(0f, 0f, 0f), new(1f, 0f, 0f), new(1f, 1f, 0f), new(0f, 1f, 0f),
			new(0f, 0f, 1f), new(1f, 0f, 1f), new(1f, 1f, 1f), new(0f, 1f, 1f),
		};

		private static readonly int[] BoxTriangleIndices =
		{
			0, 2, 1, 0, 3, 2,
			4, 5, 6, 4, 6, 7,
			0, 1, 5, 0, 5, 4,
			3, 7, 6, 3, 6, 2,
			0, 4, 7, 0, 7, 3,
			1, 2, 6, 1, 6, 5,
		};

		private readonly float _chunkSize;
		private readonly Dictionary<OccluderChunkKey, Bucket> _buckets = new();

		public StaticOccluderChunkBuilder(float chunkSizeMetres = ChunkSizeMetres) =>
			_chunkSize = MathF.Max(8f, chunkSizeMetres);

		public int ChunkCount => _buckets.Count;

		public bool HasDirtyChunks
		{
			get
			{
				foreach (Bucket bucket in _buckets.Values)
				{
					if (bucket.Dirty)
					{
						return true;
					}
				}
				return false;
			}
		}

		public void Clear() => _buckets.Clear();

		public void AddBox(Aabb localBox, Transform3D worldTransform, uint layerHash = 0u)
		{
			Vector3 pos = localBox.Position;
			Vector3 size = localBox.Size;
			if (size.X <= 0f || size.Y <= 0f || size.Z <= 0f)
			{
				return;
			}

			var corners = new Vector3[8];
			for (int i = 0; i < 8; i++)
			{
				corners[i] = pos + (BoxCorners[i] * size);
			}

			AddTriangles(corners, BoxTriangleIndices, worldTransform, layerHash);
		}

		public void AddTriangles(
			Vector3[] localVertices,
			int[] localTriangles,
			Transform3D worldTransform,
			uint layerHash = 0u)
		{
			if (localVertices.Length < 3 || localTriangles.Length < 3)
			{
				return;
			}

			bool flipWinding = worldTransform.Basis.Determinant() < 0f;
			for (int t = 0; t + 2 < localTriangles.Length; t += 3)
			{
				int i0 = localTriangles[t];
				int i1 = localTriangles[t + 1];
				int i2 = localTriangles[t + 2];
				if ((uint)i0 >= (uint)localVertices.Length ||
					(uint)i1 >= (uint)localVertices.Length ||
					(uint)i2 >= (uint)localVertices.Length)
				{
					continue;
				}

				Vector3 v0 = worldTransform * localVertices[i0];
				Vector3 v1 = worldTransform * localVertices[i1];
				Vector3 v2 = worldTransform * localVertices[i2];
				Vector3 center = (v0 + v1 + v2) * (1f / 3f);
				int cx = Mathf.FloorToInt(center.X / _chunkSize);
				int cz = Mathf.FloorToInt(center.Z / _chunkSize);
				var key = new OccluderChunkKey(cx, cz, layerHash);

				if (!_buckets.TryGetValue(key, out Bucket? bucket))
				{
					bucket = new Bucket();
					_buckets[key] = bucket;
				}

				int vBase = bucket.Vertices.Count;
				bucket.Vertices.Add(v0);
				bucket.Vertices.Add(v1);
				bucket.Vertices.Add(v2);
				bucket.Triangles.Add(vBase);
				if (flipWinding)
				{
					bucket.Triangles.Add(vBase + 2);
					bucket.Triangles.Add(vBase + 1);
				}
				else
				{
					bucket.Triangles.Add(vBase + 1);
					bucket.Triangles.Add(vBase + 2);
				}

				Aabb triBox = new Aabb(v0, Vector3.Zero).Expand(v1).Expand(v2);
				if (!bucket.HasBounds)
				{
					bucket.WorldBounds = triBox;
					bucket.HasBounds = true;
				}
				else
				{
					bucket.WorldBounds = bucket.WorldBounds.Merge(triBox);
				}

				bucket.Dirty = true;
			}
		}

		public List<MergedChunkData> BuildDirtyChunks()
		{
			var result = new List<MergedChunkData>();
			foreach (KeyValuePair<OccluderChunkKey, Bucket> pair in _buckets)
			{
				Bucket bucket = pair.Value;
				if (!bucket.Dirty || bucket.Triangles.Count < 3)
				{
					bucket.Dirty = false;
					continue;
				}

				bucket.Dirty = false;
				result.Add(new MergedChunkData(
					pair.Key,
					bucket.Vertices.ToArray(),
					bucket.Triangles.ToArray(),
					bucket.WorldBounds));
			}

			return result;
		}
	}

	private sealed class CachedOccluderShape
	{
		public readonly OccluderKind Kind;
		public Aabb[]? InscribedBoxes;
		public List<(Vector3[] Vertices, int[] Triangles, int SurfaceIndex)>? PreparedSurfaces;
		public List<(Vector3[] Vertices, int[] Triangles)>? SimplifiedSurfaces;
		public int TriangleCount;

		public CachedOccluderShape(OccluderKind kind) => Kind = kind;
	}

	private sealed record QueueItem(
		GeometryInstance3D Instance,
		Mesh Mesh,
		IReadOnlyList<Transform3D>? Placements,
		OccluderKind Kind,
		uint LayerHash,
		bool TrackForAuto,
		bool IsTerrain);

	private static readonly ConditionalWeakTable<Mesh, CachedOccluderShape> ShapeCache = new();
	private static readonly ConditionalWeakTable<Mesh, PendingTerrainMesh> PendingTerrain = new();
	private static readonly Queue<QueueItem> PendingArchitecture = new();
	private static readonly Queue<QueueItem> PendingOther = new();
	private static readonly List<(Node3D? Owner, Aabb[] Boxes)> PlacedBoxes = new();
	private static readonly StaticOccluderChunkBuilder ChunkBuilder = new(ChunkSizeMetres);
	private static readonly Dictionary<OccluderChunkKey, (OccluderInstance3D Node, Aabb Bounds)> MergedChunkNodes = new();
	private static readonly HashSet<uint> HiddenOccluderLayers = new();

	/// <summary>Main-thread time per frame for staging occluders before the settle commit.</summary>
	private const double BudgetMs = 1.5;

	private const double CoarseFlushSeconds = 1.0;

	private static bool? _enabled;
	private static Viewport? _viewport;
	private static Node3D? _chunkRoot;
	private static bool _active;
	private static bool _tuned;
	private static long _lastCheck;
	private static long _lastChunkFlush;

	/// <summary>Manual runtime override (e.g. debug server A/B testing); null lets Auto/Config decide.</summary>
	public static bool? ManualOverride { get; set; }

	/// <summary>Maximum simplified triangles per architectural surface before falling back to inscribed boxes.</summary>
	public const int MaxSurfaceOccluderTriangles = 180;

	/// <summary>Dedicated triangle budget for static architecture (drained before props/terrain).</summary>
	public const long MaxArchitectureOccluderTriangles = 64_000;

	/// <summary>Safety triangle reserve strictly for 12-triangle fallback inscribed boxes so no building is dropped.</summary>
	public const long FallbackBoxReserveTriangles = 4_000;

	/// <summary>
	/// Builds a conservative inset 12-triangle occluder box for a building whose full simplified surface
	/// would overflow <see cref="MaxArchitectureOccluderTriangles"/>. Returns null for tiny props. Pure.
	/// </summary>
	internal static Aabb? TryBuildFallbackInscribedBox(Aabb localBounds)
	{
		Vector3 size = localBounds.Size;
		if (size.X <= 0.3f || size.Y <= 0.3f || size.Z <= 0.3f)
		{
			return null;
		}

		// Inset each axis conservatively by 15 cm (or 15% of thickness for thin walls) so it never pokes outside.
		var inset = new Vector3(
			MathF.Min(0.15f, size.X * 0.15f),
			MathF.Min(0.15f, size.Y * 0.15f),
			MathF.Min(0.15f, size.Z * 0.15f));
		Vector3 innerSize = size - inset * 2f;
		if (innerSize.X < 0.25f || innerSize.Y < 0.25f || innerSize.Z < 0.25f)
		{
			return null;
		}

		int majorAxes = (innerSize.X >= 1.5f ? 1 : 0) + (innerSize.Y >= 1.5f ? 1 : 0) + (innerSize.Z >= 1.5f ? 1 : 0);
		if (majorAxes < 2 && (innerSize.X < 0.8f || innerSize.Y < 0.8f || innerSize.Z < 0.8f))
		{
			return null;
		}

		return new Aabb(localBounds.Position + inset, innerSize);
	}

	/// <summary>Dedicated triangle budget for high-relief terrain chunks.</summary>
	public const long MaxTerrainOccluderTriangles = 16_000;

	/// <summary>Combined region-wide Embree static triangle budget so CPU occlusion stays well under 1 ms.</summary>
	public const long MaxRegionOccluderTriangles = MaxArchitectureOccluderTriangles + MaxTerrainOccluderTriangles;

	/// <summary>Transforms region-local chunk bounds into true global world space (handling mirrored region roots). Pure.</summary>
	public static Aabb TransformBoundsToWorld(Aabb localBounds, Transform3D worldTransform) =>
		worldTransform * localBounds;

	/// <summary>Whether Auto or On mode currently activates occlusion culling on the viewports.</summary>
	internal static bool IsActive => !Auto || _active;

	/// <summary>Occluders staged, triangles merged, and active spatial chunk count for telemetry.</summary>
	public static int Placed;
	public static long Triangles;
	public static long ArchitectureTriangles;
	public static long TerrainTriangles;
	public static int DroppedByBudget;
	public static float NearestOccluderMetres = float.PositiveInfinity;
	public static int MergedChunkCount;

	/// <summary>A setting's mode: true, 1 or on is on; auto is auto; anything else off. Pure.</summary>
	public static Mode Parse(string? value)
	{
		string text = (value ?? string.Empty).Trim().Trim('"').ToLowerInvariant();
		return text switch
		{
			"true" or "1" or "on" => Mode.On,
			"auto" => Mode.Auto,
			_ => Mode.Off,
		};
	}

	/// <summary>The mode resolved from config values on any platform: auto when unset, else off, on, or auto. Pure.</summary>
	public static Mode ModeFor(IReadOnlyDictionary<string, string> values)
	{
		if (!values.TryGetValue(Key, out string? mode) || string.IsNullOrWhiteSpace(mode))
		{
			return Mode.Auto;
		}

		return Parse(mode);
	}

	/// <summary>Whether auto wants culling on, given its state now and the nearest occluder. Pure.</summary>
	public static bool Decide(bool active, float nearestMetres, float onMetres) =>
		active ? nearestMetres <= onMetres * OffFactor : nearestMetres <= onMetres;

	/// <summary>Distance from a point to a box; 0 inside it. Pure.</summary>
	public static float Distance(Aabb box, Vector3 point) =>
		point.Clamp(box.Position, box.End).DistanceTo(point);

	/// <summary>The auto distance as set, clamped to 5..500 m. Pure.</summary>
	public static float Metres(IReadOnlyDictionary<string, string> values)
	{
		string raw = Engine_RefiiConfig.String(values, MetresKey, string.Empty);
		return float.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out float m) && float.IsFinite(m)
			? Math.Clamp(m, 5f, 500f)
			: DefaultMetres;
	}

	/// <summary>The rays per worker thread as set, at least 32. Pure.</summary>
	public static int Rays(IReadOnlyDictionary<string, string> values) =>
		Math.Max(32, Int(values, RaysKey, DefaultRays));

	/// <summary>The BVH build quality as set, 0..2. Pure.</summary>
	public static int BuildQuality(IReadOnlyDictionary<string, string> values) =>
		Math.Clamp(Int(values, BuildQualityKey, DefaultBuildQuality), 0, 2);

	private static int Int(IReadOnlyDictionary<string, string> values, string key, int fallback) =>
		int.TryParse(Engine_RefiiConfig.String(values, key, string.Empty), NumberStyles.Integer,
			CultureInfo.InvariantCulture, out int v) ? v : fallback;

	/// <summary>The mode for this run, read once at the first use.</summary>
	public static Mode Current => Read.Value.Mode;

	/// <summary>Whether occluders are built at all (on or auto).</summary>
	public static bool Builds => Current != Mode.Off;

	/// <summary>Whether auto decides the viewport's switch.</summary>
	public static bool Auto => Current == Mode.Auto;

	/// <summary>The launch setting; read once.</summary>
	public static bool Enabled => _enabled ??= Builds;

	/// <summary>True while queued building occluders still await placement.</summary>
	internal static bool HasPending => PendingArchitecture.Count > 0 || PendingOther.Count > 0;

	/// <summary>Pumps distance-based auto occlusion culling even after prop streaming has settled.</summary>
	public static void TickAuto() => Tick();

	internal const int MinSimplifyTriangles = 120;
	internal const float TerrainMinReliefMetres = 3.0f;
	internal const float MinMicroSurfaceDiagonal = 1.5f;
	private const int VoxelGridSize = 8;

	private static readonly string[] NonOccluderTokens =
	{
		"water", "glass", "windowpane", "fx_", "particle", "decal",
		"cloth", "banner", "flag", "lantern", "lamp", "torch", "candle",
		"rope", "chain", "grate", "railing", "ladder", "sign", "ivy",
		"vine", "shrub", "bush", "fern", "grass", "flower",
	};

	/// <summary>
	/// Classifies a rigid prop into architectural border-locked mesh occluder,
	/// conservative inscribed box/slab occluder, or none. Pure managed.
	/// </summary>
	internal static OccluderKind ClassifyProp(
		string? modelPath,
		Aabb localAabb,
		Transform3D instanceTransform,
		bool isFoliage,
		bool swaysInWind)
	{
		if (isFoliage || swaysInWind)
		{
			return OccluderKind.None;
		}

		string path = modelPath ?? string.Empty;
		if (Engine_PropStreamer.IsInteriorMeshPath(path))
		{
			return OccluderKind.None;
		}

		Vector3 absScale = new(
			instanceTransform.Basis.Column0.Length(),
			instanceTransform.Basis.Column1.Length(),
			instanceTransform.Basis.Column2.Length());
		Vector3 worldSize = localAabb.Size * absScale;
		float maxExtent = MathF.Max(worldSize.X, MathF.Max(worldSize.Y, worldSize.Z));
		if (!float.IsFinite(maxExtent) || maxExtent < 2.5f)
		{
			return OccluderKind.None;
		}

		if (Engine_PropStreamer.IsBuildingPath(path, maxExtent))
		{
			return OccluderKind.ArchitectureMesh;
		}

		string lower = path.Replace('\\', '/').ToLowerInvariant();
		foreach (string token in NonOccluderTokens)
		{
			if (lower.Contains(token, StringComparison.Ordinal))
			{
				return OccluderKind.None;
			}
		}

		return OccluderKind.ConservativeBoxOrSlabs;
	}

	/// <summary>
	/// Builds up to <paramref name="maxBoxes"/> strictly inscribed local-space AABBs inside an
	/// opaque triangle mesh using an 8x8x8 3-axis parity occupancy grid (plus open-bottom support),
	/// greedy max-volume cuboid extraction, and inward margin shrinking so windows/arches/openings
	/// are never sealed. Pure managed, zero native Godot calls.
	/// </summary>
	internal static Aabb[] BuildConservativeInscribedBoxes(
		Vector3[] weldedVertices,
		int[] weldedTriangles,
		int maxBoxes = 3)
	{
		if (weldedVertices.Length < 4 || weldedTriangles.Length < 12 || maxBoxes <= 0)
		{
			return Array.Empty<Aabb>();
		}

		Vector3 min = weldedVertices[0];
		Vector3 max = weldedVertices[0];
		for (int i = 1; i < weldedVertices.Length; i++)
		{
			min = min.Min(weldedVertices[i]);
			max = max.Max(weldedVertices[i]);
		}

		Vector3 size = max - min;
		if (size.X < 0.35f || size.Y < 0.35f || size.Z < 0.35f ||
			!size.IsFinite())
		{
			return Array.Empty<Aabb>();
		}

		const int n = VoxelGridSize;
		Vector3 step = size / n;
		float padX = step.X * 0.1f;
		float padY = step.Y * 0.1f;
		float padZ = step.Z * 0.1f;
		float jitterY = step.Y * 0.00713f;
		float jitterZ = step.Z * 0.00917f;
		float jitterX = step.X * 0.00829f;

		var hitsX = new List<float>(8);
		var hitsY = new List<float>(8);
		var hitsZ = new List<float>(8);

		bool[,,] solidX = new bool[n, n, n];
		bool[,,] solidZ = new bool[n, n, n];
		bool[,] closedX = new bool[n, n];
		bool[,] closedZ = new bool[n, n];

		for (int gy = 0; gy < n; gy++)
		{
			float py = min.Y + ((gy + 0.5f) * step.Y) + jitterY;
			for (int gz = 0; gz < n; gz++)
			{
				float pz = min.Z + ((gz + 0.5f) * step.Z) + jitterZ;
				hitsX.Clear();
				CollectAxisHits(weldedVertices, weldedTriangles, axis: 0, py, pz, hitsX);
				if (hitsX.Count >= 2 && (hitsX.Count & 1) == 0)
				{
					hitsX.Sort();
					closedX[gy, gz] = true;
					for (int gx = 0; gx < n; gx++)
					{
						float u0 = min.X + (gx * step.X) + padX;
						float u1 = min.X + ((gx + 1) * step.X) - padX;
						solidX[gx, gy, gz] = IntervalContains(hitsX, u0, u1);
					}
				}
			}
		}

		for (int gx = 0; gx < n; gx++)
		{
			float px = min.X + ((gx + 0.5f) * step.X) + jitterX;
			for (int gy = 0; gy < n; gy++)
			{
				float py = min.Y + ((gy + 0.5f) * step.Y) + jitterY;
				hitsZ.Clear();
				CollectAxisHits(weldedVertices, weldedTriangles, axis: 2, px, py, hitsZ);
				if (hitsZ.Count >= 2 && (hitsZ.Count & 1) == 0)
				{
					hitsZ.Sort();
					closedZ[gx, gy] = true;
					for (int gz = 0; gz < n; gz++)
					{
						float u0 = min.Z + (gz * step.Z) + padZ;
						float u1 = min.Z + ((gz + 1) * step.Z) - padZ;
						solidZ[gx, gy, gz] = IntervalContains(hitsZ, u0, u1);
					}
				}
			}
		}

		byte[,] zBits = new byte[n, n];
		for (int gx = 0; gx < n; gx++)
		{
			float px = min.X + ((gx + 0.5f) * step.X) + jitterX;
			for (int gz = 0; gz < n; gz++)
			{
				float pz = min.Z + ((gz + 0.5f) * step.Z) + jitterZ;
				hitsY.Clear();
				CollectAxisHits(weldedVertices, weldedTriangles, axis: 1, pz, px, hitsY);
				if (hitsY.Count == 0)
				{
					continue;
				}

				hitsY.Sort();
				bool evenY = (hitsY.Count & 1) == 0;
				bool openBottomTopCap = hitsY.Count == 1;
				if (!evenY && !openBottomTopCap)
				{
					continue;
				}

				byte colMask = 0;
				for (int gy = 0; gy < n; gy++)
				{
					if (!solidX[gx, gy, gz] || !solidZ[gx, gy, gz] ||
						!closedX[gy, gz] || !closedZ[gx, gy])
					{
						continue;
					}

					float y0 = min.Y + (gy * step.Y) + padY;
					float y1 = min.Y + ((gy + 1) * step.Y) - padY;
					bool insideY = evenY
						? IntervalContains(hitsY, y0, y1)
						: (y1 <= hitsY[0] && y0 >= min.Y - 1e-4f);
					if (insideY)
					{
						colMask |= (byte)(1 << gy);
					}
				}

				// Transpose into zBits[gx, gy] so bit gz represents z.
				for (int gy = 0; gy < n; gy++)
				{
					if ((colMask & (1 << gy)) != 0)
					{
						zBits[gx, gy] |= (byte)(1 << gz);
					}
				}
			}
		}

		var result = new List<Aabb>(maxBoxes);
		byte[] rowY = new byte[n];
		for (int b = 0; b < maxBoxes; b++)
		{
			float bestVol = 0f;
			Aabb bestBox = default;
			int bx0 = 0, bx1 = -1, by0 = 0, by1 = -1, bz0 = 0, bz1 = -1;

			for (int x0 = 0; x0 < n; x0++)
			{
				for (int y = 0; y < n; y++)
				{
					rowY[y] = zBits[x0, y];
				}

				for (int x1 = x0; x1 < n; x1++)
				{
					if (x1 > x0)
					{
						for (int y = 0; y < n; y++)
						{
							rowY[y] &= zBits[x1, y];
						}
					}

					float sx = (x1 - x0 + 1) * step.X;
					if (sx < 0.35f)
					{
						continue;
					}

					for (int y0 = 0; y0 < n; y0++)
					{
						byte mask = 0xFF;
						for (int y1 = y0; y1 < n; y1++)
						{
							mask &= rowY[y1];
							if (mask == 0)
							{
								break;
							}

							float sy = (y1 - y0 + 1) * step.Y;
							if (sy < 0.35f)
							{
								continue;
							}

							if (!TryLongestRun(mask, out int z0, out int z1))
							{
								continue;
							}

							float sz = (z1 - z0 + 1) * step.Z;
							if (!TryShrinkInscribed(
								min, step, x0, x1, y0, y1, z0, z1, out Aabb candidate, out float vol))
							{
								continue;
							}

							if (vol > bestVol)
							{
								bestVol = vol;
								bestBox = candidate;
								bx0 = x0;
								bx1 = x1;
								by0 = y0;
								by1 = y1;
								bz0 = z0;
								bz1 = z1;
							}
						}
					}
				}
			}

			if (bestVol <= 0f || bx1 < bx0)
			{
				break;
			}

			result.Add(bestBox);
			byte clearMask = 0;
			for (int z = bz0; z <= bz1; z++)
			{
				clearMask |= (byte)(1 << z);
			}
			clearMask = (byte)~clearMask;
			for (int x = bx0; x <= bx1; x++)
			{
				for (int y = by0; y <= by1; y++)
				{
					zBits[x, y] &= clearMask;
				}
			}
		}

		return result.ToArray();
	}

	private static void CollectAxisHits(
		Vector3[] vertices,
		int[] triangles,
		int axis,
		float pV,
		float pW,
		List<float> hits)
	{
		for (int t = 0; t + 2 < triangles.Length; t += 3)
		{
			Vector3 a = vertices[triangles[t]];
			Vector3 b = vertices[triangles[t + 1]];
			Vector3 c = vertices[triangles[t + 2]];

			float aU, aV, aW, bU, bV, bW, cU, cV, cW;
			if (axis == 0)
			{
				aU = a.X; aV = a.Y; aW = a.Z;
				bU = b.X; bV = b.Y; bW = b.Z;
				cU = c.X; cV = c.Y; cW = c.Z;
			}
			else if (axis == 1)
			{
				// (V, W) = (Z, X)
				aU = a.Y; aV = a.Z; aW = a.X;
				bU = b.Y; bV = b.Z; bW = b.X;
				cU = c.Y; cV = c.Z; cW = c.X;
			}
			else
			{
				// (V, W) = (X, Y)
				aU = a.Z; aV = a.X; aW = a.Y;
				bU = b.Z; bV = b.X; bW = b.Y;
				cU = c.Z; cV = c.X; cW = c.Y;
			}

			float minV = MathF.Min(aV, MathF.Min(bV, cV));
			float maxV = MathF.Max(aV, MathF.Max(bV, cV));
			if (pV < minV || pV > maxV)
			{
				continue;
			}

			float minW = MathF.Min(aW, MathF.Min(bW, cW));
			float maxW = MathF.Max(aW, MathF.Max(bW, cW));
			if (pW < minW || pW > maxW)
			{
				continue;
			}

			float d0 = ((bV - aV) * (pW - aW)) - ((bW - aW) * (pV - aV));
			float d1 = ((cV - bV) * (pW - bW)) - ((cW - bW) * (pV - bV));
			float d2 = ((aV - cV) * (pW - cW)) - ((aW - cW) * (pV - cV));
			float area = d0 + d1 + d2;
			if (MathF.Abs(area) <= 1e-10f)
			{
				continue;
			}

			bool inside = area > 0f
				? (d0 >= 0f && d1 >= 0f && d2 >= 0f)
				: (d0 <= 0f && d1 <= 0f && d2 <= 0f);
			if (!inside)
			{
				continue;
			}

			hits.Add(((d1 * aU) + (d2 * bU) + (d0 * cU)) / area);
		}
	}

	private static bool IntervalContains(List<float> sortedHits, float u0, float u1)
	{
		for (int i = 0; i + 1 < sortedHits.Count; i += 2)
		{
			if (sortedHits[i] <= u0 && u1 <= sortedHits[i + 1])
			{
				return true;
			}
		}

		return false;
	}

	private static bool TryLongestRun(byte mask, out int z0, out int z1)
	{
		int bestLen = 0;
		z0 = 0;
		z1 = -1;
		int curStart = -1;
		for (int z = 0; z < VoxelGridSize; z++)
		{
			if ((mask & (1 << z)) != 0)
			{
				if (curStart < 0)
				{
					curStart = z;
				}
				int len = z - curStart + 1;
				if (len > bestLen)
				{
					bestLen = len;
					z0 = curStart;
					z1 = z;
				}
			}
			else
			{
				curStart = -1;
			}
		}

		return bestLen > 0;
	}

	private static bool TryShrinkInscribed(
		Vector3 min, Vector3 step,
		int x0, int x1, int y0, int y1, int z0, int z1,
		out Aabb box, out float volume)
	{
		Vector3 bMin = new(min.X + (x0 * step.X), min.Y + (y0 * step.Y), min.Z + (z0 * step.Z));
		Vector3 bMax = new(min.X + ((x1 + 1) * step.X), min.Y + ((y1 + 1) * step.Y), min.Z + ((z1 + 1) * step.Z));
		Vector3 rawSize = bMax - bMin;
		Vector3 shrink = new(
			MathF.Max(0.05f, rawSize.X * 0.04f),
			MathF.Max(0.05f, rawSize.Y * 0.04f),
			MathF.Max(0.05f, rawSize.Z * 0.04f));
		Vector3 shrunkPos = bMin + shrink;
		Vector3 shrunkSize = rawSize - (shrink * 2f);
		float minThickness = MathF.Min(shrunkSize.X, MathF.Min(shrunkSize.Y, shrunkSize.Z));
		if (minThickness < 0.25f)
		{
			box = default;
			volume = 0f;
			return false;
		}

		float areaXY = shrunkSize.X * shrunkSize.Y;
		float areaXZ = shrunkSize.X * shrunkSize.Z;
		float areaYZ = shrunkSize.Y * shrunkSize.Z;
		float maxFaceArea = MathF.Max(areaXY, MathF.Max(areaXZ, areaYZ));
		if (maxFaceArea < 2.0f)
		{
			box = default;
			volume = 0f;
			return false;
		}

		box = new Aabb(shrunkPos, shrunkSize);
		volume = shrunkSize.X * shrunkSize.Y * shrunkSize.Z;
		return true;
	}

	/// <summary>
	/// Builds a pure-managed conservative 4x4 grid lower-envelope occluder hull (32 triangles) from
	/// a high-relief terrain chunk's vertices. Each grid corner takes the minimum Y of its adjacent
	/// cells so the hull never protrudes above the real terrain surface.
	/// </summary>
	internal static (Vector3[] Vertices, int[] Indices)? BuildConservativeTerrainHull(Vector3[] vertices, int gridCells = 4)
	{
		if (vertices.Length < 3 || gridCells < 1)
		{
			return null;
		}

		Vector3 min = vertices[0], max = vertices[0];
		for (int i = 1; i < vertices.Length; i++)
		{
			min = min.Min(vertices[i]);
			max = max.Max(vertices[i]);
		}

		Vector3 size = max - min;
		if (size.X <= 1e-3f || size.Z <= 1e-3f)
		{
			return null;
		}

		float[,] cellMinY = new float[gridCells, gridCells];
		bool[,] hasSample = new bool[gridCells, gridCells];
		for (int gz = 0; gz < gridCells; gz++)
		{
			for (int gx = 0; gx < gridCells; gx++)
			{
				cellMinY[gx, gz] = float.PositiveInfinity;
			}
		}

		float invSizeX = gridCells / size.X;
		float invSizeZ = gridCells / size.Z;
		for (int i = 0; i < vertices.Length; i++)
		{
			Vector3 v = vertices[i];
			float fx = (v.X - min.X) * invSizeX;
			float fz = (v.Z - min.Z) * invSizeZ;
			int gx0 = Math.Clamp((int)MathF.Floor(fx - 1e-4f), 0, gridCells - 1);
			int gx1 = Math.Clamp((int)MathF.Floor(fx + 1e-4f), 0, gridCells - 1);
			int gz0 = Math.Clamp((int)MathF.Floor(fz - 1e-4f), 0, gridCells - 1);
			int gz1 = Math.Clamp((int)MathF.Floor(fz + 1e-4f), 0, gridCells - 1);
			for (int cz = gz0; cz <= gz1; cz++)
			{
				for (int cx = gx0; cx <= gx1; cx++)
				{
					if (v.Y < cellMinY[cx, cz])
					{
						cellMinY[cx, cz] = v.Y;
						hasSample[cx, cz] = true;
					}
				}
			}
		}

		int corners = gridCells + 1;
		var hullVertices = new Vector3[corners * corners];
		float stepX = size.X / gridCells;
		float stepZ = size.Z / gridCells;
		for (int iz = 0; iz < corners; iz++)
		{
			int z0 = Math.Max(0, iz - 1);
			int z1 = Math.Min(gridCells - 1, iz);
			float z = min.Z + (iz * stepZ);
			for (int ix = 0; ix < corners; ix++)
			{
				int x0 = Math.Max(0, ix - 1);
				int x1 = Math.Min(gridCells - 1, ix);
				float cornerY = float.PositiveInfinity;
				for (int cz = z0; cz <= z1; cz++)
				{
					for (int cx = x0; cx <= x1; cx++)
					{
						if (hasSample[cx, cz] && cellMinY[cx, cz] < cornerY)
						{
							cornerY = cellMinY[cx, cz];
						}
					}
				}

				if (!float.IsFinite(cornerY))
				{
					cornerY = min.Y;
				}

				hullVertices[(iz * corners) + ix] = new Vector3(min.X + (ix * stepX), cornerY, z);
			}
		}

		var hullIndices = new int[gridCells * gridCells * 6];
		int w = 0;
		for (int gz = 0; gz < gridCells; gz++)
		{
			for (int gx = 0; gx < gridCells; gx++)
			{
				int i00 = (gz * corners) + gx;
				int i10 = i00 + 1;
				int i01 = i00 + corners;
				int i11 = i01 + 1;
				hullIndices[w++] = i00;
				hullIndices[w++] = i10;
				hullIndices[w++] = i11;
				hullIndices[w++] = i00;
				hullIndices[w++] = i11;
				hullIndices[w++] = i01;
			}
		}

		return (hullVertices, hullIndices);
	}

	/// <summary>
	/// Records a pure-managed conservative hull for a high-relief terrain chunk (<see cref="TerrainMinReliefMetres"/>).
	/// Thread-safe: allocates only managed arrays on terrain builder workers; native <see cref="ArrayOccluder3D"/>
	/// creation happens strictly on the main thread inside <see cref="Shape"/>.
	/// </summary>
	public static void RecordTerrainShape(
		ArrayMesh mesh,
		Vector3[] vertices,
		int[] sourceIndices,
		Godot.Collections.Dictionary? lods)
	{
		if (!Enabled || vertices.Length < 3 || sourceIndices.Length < 3)
		{
			return;
		}

		Vector3 min = vertices[0], max = vertices[0];
		for (int i = 1; i < vertices.Length; i++)
		{
			min = min.Min(vertices[i]);
			max = max.Max(vertices[i]);
		}

		Vector3 size = max - min;
		if (!ShouldOccludeTerrainRelief(size.Y, size.X * size.Z))
		{
			return;
		}

		if (BuildConservativeTerrainHull(vertices, gridCells: 4) is not { } hull)
		{
			return;
		}

		PendingTerrain.AddOrUpdate(mesh, new PendingTerrainMesh(hull.Vertices, hull.Indices));
	}

	/// <summary>Queues a heightfield terrain chunk that already recorded an occluder shape (participates in Auto proximity tracking).</summary>
	public static void AddTerrainChunk(GeometryInstance3D instance, ArrayMesh mesh)
	{
		if (!Enabled)
		{
			return;
		}

		bool hasShape = PendingTerrain.TryGetValue(mesh, out _) || ShapeCache.TryGetValue(mesh, out _);
		if (hasShape)
		{
			PendingOther.Enqueue(new QueueItem(instance, mesh, null, OccluderKind.ArchitectureMesh, 0u, true, true));
		}
	}

	internal static bool ShouldOccludeTerrainRelief(float heightMetres, float footprintAreaSq) =>
		heightMetres >= TerrainMinReliefMetres && footprintAreaSq >= 16f;

	/// <summary>
	/// Precomputes pure-managed occluder payloads (<see cref="CachedOccluderShape.InscribedBoxes"/> or
	/// welded architectural surfaces) on prefetch workers while <see cref="Refii.Models.Engine_MdlSurfaceArrays"/>
	/// still holds CPU surface arrays before region <c>ForgetMeshCopies</c> runs. Thread-safe.
	/// </summary>
	internal static void PrepareForProp(ArrayMesh mesh, string modelPath)
	{
		if (!Enabled || ShapeCache.TryGetValue(mesh, out _))
		{
			return;
		}

		OccluderKind kind = ClassifyProp(modelPath, mesh.GetAabb(), Transform3D.Identity, isFoliage: false, swaysInWind: false);
		if (kind == OccluderKind.None)
		{
			return;
		}

		CachedOccluderShape cached = BuildManagedPayload(mesh, kind);
		lock (ShapeCache)
		{
			if (!ShapeCache.TryGetValue(mesh, out _))
			{
				ShapeCache.AddOrUpdate(mesh, cached);
			}
		}
	}

	/// <summary>Queues a streamed prop for its occluders, one per placement.</summary>
	public static void Add(GeometryInstance3D instance, Mesh mesh, IReadOnlyList<Transform3D>? placements)
	{
		string modelPath = instance.HasMeta(Engine_PropStreamer.ModelPathMeta)
			? instance.GetMeta(Engine_PropStreamer.ModelPathMeta, string.Empty).AsString()
			: mesh.ResourceName;
		Transform3D classifyTransform = placements is { Count: > 0 } ? MaxScaleTransform(placements) : instance.Transform;
		OccluderKind kind = ClassifyProp(modelPath, mesh.GetAabb(), classifyTransform, isFoliage: false, swaysInWind: false);
		Add(instance, mesh, placements, kind);
	}

	internal static void Add(GeometryInstance3D instance, Mesh mesh, IReadOnlyList<Transform3D>? placements, OccluderKind kind, uint layerHash = 0u)
	{
		if (!Enabled || kind == OccluderKind.None)
		{
			return;
		}

		var item = new QueueItem(instance, mesh, placements, kind, layerHash, true, false);
		if (kind == OccluderKind.ArchitectureMesh)
		{
			PendingArchitecture.Enqueue(item);
		}
		else
		{
			PendingOther.Enqueue(item);
		}
	}

	private static Transform3D MaxScaleTransform(IReadOnlyList<Transform3D> placements)
	{
		Transform3D best = placements[0];
		float bestSq = MaxAxisLenSq(best.Basis);
		for (int i = 1; i < placements.Count; i++)
		{
			float sq = MaxAxisLenSq(placements[i].Basis);
			if (sq > bestSq)
			{
				bestSq = sq;
				best = placements[i];
			}
		}
		return best;

		static float MaxAxisLenSq(Basis b) =>
			MathF.Max(b.Column0.LengthSquared(), MathF.Max(b.Column1.LengthSquared(), b.Column2.LengthSquared()));
	}

	/// <summary>Stages queued occluders into spatial buckets (draining architecture before props/terrain) and commits merged Embree chunks once on settle.</summary>
	public static void Pump()
	{
		Tick();
		long start = System.Diagnostics.Stopwatch.GetTimestamp();
		while ((PendingArchitecture.Count > 0 || PendingOther.Count > 0) &&
			System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds < BudgetMs)
		{
			QueueItem item = PendingArchitecture.Count > 0 ? PendingArchitecture.Dequeue() : PendingOther.Dequeue();
			if (GodotObject.IsInstanceValid(item.Instance) && item.Instance.IsInsideTree())
			{
				Place(item.Instance, item.Mesh, item.Placements, item.Kind, item.LayerHash, item.TrackForAuto, item.IsTerrain);
			}
		}

		if (ChunkBuilder.HasDirtyChunks &&
			((PendingArchitecture.Count == 0 && PendingOther.Count == 0) ||
			 _lastChunkFlush == 0 ||
			 System.Diagnostics.Stopwatch.GetElapsedTime(_lastChunkFlush, start).TotalSeconds >= CoarseFlushSeconds))
		{
			FlushMergedChunks();
		}
	}

	/// <summary>Toggles visibility of any occluder chunks isolated for <paramref name="layerHash"/> without rebuilding static chunks.</summary>
	public static void SetLayerOccluderActive(uint layerHash, bool active)
	{
		if (layerHash == 0u)
		{
			return;
		}

		if (active)
		{
			HiddenOccluderLayers.Remove(layerHash);
		}
		else
		{
			HiddenOccluderLayers.Add(layerHash);
		}

		foreach (KeyValuePair<OccluderChunkKey, (OccluderInstance3D Node, Aabb Bounds)> pair in MergedChunkNodes)
		{
			if (pair.Key.LayerHash == layerHash && GodotObject.IsInstanceValid(pair.Value.Node))
			{
				pair.Value.Node.Visible = active;
			}
		}
	}

	private static Node3D EnsureChunkRoot(GeometryInstance3D referenceInstance)
	{
		if (_chunkRoot is not null && GodotObject.IsInstanceValid(_chunkRoot) && _chunkRoot.IsInsideTree())
		{
			return _chunkRoot;
		}

		Node parent = referenceInstance.GetParent() ?? referenceInstance;
		var root = new Node3D
		{
			Name = "StaticOccluders",
			TopLevel = true,
			Transform = Transform3D.Identity,
		};
		parent.AddChild(root);
		_chunkRoot = root;
		return root;
	}

	private static void FlushMergedChunks()
	{
		_lastChunkFlush = System.Diagnostics.Stopwatch.GetTimestamp();
		List<MergedChunkData> dirty = ChunkBuilder.BuildDirtyChunks();
		if (dirty.Count == 0 || _chunkRoot is null || !GodotObject.IsInstanceValid(_chunkRoot))
		{
			return;
		}

		Tune();
		foreach (MergedChunkData chunk in dirty)
		{
			var occluder = new ArrayOccluder3D();
			occluder.SetArrays(chunk.Vertices, chunk.Triangles);

			if (MergedChunkNodes.TryGetValue(chunk.Key, out (OccluderInstance3D Node, Aabb Bounds) existing) &&
				GodotObject.IsInstanceValid(existing.Node))
			{
				existing.Node.Occluder = occluder;
				MergedChunkNodes[chunk.Key] = (existing.Node, chunk.WorldBounds);
			}
			else
			{
				var node = new OccluderInstance3D
				{
					Name = chunk.Key.LayerHash == 0u
						? $"OccluderChunk_{chunk.Key.ChunkX}_{chunk.Key.ChunkZ}"
						: $"OccluderLayer_{chunk.Key.LayerHash:X8}_{chunk.Key.ChunkX}_{chunk.Key.ChunkZ}",
					Occluder = occluder,
					Visible = chunk.Key.LayerHash == 0u || !HiddenOccluderLayers.Contains(chunk.Key.LayerHash),
				};
				_chunkRoot.AddChild(node);
				MergedChunkNodes[chunk.Key] = (node, chunk.WorldBounds);
			}
		}

		MergedChunkCount = MergedChunkNodes.Count;
		if (Auto)
		{
			Transform3D rootWorld = _chunkRoot is not null && GodotObject.IsInstanceValid(_chunkRoot) && _chunkRoot.IsInsideTree()
				? _chunkRoot.GlobalTransform
				: Transform3D.Identity;
			PlacedBoxes.Clear();
			foreach ((OccluderInstance3D node, Aabb bounds) in MergedChunkNodes.Values)
			{
				if (GodotObject.IsInstanceValid(node))
				{
					PlacedBoxes.Add((node, new[] { TransformBoundsToWorld(bounds, rootWorld) }));
				}
			}
		}
	}

	private static void SyncViewportOcclusion(Viewport? primary, bool enabled)
	{
		if (primary is not null && GodotObject.IsInstanceValid(primary) && primary.UseOcclusionCulling != enabled)
		{
			primary.UseOcclusionCulling = enabled;
		}

		if (Engine_Views.FirstViewport is { } first &&
			GodotObject.IsInstanceValid(first) &&
			first.UseOcclusionCulling != enabled)
		{
			first.UseOcclusionCulling = enabled;
		}

		if (Engine_Views.SecondViewport is { } second &&
			GodotObject.IsInstanceValid(second) &&
			second.UseOcclusionCulling != enabled)
		{
			second.UseOcclusionCulling = enabled;
		}
	}

	private static void Place(
		GeometryInstance3D instance,
		Mesh mesh,
		IReadOnlyList<Transform3D>? placements,
		OccluderKind kind,
		uint layerHash,
		bool trackForAuto,
		bool isTerrain)
	{
		CachedOccluderShape cached = Shape(mesh, kind);
		bool hasBoxes = cached.InscribedBoxes is { Length: > 0 };
		bool hasSurfaces = cached.SimplifiedSurfaces is { Count: > 0 };
		if (!hasBoxes && !hasSurfaces)
		{
			return;
		}

		int count = placements?.Count ?? 1;
		long addedTris = (long)count * cached.TriangleCount;
		Aabb? fallbackBox = null;
		if (cached.TriangleCount > 0)
		{
			long currentBucket = isTerrain
				? System.Threading.Interlocked.Read(ref TerrainTriangles)
				: System.Threading.Interlocked.Read(ref ArchitectureTriangles);
			long bucketCap = isTerrain ? MaxTerrainOccluderTriangles : MaxArchitectureOccluderTriangles;
			if (currentBucket + addedTris > bucketCap)
			{
				if (!isTerrain)
				{
					Aabb? box = TryBuildFallbackInscribedBox(mesh.GetAabb());
					long boxTris = (long)count * 12L;
					if (box.HasValue && currentBucket + boxTris <= bucketCap + FallbackBoxReserveTriangles)
					{
						fallbackBox = box.Value;
						addedTris = boxTris;
					}
				}

				if (!fallbackBox.HasValue)
				{
					System.Threading.Interlocked.Add(ref DroppedByBudget, count);
					return;
				}
			}
		}

		EnsureChunkRoot(instance);
		Transform3D toWorld = instance.IsInsideTree() ? instance.GlobalTransform : instance.Transform;

		for (int i = 0; i < count; i++)
		{
			Transform3D instanceXform = placements?[i] ?? Transform3D.Identity;
			Transform3D worldXform = toWorld * instanceXform;
			if (fallbackBox.HasValue)
			{
				ChunkBuilder.AddBox(fallbackBox.Value, worldXform, layerHash);
				continue;
			}

			if (hasBoxes)
			{
				foreach (Aabb box in cached.InscribedBoxes!)
				{
					ChunkBuilder.AddBox(box, worldXform, layerHash);
				}
			}

			if (hasSurfaces)
			{
				foreach ((Vector3[] verts, int[] tris) in cached.SimplifiedSurfaces!)
				{
					ChunkBuilder.AddTriangles(verts, tris, worldXform, layerHash);
				}
			}
		}

		Placed += count;
		if (cached.TriangleCount > 0)
		{
			System.Threading.Interlocked.Add(ref Triangles, addedTris);
			if (isTerrain)
			{
				System.Threading.Interlocked.Add(ref TerrainTriangles, addedTris);
			}
			else
			{
				System.Threading.Interlocked.Add(ref ArchitectureTriangles, addedTris);
			}
		}
		if (trackForAuto)
		{
			Track(instance, mesh, placements);
		}
		else
		{
			Tune();
		}

		// The window (and split viewports) draw the world; occluders mean nothing until viewports test them.
		if (!Auto && instance.GetViewport() is { UseOcclusionCulling: false } viewport)
		{
			viewport.UseOcclusionCulling = true;
		}
		if (!Auto)
		{
			SyncViewportOcclusion(instance.GetViewport(), true);
		}
	}

	/// <summary>Tracks an occluder owner just placed for distance-based auto toggling.</summary>
	public static void Track(GeometryInstance3D owner, Mesh mesh, IReadOnlyList<Transform3D>? placements)
	{
		Tune();
		if (!Auto)
		{
			return;
		}

		_viewport = owner.GetViewport();
		Transform3D world = owner.GlobalTransform;
		Aabb local = mesh.GetAabb();
		int count = placements?.Count ?? 1;
		var boxes = new Aabb[count];
		for (int i = 0; i < count; i++)
		{
			boxes[i] = world * ((placements?[i] ?? Transform3D.Identity) * local);
		}

		PlacedBoxes.Add((owner, boxes));
	}

	/// <summary>Godot's buffer settings, when set away from its defaults; once.</summary>
	private static void Tune()
	{
		if (_tuned)
		{
			return;
		}

		_tuned = true;
		Settings s = Read.Value;
		int effectiveRays = s.Rays;
		try
		{
			IReadOnlyDictionary<string, string> cfg = Engine_RefiiConfig.Read(out _);
			if (!cfg.ContainsKey(RaysKey) &&
				(Refii.Core.Engine_Platform.IsMobileRenderer || Refii.Core.Engine_MemoryTier.IsLowRam))
			{
				effectiveRays = 256;
			}
		}
		catch (Exception)
		{
		}

		if (effectiveRays != DefaultRays)
		{
			RenderingServer.ViewportSetOcclusionRaysPerThread(effectiveRays);
		}

		if (s.BuildQuality != DefaultBuildQuality)
		{
			RenderingServer.ViewportSetOcclusionCullingBuildQuality(
				(RenderingServer.ViewportOcclusionCullingBuildQuality)s.BuildQuality);
		}

		GD.Print($"[occlusion] {Key} = {s.Mode.ToString().ToLowerInvariant()}, auto within {s.Metres:0} m, "
			+ $"{effectiveRays} rays per thread, BVH quality {s.BuildQuality}");
	}

	/// <summary>Auto's check, from Pump or TickAuto each frame; inspects every quarter second.</summary>
	public static void Tick()
	{
		if (ManualOverride.HasValue)
		{
			Viewport? p = _viewport is not null && GodotObject.IsInstanceValid(_viewport)
				? _viewport
				: Engine_Views.FirstViewport;
			SyncViewportOcclusion(p, ManualOverride.Value);
			return;
		}

		if (!Auto)
		{
			return;
		}

		Viewport? primary = _viewport is not null && GodotObject.IsInstanceValid(_viewport)
			? _viewport
			: Engine_Views.FirstViewport;
		Viewport? secondary = Engine_Views.SecondViewport is { } second && GodotObject.IsInstanceValid(second)
			? second
			: null;
		if (primary is null && secondary is null)
		{
			return;
		}

		long now = System.Diagnostics.Stopwatch.GetTimestamp();
		if (System.Diagnostics.Stopwatch.GetElapsedTime(_lastCheck, now).TotalSeconds < CheckSeconds)
		{
			return;
		}

		_lastCheck = now;

		Camera3D? cam1 = primary?.GetCamera3D();
		Camera3D? cam2 = secondary?.GetCamera3D();
		if (cam1 is null && cam2 is null)
		{
			return;
		}

		Vector3 eye1 = cam1?.GlobalPosition ?? Vector3.Zero;
		Vector3 eye2 = cam2?.GlobalPosition ?? Vector3.Zero;
		bool hasCam1 = cam1 is not null;
		bool hasCam2 = cam2 is not null;
		float nearest = float.PositiveInfinity;
		if (Auto && PlacedBoxes.Count == 0 && MergedChunkNodes.Count > 0)
		{
			Transform3D rootWorld = _chunkRoot is not null && GodotObject.IsInstanceValid(_chunkRoot) && _chunkRoot.IsInsideTree()
				? _chunkRoot.GlobalTransform
				: Transform3D.Identity;
			foreach ((OccluderInstance3D node, Aabb bounds) in MergedChunkNodes.Values)
			{
				if (GodotObject.IsInstanceValid(node) && node.Visible)
				{
					PlacedBoxes.Add((node, new[] { TransformBoundsToWorld(bounds, rootWorld) }));
				}
			}
		}

		for (int i = PlacedBoxes.Count - 1; i >= 0; i--)
		{
			(Node3D? owner, Aabb[] boxes) = PlacedBoxes[i];
			if (owner is not null && (!GodotObject.IsInstanceValid(owner) || !owner.IsInsideTree() || !owner.IsVisibleInTree()))
			{
				if (!GodotObject.IsInstanceValid(owner) || !owner.IsInsideTree())
				{
					PlacedBoxes.RemoveAt(i);
				}
				continue;
			}

			foreach (Aabb box in boxes)
			{
				if (hasCam1) nearest = MathF.Min(nearest, Distance(box, eye1));
				if (hasCam2) nearest = MathF.Min(nearest, Distance(box, eye2));
			}
		}

		NearestOccluderMetres = nearest;
		bool want = Decide(_active, nearest, Read.Value.Metres);
		if (want != _active)
		{
			_active = want;
			SyncViewportOcclusion(primary, want);
			GD.Print($"[occlusion] auto {(want ? "on" : "off")}, nearest occluder "
				+ (float.IsFinite(nearest) ? $"{nearest:0} m" : "none"));
		}
		else
		{
			SyncViewportOcclusion(primary, _active);
		}
	}

	internal static bool IsActiveForTests => _active;

	internal static void SetActiveForTests(bool active) => _active = active;

	private static CachedOccluderShape BuildManagedPayload(Mesh mesh, OccluderKind kind)
	{
		var payload = new CachedOccluderShape(kind);
		var allVertices = new List<Vector3>();
		var allIndices = new List<int>();
		var surfaces = new List<(Vector3[] Vertices, int[] Triangles, int SurfaceIndex)>();

		for (int s = 0; s < mesh.GetSurfaceCount(); s++)
		{
			if ((mesh is ArrayMesh arrayMesh && arrayMesh.SurfaceGetPrimitiveType(s) != Mesh.PrimitiveType.Triangles) ||
				SeeThrough(mesh.SurfaceGetMaterial(s)))
			{
				continue;
			}

			if (!Refii.Models.Engine_MdlSurfaceArrays.TryGetRecorded(mesh, s, out Godot.Collections.Array? arrays) ||
				arrays is null ||
				arrays.Count <= (int)Mesh.ArrayType.Index ||
				arrays[(int)Mesh.ArrayType.Vertex].Obj is not Vector3[] source ||
				source.Length < 3)
			{
				continue;
			}

			Vector3 sMin = source[0], sMax = source[0];
			for (int i = 1; i < source.Length; i++)
			{
				sMin = sMin.Min(source[i]);
				sMax = sMax.Max(source[i]);
			}

			if ((sMax - sMin).Length() < MinMicroSurfaceDiagonal)
			{
				continue;
			}

			int[] rawTriangles = arrays[(int)Mesh.ArrayType.Index].Obj is int[] given && given.Length >= 3
				? given
				: Enumerable.Range(0, source.Length - source.Length % 3).ToArray();
			(Vector3[] weldedVertices, int[] weldedTriangles) = WeldPositions(source, rawTriangles);
			if (weldedVertices.Length < 3 || weldedTriangles.Length < 3)
			{
				continue;
			}

			if (kind == OccluderKind.ConservativeBoxOrSlabs)
			{
				int vertexBase = allVertices.Count;
				allVertices.AddRange(weldedVertices);
				for (int i = 0; i < weldedTriangles.Length; i++)
				{
					allIndices.Add(vertexBase + weldedTriangles[i]);
				}
			}
			else
			{
				surfaces.Add((weldedVertices, weldedTriangles, s));
			}
		}

		if (kind == OccluderKind.ConservativeBoxOrSlabs)
		{
			payload.InscribedBoxes = BuildConservativeInscribedBoxes(allVertices.ToArray(), allIndices.ToArray(), maxBoxes: 3);
		}
		else
		{
			payload.PreparedSurfaces = surfaces;
		}

		return payload;
	}

	/// <summary>Builds or retrieves pure-managed simplified occluder geometry for <paramref name="mesh"/>.</summary>
	private static CachedOccluderShape Shape(Mesh mesh, OccluderKind kind)
	{
		CachedOccluderShape? cached;
		lock (ShapeCache)
		{
			if (ShapeCache.TryGetValue(mesh, out cached) &&
				((cached.InscribedBoxes is { Length: > 0 }) || (cached.SimplifiedSurfaces is { Count: > 0 })))
			{
				return cached;
			}
		}

		if (PendingTerrain.TryGetValue(mesh, out PendingTerrainMesh? pendingTerrain) && pendingTerrain is not null)
		{
			PendingTerrain.Remove(mesh);
			var hullCached = new CachedOccluderShape(OccluderKind.ArchitectureMesh)
			{
				SimplifiedSurfaces = new List<(Vector3[] Vertices, int[] Triangles)>
				{
					(pendingTerrain.Vertices, pendingTerrain.Indices),
				},
				TriangleCount = pendingTerrain.Indices.Length / 3,
			};
			lock (ShapeCache)
			{
				ShapeCache.AddOrUpdate(mesh, hullCached);
			}
			return hullCached;
		}

		CachedOccluderShape payload = cached ?? BuildManagedPayloadFromLiveMesh(mesh, kind);
		if (payload.Kind == OccluderKind.ConservativeBoxOrSlabs)
		{
			Aabb[] boxes = payload.InscribedBoxes ?? Array.Empty<Aabb>();
			payload.TriangleCount = boxes.Length * 12;
			lock (ShapeCache)
			{
				ShapeCache.AddOrUpdate(mesh, payload);
			}
			return payload;
		}

		var simplified = new List<(Vector3[] Vertices, int[] Triangles)>();
		int triTotal = 0;

		if (payload.PreparedSurfaces is { Count: > 0 } prepared)
		{
			foreach ((Vector3[] weldedVertices, int[] weldedTriangles, int s) in prepared)
			{
				int[] triangles = SimplifySurfaceTriangles(
					weldedVertices, weldedTriangles, weldedTriangles.Length >= 3000 ? 0.16f : 0.12f);
				if (triangles.Length / 3 > MaxSurfaceOccluderTriangles)
				{
					triangles = SimplifySurfaceTriangles(weldedVertices, weldedTriangles, 0.32f);
				}
				triTotal += triangles.Length / 3;
				simplified.Add((weldedVertices, triangles));
			}

			if (triTotal > MaxSurfaceOccluderTriangles)
			{
				var boxVerts = new List<Vector3>();
				var boxTris = new List<int>();
				foreach ((Vector3[] verts, int[] tris) in simplified)
				{
					int vBase = boxVerts.Count;
					boxVerts.AddRange(verts);
					for (int i = 0; i < tris.Length; i++)
					{
						boxTris.Add(vBase + tris[i]);
					}
				}

				Aabb[] boxes = BuildConservativeInscribedBoxes(boxVerts.ToArray(), boxTris.ToArray(), maxBoxes: 3);
				if (boxes.Length > 0)
				{
					payload.InscribedBoxes = boxes;
					payload.PreparedSurfaces = null;
					payload.SimplifiedSurfaces = null;
					payload.TriangleCount = boxes.Length * 12;
					lock (ShapeCache)
					{
						ShapeCache.AddOrUpdate(mesh, payload);
					}
					return payload;
				}
			}
		}

		payload.SimplifiedSurfaces = simplified;
		payload.PreparedSurfaces = null;
		payload.TriangleCount = triTotal;
		lock (ShapeCache)
		{
			ShapeCache.AddOrUpdate(mesh, payload);
		}
		return payload;
	}

	private static CachedOccluderShape BuildManagedPayloadFromLiveMesh(Mesh mesh, OccluderKind kind)
	{
		CachedOccluderShape payload = BuildManagedPayload(mesh, kind);
		if ((payload.InscribedBoxes is { Length: > 0 }) || (payload.PreparedSurfaces is { Count: > 0 }))
		{
			return payload;
		}

		// Fallback only if surface arrays were never recorded (e.g. dynamically built non-recorded meshes).
		var allVertices = new List<Vector3>();
		var allIndices = new List<int>();
		var surfaces = new List<(Vector3[] Vertices, int[] Triangles, int SurfaceIndex)>();
		for (int s = 0; s < mesh.GetSurfaceCount(); s++)
		{
			if ((mesh is ArrayMesh arrayMesh && arrayMesh.SurfaceGetPrimitiveType(s) != Mesh.PrimitiveType.Triangles) ||
				SeeThrough(mesh.SurfaceGetMaterial(s)))
			{
				continue;
			}

			Godot.Collections.Array arrays = Refii.Models.Engine_MdlSurfaceArrays.Of(mesh, s);
			if (arrays.Count <= (int)Mesh.ArrayType.Index ||
				arrays[(int)Mesh.ArrayType.Vertex].Obj is not Vector3[] source ||
				source.Length < 3)
			{
				continue;
			}

			Vector3 sMin = source[0], sMax = source[0];
			for (int i = 1; i < source.Length; i++)
			{
				sMin = sMin.Min(source[i]);
				sMax = sMax.Max(source[i]);
			}

			if ((sMax - sMin).Length() < MinMicroSurfaceDiagonal)
			{
				continue;
			}

			int[] rawTriangles = arrays[(int)Mesh.ArrayType.Index].Obj is int[] given && given.Length >= 3
				? given
				: Enumerable.Range(0, source.Length - source.Length % 3).ToArray();
			(Vector3[] weldedVertices, int[] weldedTriangles) = WeldPositions(source, rawTriangles);
			if (weldedVertices.Length < 3 || weldedTriangles.Length < 3)
			{
				continue;
			}

			if (kind == OccluderKind.ConservativeBoxOrSlabs)
			{
				int vertexBase = allVertices.Count;
				allVertices.AddRange(weldedVertices);
				for (int i = 0; i < weldedTriangles.Length; i++)
				{
					allIndices.Add(vertexBase + weldedTriangles[i]);
				}
			}
			else
			{
				surfaces.Add((weldedVertices, weldedTriangles, s));
			}
		}

		if (kind == OccluderKind.ConservativeBoxOrSlabs)
		{
			payload.InscribedBoxes = BuildConservativeInscribedBoxes(allVertices.ToArray(), allIndices.ToArray(), maxBoxes: 3);
		}
		else
		{
			payload.PreparedSurfaces = surfaces;
		}
		return payload;
	}

	/// <summary>Welds vertices sharing the same spatial cell so UV/normal seams do not lock occluder simplification.</summary>
	internal static (Vector3[] WeldedVertices, int[] RemappedIndices) WeldPositions(
		Vector3[] vertices,
		int[] triangles,
		float gridMetres = 0.002f)
	{
		if (vertices.Length == 0 || triangles.Length < 3 || gridMetres <= 0f)
		{
			return (vertices, triangles);
		}

		float invGrid = 1f / gridMetres;
		var welded = new List<Vector3>(vertices.Length);
		var indexByCell = new Dictionary<(int X, int Y, int Z), int>(vertices.Length);
		var remapped = new int[triangles.Length];
		int write = 0;

		for (int t = 0; t + 2 < triangles.Length; t += 3)
		{
			int i0 = triangles[t];
			int i1 = triangles[t + 1];
			int i2 = triangles[t + 2];
			if ((uint)i0 >= (uint)vertices.Length ||
				(uint)i1 >= (uint)vertices.Length ||
				(uint)i2 >= (uint)vertices.Length)
			{
				continue;
			}

			int r0 = MapVertex(i0);
			int r1 = MapVertex(i1);
			int r2 = MapVertex(i2);
			if (r0 == r1 || r1 == r2 || r0 == r2)
			{
				continue;
			}

			remapped[write++] = r0;
			remapped[write++] = r1;
			remapped[write++] = r2;
		}

		if (write != remapped.Length)
		{
			Array.Resize(ref remapped, write);
		}

		return (welded.ToArray(), remapped);

		int MapVertex(int srcIndex)
		{
			Vector3 v = vertices[srcIndex];
			var key = (
				(int)MathF.Round(v.X * invGrid),
				(int)MathF.Round(v.Y * invGrid),
				(int)MathF.Round(v.Z * invGrid));
			if (!indexByCell.TryGetValue(key, out int dst))
			{
				dst = welded.Count;
				welded.Add(v);
				indexByCell[key] = dst;
			}

			return dst;
		}
	}

	private static int CountNonDegenerateTriangles(Vector3[] vertices, int[] triangles)
	{
		int count = 0;
		for (int t = 0; t + 2 < triangles.Length; t += 3)
		{
			int i0 = triangles[t];
			int i1 = triangles[t + 1];
			int i2 = triangles[t + 2];
			if (i0 == i1 || i1 == i2 || i2 == i0 ||
				(uint)i0 >= (uint)vertices.Length ||
				(uint)i1 >= (uint)vertices.Length ||
				(uint)i2 >= (uint)vertices.Length)
			{
				continue;
			}

			Vector3 e1 = vertices[i1] - vertices[i0];
			Vector3 e2 = vertices[i2] - vertices[i0];
			if (e1.Cross(e2).LengthSquared() > 1e-10f)
			{
				++count;
			}
		}

		return count;
	}

	private static int[] SimplifySurfaceTriangles(Vector3[] vertices, int[] triangles, float error)
	{
		if (vertices.Length < 4 || triangles.Length < MinSimplifyTriangles * 3 || triangles.Length % 3 != 0 ||
			CountNonDegenerateTriangles(vertices, triangles) < 12)
		{
			return triangles;
		}

		var input = new Godot.Collections.Array();
		input.Resize((int)Mesh.ArrayType.Max);
		input[(int)Mesh.ArrayType.Vertex] = vertices;
		input[(int)Mesh.ArrayType.Index] = triangles;

		using var tool = new SurfaceTool();
		tool.CreateFromArrays(input);
		GC.KeepAlive(input);
#pragma warning disable CS0618
		int[] simplified = tool.GenerateLod(error, 36);
#pragma warning restore CS0618
		return simplified is not null && simplified.Length >= 36 && simplified.Length <= triangles.Length * 9 / 10
			? simplified
			: triangles;
	}

	private static void FlushChunk(
		List<ArrayOccluder3D> shapes,
		List<Vector3> chunkVertices,
		List<int> chunkIndices,
		Dictionary<int, int> remap)
	{
		if (chunkIndices.Count >= 3)
		{
			var shape = new ArrayOccluder3D();
			shape.SetArrays(chunkVertices.ToArray(), chunkIndices.ToArray());
			shapes.Add(shape);
		}

		chunkVertices.Clear();
		chunkIndices.Clear();
		remap.Clear();
	}

	private static void AppendChunked(
		List<ArrayOccluder3D> shapes,
		List<Vector3> chunkVertices,
		List<int> chunkIndices,
		Dictionary<int, int> remap,
		Vector3[] source,
		int[] triangles,
		int surfaceIndex)
	{
		for (int t = 0; t + 2 < triangles.Length; t += 3)
		{
			int i0 = triangles[t];
			int i1 = triangles[t + 1];
			int i2 = triangles[t + 2];
			if ((uint)i0 >= (uint)source.Length ||
				(uint)i1 >= (uint)source.Length ||
				(uint)i2 >= (uint)source.Length)
			{
				continue;
			}

			if (chunkVertices.Count + 3 > ChunkVertices)
			{
				FlushChunk(shapes, chunkVertices, chunkIndices, remap);
			}

			int keyPrefix = surfaceIndex << 24;
			for (int k = 0; k < 3; k++)
			{
				int vertexIndex = triangles[t + k];
				int key = keyPrefix ^ vertexIndex;
				if (!remap.TryGetValue(key, out int at))
				{
					at = chunkVertices.Count;
					chunkVertices.Add(source[vertexIndex]);
					remap[key] = at;
				}

				chunkIndices.Add(at);
			}
		}
	}

	/// <summary>Vertices per occluder: 48 KB of positions, kept in small allocator blocks.</summary>
	private const int ChunkVertices = 4096;

	internal static bool IsSeeThroughShaderPath(string? path) =>
		!string.IsNullOrEmpty(path) && (
			path.Contains("translucent", StringComparison.OrdinalIgnoreCase) ||
			path.Contains("water", StringComparison.OrdinalIgnoreCase) ||
			path.Contains("glass", StringComparison.OrdinalIgnoreCase) ||
			path.Contains("transparent", StringComparison.OrdinalIgnoreCase));

	private static StringName? _alphaScissorOnName;
	private static StringName? _xrSpecConstantsName;
	private static StringName? _liteFactsMetaName;

	/// <summary>A cutout, glass, or translucent surface, which something behind it shows through.</summary>
	internal static bool SeeThrough(Material? material)
	{
		if (material is null)
		{
			return true;
		}

		if (material is not ShaderMaterial shader)
		{
			return material is not BaseMaterial3D std ||
				std.Transparency != BaseMaterial3D.TransparencyEnum.Disabled ||
				std.NextPass is not null;
		}

		if (shader.HasMeta(_liteFactsMetaName ??= "lite_variant_facts"))
		{
			int facts = shader.GetMeta(_liteFactsMetaName).AsInt32();
			return (facts & (Refii.Models.Engine_MdlMaterial.FactAlphaCut | Refii.Models.Engine_MdlMaterial.FactBlended)) != 0;
		}

		if (shader.HasMeta(Refii.Models.Engine_ClassicMaterial.ClassicMeta))
		{
			if (shader.HasMeta(Refii.Models.Engine_ClassicMaterial.TranslucentPassMeta) ||
				shader.NextPass is not null)
			{
				return true;
			}

			uint spec = shader.GetShaderParameter(_xrSpecConstantsName ??= "xr_spec_constants").AsUInt32();
			return (spec & 2u) != 0u;
		}

		if (shader.GetShaderParameter(_alphaScissorOnName ??= "alpha_scissor_on").AsBool())
		{
			return true;
		}

		return shader.Shader is { } shaderRes && IsSeeThroughShaderPath(shaderRes.ResourcePath);
	}

	/// <summary>On-demand snapshot of merged Embree chunk geometry for the Dev Menu wireframe visualizer.</summary>
	public static List<(OccluderChunkKey Key, Vector3[] Vertices, int[] Triangles)> GetMergedChunkGeometrySnapshot()
	{
		var result = new List<(OccluderChunkKey, Vector3[], int[])>(MergedChunkNodes.Count);
		foreach (KeyValuePair<OccluderChunkKey, (OccluderInstance3D Node, Aabb Bounds)> pair in MergedChunkNodes)
		{
			if (!GodotObject.IsInstanceValid(pair.Value.Node) || !pair.Value.Node.Visible)
			{
				continue;
			}

			if (pair.Value.Node.Occluder is ArrayOccluder3D ao)
			{
				result.Add((pair.Key, ao.Vertices, ao.Indices));
			}
		}

		return result;
	}

	/// <summary>Resets active level placement/culling state while keeping <see cref="ShapeCache"/> across region swaps.</summary>
	public static void Clear()
	{
		PendingArchitecture.Clear();
		PendingOther.Clear();
		PlacedBoxes.Clear();
		ChunkBuilder.Clear();
		MergedChunkNodes.Clear();
		HiddenOccluderLayers.Clear();
		_chunkRoot = null;
		MergedChunkCount = 0;
		ManualOverride = null;
		if (_active)
		{
			_active = false;
			SyncViewportOcclusion(_viewport, false);
		}

		_viewport = null;
		_lastCheck = 0;
		_lastChunkFlush = 0;
		Placed = 0;
		Triangles = 0;
		ArchitectureTriangles = 0;
		TerrainTriangles = 0;
		DroppedByBudget = 0;
		NearestOccluderMetres = float.PositiveInfinity;
	}
}
