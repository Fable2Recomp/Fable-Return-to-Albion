using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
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

	private readonly record struct PendingTerrainMesh(Vector3[] Vertices, int[] Indices);

	private static readonly Dictionary<Mesh, ArrayOccluder3D[]> Shapes = new();
	private static readonly Dictionary<Mesh, PendingTerrainMesh> PendingTerrain = new();
	private static readonly Queue<(GeometryInstance3D Instance, Mesh Mesh, IReadOnlyList<Transform3D>? Placements, bool TrackForAuto)> Pending = new();
	private static readonly List<(GeometryInstance3D Owner, Aabb[] Boxes)> PlacedBoxes = new();

	/// <summary>Main-thread time per frame for making occluders: a region holds hundreds.</summary>
	private const double BudgetMs = 1.5;

	private static bool? _enabled;
	private static Viewport? _viewport;
	private static bool _active;
	private static bool _tuned;
	private static long _lastCheck;

	/// <summary>Occluders made, and their triangles, for the debug channel.</summary>
	public static int Placed;
	public static long Triangles;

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
	internal static bool HasPending => Pending.Count > 0;

	/// <summary>Pumps distance-based auto occlusion culling even after prop streaming has settled.</summary>
	public static void TickAuto() => Tick();

	internal const int MinSimplifyTriangles = 120;
	internal const float TerrainMinReliefMetres = 6.0f;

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

		lock (PendingTerrain)
		{
			PendingTerrain[mesh] = new PendingTerrainMesh(hull.Vertices, hull.Indices);
		}
	}

	/// <summary>Queues a heightfield terrain chunk that already recorded an occluder shape (excluded from Auto proximity tracking).</summary>
	public static void AddTerrainChunk(GeometryInstance3D instance, ArrayMesh mesh)
	{
		if (!Enabled)
		{
			return;
		}

		bool hasShape;
		lock (PendingTerrain)
		{
			hasShape = PendingTerrain.ContainsKey(mesh);
		}
		if (!hasShape)
		{
			lock (Shapes)
			{
				hasShape = Shapes.ContainsKey(mesh);
			}
		}

		if (hasShape)
		{
			Pending.Enqueue((instance, mesh, null, false));
		}
	}

	internal static bool ShouldOccludeTerrainRelief(float heightMetres, float footprintAreaSq) =>
		heightMetres >= TerrainMinReliefMetres && footprintAreaSq >= 16f;

	internal static int[] SelectCoarsestLod(Godot.Collections.Dictionary? lods, int[] fallbackIndices)
	{
		if (lods is null || lods.Count == 0)
		{
			return fallbackIndices;
		}

		float maxEdge = float.NegativeInfinity;
		int[]? coarsest = null;
		foreach (KeyValuePair<Variant, Variant> entry in lods)
		{
			float edge = entry.Key.AsSingle();
			int[] indices = entry.Value.AsInt32Array();
			if (indices.Length >= 36 && edge > maxEdge)
			{
				maxEdge = edge;
				coarsest = indices;
			}
		}

		return coarsest ?? fallbackIndices;
	}

	/// <summary>Queues a streamed building prop for its occluders, one per placement.</summary>
	/// <param name="instance">The prop node, already holding <paramref name="mesh"/>.</param>
	/// <param name="mesh">Its model.</param>
	/// <param name="placements">A batch's instance transforms in its local space; null for a single node.</param>
	public static void Add(GeometryInstance3D instance, Mesh mesh, IReadOnlyList<Transform3D>? placements)
	{
		if (!Enabled)
		{
			return;
		}

		string modelPath = instance.HasMeta(Engine_PropStreamer.ModelPathMeta)
			? instance.GetMeta(Engine_PropStreamer.ModelPathMeta, string.Empty).AsString()
			: mesh.ResourceName;
		if (Engine_PropStreamer.IsInteriorMeshPath(modelPath))
		{
			return;
		}

		Pending.Enqueue((instance, mesh, placements, true));
	}

	/// <summary>Makes queued occluders within the frame's budget; the prop streamer calls it each frame.</summary>
	public static void Pump()
	{
		Tick();
		long start = System.Diagnostics.Stopwatch.GetTimestamp();
		while (Pending.Count > 0 &&
			System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds < BudgetMs)
		{
			(GeometryInstance3D instance, Mesh mesh, IReadOnlyList<Transform3D>? placements, bool trackForAuto) = Pending.Dequeue();
			if (GodotObject.IsInstanceValid(instance) && instance.IsInsideTree())
			{
				Place(instance, mesh, placements, trackForAuto);
			}
		}
	}

	private static void Place(GeometryInstance3D instance, Mesh mesh, IReadOnlyList<Transform3D>? placements, bool trackForAuto)
	{
		ArrayOccluder3D[] shapes = Shape(mesh);
		if (shapes.Length == 0)
		{
			return;
		}

		int count = placements?.Count ?? 1;
		for (int i = 0; i < count; i++)
		{
			foreach (ArrayOccluder3D shape in shapes)
			{
				instance.AddChild(new OccluderInstance3D
				{
					Occluder = shape,
					Transform = placements?[i] ?? Transform3D.Identity,
				});
			}
		}

		Placed += count;
		if (trackForAuto)
		{
			Track(instance, mesh, placements);
		}
		else
		{
			Tune();
		}

		// The window draws the world; the occluders mean nothing until its viewport tests them.
		if (!Auto && instance.GetViewport() is { UseOcclusionCulling: false } viewport)
		{
			viewport.UseOcclusionCulling = true;
		}
	}

	/// <summary>Tracks a building's occluders just placed for distance-based auto toggling.</summary>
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
		if (s.Rays != DefaultRays)
		{
			RenderingServer.ViewportSetOcclusionRaysPerThread(s.Rays);
		}

		if (s.BuildQuality != DefaultBuildQuality)
		{
			RenderingServer.ViewportSetOcclusionCullingBuildQuality(
				(RenderingServer.ViewportOcclusionCullingBuildQuality)s.BuildQuality);
		}

		GD.Print($"[occlusion] {Key} = {s.Mode.ToString().ToLowerInvariant()}, auto within {s.Metres:0} m, "
			+ $"{s.Rays} rays per thread, BVH quality {s.BuildQuality}");
	}

	/// <summary>Auto's check, from Pump or TickAuto each frame; inspects every quarter second.</summary>
	public static void Tick()
	{
		if (!Auto || _viewport is null)
		{
			return;
		}

		long now = System.Diagnostics.Stopwatch.GetTimestamp();
		if (System.Diagnostics.Stopwatch.GetElapsedTime(_lastCheck, now).TotalSeconds < CheckSeconds)
		{
			return;
		}

		_lastCheck = now;

		if (!GodotObject.IsInstanceValid(_viewport))
		{
			_viewport = null;
			return;
		}

		if (_viewport.GetCamera3D() is not { } camera)
		{
			return;
		}

		Vector3 eye = camera.GlobalPosition;
		float nearest = float.PositiveInfinity;
		for (int i = PlacedBoxes.Count - 1; i >= 0; i--)
		{
			(GeometryInstance3D owner, Aabb[] boxes) = PlacedBoxes[i];
			if (!GodotObject.IsInstanceValid(owner) || !owner.IsInsideTree())
			{
				PlacedBoxes.RemoveAt(i);
				continue;
			}

			foreach (Aabb box in boxes)
			{
				nearest = MathF.Min(nearest, Distance(box, eye));
			}
		}

		bool want = Decide(_active, nearest, Read.Value.Metres);
		if (want != _active)
		{
			_active = want;
			_viewport.UseOcclusionCulling = want;
			GD.Print($"[occlusion] auto {(want ? "on" : "off")}, nearest occluder "
				+ (float.IsFinite(nearest) ? $"{nearest:0} m" : "none"));
		}
	}

	internal static bool IsActiveForTests => _active;

	internal static void SetActiveForTests(bool active) => _active = active;

	/// <summary>The mesh's solid simplified border-locked triangles as occluders of at most <see cref="ChunkVertices"/> each. Main thread only.</summary>
	private static ArrayOccluder3D[] Shape(Mesh mesh)
	{
		lock (Shapes)
		{
			if (Shapes.TryGetValue(mesh, out ArrayOccluder3D[]? cached))
			{
				return cached;
			}
		}

		PendingTerrainMesh pendingTerrain;
		bool hasPendingTerrain;
		lock (PendingTerrain)
		{
			hasPendingTerrain = PendingTerrain.Remove(mesh, out pendingTerrain);
		}

		if (hasPendingTerrain)
		{
			var hullShape = new ArrayOccluder3D();
			hullShape.SetArrays(pendingTerrain.Vertices, pendingTerrain.Indices);
			System.Threading.Interlocked.Add(ref Triangles, pendingTerrain.Indices.Length / 3);
			ArrayOccluder3D[] hullResult = { hullShape };
			lock (Shapes)
			{
				Shapes[mesh] = hullResult;
			}
			return hullResult;
		}

		var shapes = new List<ArrayOccluder3D>();
		var chunkVertices = new List<Vector3>();
		var chunkIndices = new List<int>();
		var remap = new Dictionary<int, int>();
		for (int s = 0; s < mesh.GetSurfaceCount(); s++)
		{
			if ((mesh is ArrayMesh arrayMesh && arrayMesh.SurfaceGetPrimitiveType(s) != Mesh.PrimitiveType.Triangles) ||
				SeeThrough(mesh.SurfaceGetMaterial(s)))
			{
				continue;
			}

			// The builder's own CPU copy: SurfaceGetArrays is a GPU readback (Engine_MdlSurfaceArrays).
			Godot.Collections.Array arrays = Refii.Models.Engine_MdlSurfaceArrays.Of(mesh, s);
			if (arrays.Count <= (int)Mesh.ArrayType.Index ||
				arrays[(int)Mesh.ArrayType.Vertex].Obj is not Vector3[] source)
			{
				continue;
			}

			int[] rawTriangles = arrays[(int)Mesh.ArrayType.Index].Obj is int[] given && given.Length >= 3
				? given
				: Enumerable.Range(0, source.Length - source.Length % 3).ToArray();
			(Vector3[] weldedVertices, int[] weldedTriangles) = WeldPositions(source, rawTriangles);
			int[] triangles = SimplifySurfaceTriangles(weldedVertices, weldedTriangles, weldedTriangles.Length >= 4500 ? 0.06f : 0.04f);
			AppendChunked(shapes, chunkVertices, chunkIndices, remap, weldedVertices, triangles, s);
		}

		FlushChunk(shapes, chunkVertices, chunkIndices, remap);

		ArrayOccluder3D[] result = shapes.ToArray();
		lock (Shapes)
		{
			Shapes[mesh] = result;
		}
		return result;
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
			System.Threading.Interlocked.Add(ref Triangles, chunkIndices.Count / 3);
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

	/// <summary>A cutout, glass, or translucent surface, which something behind it shows through.</summary>
	internal static bool SeeThrough(Material? material)
	{
		if (material is not ShaderMaterial shader)
		{
			return material is not BaseMaterial3D std ||
				std.Transparency != BaseMaterial3D.TransparencyEnum.Disabled;
		}

		if (shader.GetShaderParameter(_alphaScissorOnName ??= "alpha_scissor_on").AsBool())
		{
			return true;
		}

		return shader.Shader is { } shaderRes && IsSeeThroughShaderPath(shaderRes.ResourcePath);
	}

	/// <summary>Forgets the shapes and resets auto culling state with the region that owned them.</summary>
	public static void Clear()
	{
		lock (Shapes)
		{
			Shapes.Clear();
		}
		lock (PendingTerrain)
		{
			PendingTerrain.Clear();
		}
		Pending.Clear();
		PlacedBoxes.Clear();
		if (_active)
		{
			_active = false;
			if (_viewport is not null && GodotObject.IsInstanceValid(_viewport))
			{
				_viewport.UseOcclusionCulling = false;
			}
		}

		_viewport = null;
		_lastCheck = 0;
		Placed = 0;
		Triangles = 0;
	}
}
