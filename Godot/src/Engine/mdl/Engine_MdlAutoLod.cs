using System;
using System.Threading;
using Godot;

namespace Refii.Models;

/// <summary>
/// Generated levels for model surfaces the 360 shipped without any (`mesh_auto_lod`, default on
/// for the Mobile renderer): coarser index lists over the same vertices from Godot's SurfaceTool
/// (meshoptimizer), the way the terrain gets its own (Engine_LevelMesh, `terrain_lod`).
/// </summary>
/// <remarks>
/// WHY. A tile-based/mobile GPU is bound by geometry, not pixels: on the Galaxy S25+ variable rate
/// shading at 2x2 took 3% off the frame while the terrain's generated levels took 9.5%, and the
/// S10e's Adreno 640 pays ~12 cycles a triangle. In Bowerstone Market 1.29M of the props' 1.68M
/// drawn triangles were in meshes with no level at all, a stall's 3,000 triangles drawn the
/// same at 80 m as at 2.
///
/// The levels sit at 0.2%, 0.8% and 3% of the surface's largest extent, keyed by that absolute
/// error as Godot's importer keys them, so a level draws once its error projects under
/// `mesh_lod_pixels`. The borders are locked, so a UV or material seam, which is a border in
/// the index list, keeps its vertices. A level that saves under 30% of the one before is not
/// kept. Skinned surfaces are left alone: their LODs would have to follow the bones. So are
/// trees, whose leaf cards a simplifier would shrink: they thin by `tree_card_lod`.
/// </remarks>
public static class Engine_MdlAutoLod
{
	private static readonly float[] Errors = { 0.002f, 0.008f, 0.03f };

	/// <summary><see cref="Errors"/> and two coarser levels under <see cref="FarKey"/>.</summary>
	private static readonly float[] FarErrors = { 0.002f, 0.008f, 0.03f, 0.08f, 0.2f };

	/// <summary>
	/// `mesh_auto_lod_far`: generated levels at 8% and 20% of the surface's extent as well. Off by default.
	/// </summary>
	/// <remarks>
	/// WHY. With Godot's rule a level draws once its error projects under the viewport threshold, so
	/// past about 4 times its extent (mesh_lod_pixels 4 on a 2340x1080 screen, a 70 degree vertical
	/// field) a surface already draws its coarsest level, 3%: a 2 m barrel from 8 m, a 10 m house
	/// from 40 m. Further out nothing coarser exists, so a higher mesh_lod_pixels changes nothing
	/// there. The coarser levels switch by the same rule, so at the threshold they look the same;
	/// the 30% rule still drops a level that saves too little.
	/// </remarks>
	public const string FarKey = "mesh_auto_lod_far";

	private static readonly float[] MidFarErrors = { 0.002f, 0.008f, 0.03f, 0.08f };

	internal const int FarMinIndices = 600;
	internal const int CoarsestFarMinIndices = 1200;
	internal const int LargeSurfaceRelaxedMinIndices = 1800;

	/// <summary>The relative errors the levels are generated at, finest first. Pure.</summary>
	public static float[] ErrorsFor(bool far) => far ? FarErrors : Errors;

	/// <summary>
	/// Surface-size-aware relative errors so small/medium surfaces skip extreme simplification
	/// errors that would collapse them to 0 indices. Pure.
	/// </summary>
	public static float[] ErrorsFor(bool far, int indexCount)
	{
		if (!far || indexCount < FarMinIndices)
		{
			return Errors;
		}

		return indexCount < CoarsestFarMinIndices ? MidFarErrors : FarErrors;
	}

	internal static int MaxRetainedPercentFor(int indexCount) =>
		indexCount >= LargeSurfaceRelaxedMinIndices ? 85 : 70;

	private static readonly Lazy<bool> _far = new(
		() => Enabled && ReadFar(),
		LazyThreadSafetyMode.ExecutionAndPublication);

	/// <summary>Whether the coarser levels are generated too; read once.</summary>
	public static bool Far => _far.Value;

	private static bool ReadFar()
	{
		try
		{
			return Refii.Core.Engine_RefiiConfig.Bool(Refii.Core.Engine_RefiiConfig.Read(out _), FarKey, true);
		}
		catch (Exception)
		{
			return true;
		}
	}

	/// <summary>Surfaces given generated levels since start-up.</summary>
	public static int Generated => Volatile.Read(ref _generated);

	private static int _generated;
	private static readonly Lazy<bool> _enabled = new(
		ReadEnabled,
		LazyThreadSafetyMode.ExecutionAndPublication);

	/// <summary>The launch setting; read once. Always false when <see cref="Refii.Core.Engine_ArrayMeshes.StripSurfaceLods"/> is active.</summary>
	public static bool Enabled => !Refii.Core.Engine_ArrayMeshes.StripSurfaceLods && _enabled.Value;

	private static readonly Lazy<bool> _skinned = new(
		() => Enabled && ReadSkinned(),
		LazyThreadSafetyMode.ExecutionAndPublication);

	/// <summary>
	/// `mesh_auto_lod_skinned`: skinned surfaces (characters) get generated levels too. The levels
	/// index the surface's own vertices, so the skin weights are untouched and the bones still move
	/// every vertex; the error is measured in the rest pose. Off by default while it is measured.
	/// </summary>
	public static bool Skinned => _skinned.Value;

	/// <summary>The refii.toml key of <see cref="Skinned"/>.</summary>
	public const string SkinnedKey = "mesh_auto_lod_skinned";

	private static bool ReadSkinned()
	{
		try
		{
			return Refii.Core.Engine_RefiiConfig.Bool(Refii.Core.Engine_RefiiConfig.Read(out _), SkinnedKey, false);
		}
		catch (Exception)
		{
			return false;
		}
	}

	private static bool ReadEnabled()
	{
		try
		{
			return Refii.Core.Engine_RefiiConfig.Bool(Refii.Core.Engine_RefiiConfig.Read(out _), "mesh_auto_lod", true);
		}
		catch (Exception)
		{
			return true;
		}
	}

	/// <summary>Counts triangles with distinct vertices and non-zero area so degenerate surfaces skip LOD generation.</summary>
	internal static int CountNonDegenerateTriangles(ReadOnlySpan<Vector3> vertices, ReadOnlySpan<int> indices)
	{
		int count = 0;
		for (int t = 0; t + 2 < indices.Length; t += 3)
		{
			int i0 = indices[t];
			int i1 = indices[t + 1];
			int i2 = indices[t + 2];
			if ((uint)i0 >= (uint)vertices.Length ||
				(uint)i1 >= (uint)vertices.Length ||
				(uint)i2 >= (uint)vertices.Length ||
				i0 == i1 || i1 == i2 || i0 == i2)
			{
				continue;
			}

			Vector3 e1 = vertices[i1] - vertices[i0];
			Vector3 e2 = vertices[i2] - vertices[i0];
			if (e1.Cross(e2).LengthSquared() > 1e-12f)
			{
				count++;
			}
		}

		return count;
	}

	/// <summary>The surface's generated levels, or null when it is too small or none is worth keeping.</summary>
	/// <param name="vertices">The surface's positions.</param>
	/// <param name="indexCount">How many indices it has.</param>
	/// <param name="surface">Its arrays so far, of which the positions, normals and indices (in the
	/// winding the surface is added with) are read.</param>
	internal static Engine_MdlSurfaceArrays.Levels? Generate(ReadOnlySpan<Vector3> vertices, int indexCount, Godot.Collections.Array surface) =>
		GenerateFor(vertices, indexCount, surface, Far);

	/// <summary><see cref="Generate"/> with the far levels stated rather than read from the setting.</summary>
	/// <param name="minIndices">The fewest indices a surface needs to get levels.</param>
	internal static Engine_MdlSurfaceArrays.Levels? GenerateFor(ReadOnlySpan<Vector3> vertices, int indexCount, Godot.Collections.Array surface, bool far, int minIndices = 180)
	{
		if (indexCount < minIndices || vertices.Length < 4 || indexCount % 3 != 0)
		{
			return null;
		}

		Vector3 min = vertices[0], max = vertices[0];
		foreach (Vector3 v in vertices)
		{
			min = min.Min(v);
			max = max.Max(v);
		}

		Vector3 size = max - min;
		float extent = Math.Max(size.X, Math.Max(size.Y, size.Z));
		if (!(extent > 0f))
		{
			return null;
		}

		int[]? sourceIndices = surface[(int)Mesh.ArrayType.Index].Obj as int[];
		if (sourceIndices is not null && CountNonDegenerateTriangles(vertices, sourceIndices) < 12)
		{
			return null;
		}

		// Positions and normals only: the levels index the surface's own vertices, so nothing
		// else needs to reach the simplifier. They are the surface's own packed arrays, not copies.
		var arrays = new Godot.Collections.Array();
		arrays.Resize((int)Mesh.ArrayType.Max);
		foreach (Mesh.ArrayType kept in new[] { Mesh.ArrayType.Vertex, Mesh.ArrayType.Normal, Mesh.ArrayType.Index })
		{
			arrays[(int)kept] = surface[(int)kept];
		}

		using var tool = new SurfaceTool();
		tool.CreateFromArrays(arrays);
		GC.KeepAlive(arrays);

		// FINEST FIRST: generate progressively coarser levels and stop immediately once a level
		// drops at or below 36 indices (12 triangles) or twice fails to simplify below the source
		// count, so coarser thresholds never collapse small/thin surfaces to 0 indices and trigger
		// Godot's `Condition "index_count == 0"` error.
		float[] errors = ErrorsFor(far, indexCount);
		int maxKeepPct = MaxRetainedPercentFor(indexCount);
		var generated = new int[errors.Length][];
		int unchangedRuns = 0;
		for (int e = 0; e < errors.Length; e++)
		{
			// SurfaceTool.GenerateLod is intentionally used here for direct index-array simplification
			// per error threshold without round-tripping through ImporterMesh.GenerateLods.
#pragma warning disable CS0618
			int[] level = tool.GenerateLod(errors[e], 36);
#pragma warning restore CS0618
			generated[e] = level;
			if (level is null || level.Length <= 36)
			{
				break;
			}

			if (level.Length >= indexCount)
			{
				if (++unchangedRuns >= 2)
				{
					break;
				}
			}
			else
			{
				unchangedRuns = 0;
			}
		}

		Engine_MdlSurfaceArrays.Levels? levels = null;
		int previous = indexCount;
		for (int e = 0; e < errors.Length; e++)
		{
			int[]? level = generated[e];
			if (level is null || level.Length < 3 || level.Length > previous * maxKeepPct / 100)
			{
				continue;
			}

			levels ??= new Engine_MdlSurfaceArrays.Levels();
			levels.Add(errors[e] * extent, level);
			previous = level.Length;
		}

		if (levels is not null)
		{
			Interlocked.Increment(ref _generated);
		}

		return levels;
	}
}
