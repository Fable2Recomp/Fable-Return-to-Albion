using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Godot;
using Refii.Level;
using Refii.Models;
using Refii.Textures;

namespace Refii.Lighting;

public static partial class Engine_LevelShadowMaps
{
	// ============================================================================================
	// Offline BVH & Parallel Octahedral Raytracer
	// ============================================================================================

	public readonly struct BvhTriangle
	{
		public const uint FlagShadowCaster = 1u;
		public const uint FlagTerrain = 2u;
		public const uint FlagAoOccluder = 4u;
		public const uint FlagVista = 8u;
		public const uint DefaultFlags = FlagShadowCaster | FlagAoOccluder;
		public const uint DefaultAlbedoRgb8 = 0x86827Au;

		// Only the corners and packed flags+albedo are stored (40 bytes, zero extra RAM/VRAM).
		public readonly Vector3 V0;
		private readonly Vector3 _b;
		private readonly Vector3 _c;
		private readonly uint _flagsAndAlbedo;

		public uint Flags => _flagsAndAlbedo & 0xFFu;
		public uint AlbedoRgb8 => _flagsAndAlbedo >> 8;

		public Vector3 Edge1 => _b - V0;
		public Vector3 Edge2 => _c - V0;

		public Vector3 Normal
		{
			get
			{
				Vector3 cross = Edge1.Cross(Edge2);
				float lenSq = cross.LengthSquared();
				return lenSq > 1e-12f ? cross / MathF.Sqrt(lenSq) : Vector3.Up;
			}
		}

		public Vector3 Min => new(
			MathF.Min(V0.X, MathF.Min(_b.X, _c.X)),
			MathF.Min(V0.Y, MathF.Min(_b.Y, _c.Y)),
			MathF.Min(V0.Z, MathF.Min(_b.Z, _c.Z)));

		public Vector3 Max => new(
			MathF.Max(V0.X, MathF.Max(_b.X, _c.X)),
			MathF.Max(V0.Y, MathF.Max(_b.Y, _c.Y)),
			MathF.Max(V0.Z, MathF.Max(_b.Z, _c.Z)));

		public Vector3 Centroid => (V0 + _b + _c) * (1.0f / 3.0f);

		public BvhTriangle(Vector3 a, Vector3 b, Vector3 c, uint flags = DefaultFlags, uint albedoRgb8 = DefaultAlbedoRgb8)
		{
			V0 = a;
			_b = b;
			_c = c;
			_flagsAndAlbedo = (flags & 0xFFu) | ((albedoRgb8 & 0xFFFFFFu) << 8);
		}
	}

	public sealed class BvhTree
	{
		/// <summary>Subtree presence bit: at least one descendant triangle carries <see cref="BvhTriangle.FlagShadowCaster"/>.</summary>
		public const uint SubtreeHasShadowCaster = 1u;

		/// <summary>Subtree presence bit: at least one descendant triangle carries both <see cref="BvhTriangle.FlagAoOccluder"/> and <see cref="BvhTriangle.FlagTerrain"/>.</summary>
		public const uint SubtreeHasTerrainAo = 2u;

		/// <summary>Subtree presence bit: at least one non-terrain descendant triangle carries <see cref="BvhTriangle.FlagAoOccluder"/>.</summary>
		public const uint SubtreeHasPropAo = 4u;

		private struct Node
		{
			public Vector3 Min;
			public Vector3 Max;
			public int LeftOrFirst;
			public int Count; // > 0 for leaf (1..4), <= 0 for internal node (-subtreeMask; Right = LeftOrFirst + 1)
		}

		private readonly record struct SubtreeSummary(uint Mask, bool HasProps, Vector3 PropMin, Vector3 PropMax);

		private readonly record struct TriBounds(Vector3 Min, Vector3 Max, Vector3 Centroid);

		private BvhTriangle[] _triangles;
		private Node[] _nodes;
		private int _nodeCount;
		private int _activeBuildTasks;

		public int TriangleCount => _triangles.Length;
		public int NodeCount => _nodeCount;
		public ReadOnlySpan<BvhTriangle> Triangles => _triangles;
		public Vector3 RootMin => _nodeCount > 0 ? _nodes[0].Min : Vector3.Zero;
		public Vector3 RootMax => _nodeCount > 0 ? _nodes[0].Max : Vector3.Zero;

		/// <summary>Whether the tree contains at least one non-terrain triangle (<c>(Flags &amp; FlagTerrain) == 0</c>).</summary>
		public bool HasPropBounds { get; }

		/// <summary>Minimum world-space AABB corner across all non-terrain triangles in this BVH.</summary>
		public Vector3 PropMin { get; }

		/// <summary>Maximum world-space AABB corner across all non-terrain triangles in this BVH.</summary>
		public Vector3 PropMax { get; }

		/// <summary>Maps a triangle's <see cref="BvhTriangle.Flags"/> to its subtree presence bitmask (<c>1u | 2u | 4u</c>).</summary>
		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		public static uint SubtreeBitForTriangleFlags(uint triFlags)
		{
			uint mask = (triFlags & BvhTriangle.FlagShadowCaster) != 0u ? SubtreeHasShadowCaster : 0u;
			if ((triFlags & BvhTriangle.FlagAoOccluder) != 0u)
			{
				mask |= (triFlags & BvhTriangle.FlagTerrain) != 0u ? SubtreeHasTerrainAo : SubtreeHasPropAo;
			}

			return mask;
		}

		/// <summary>Bytes of the GPU node buffer: 32 a node (min, first-or-left, max, count).</summary>
		public int GpuNodeBytes => _nodeCount > 0 && _triangles.Length > 0 ? _nodeCount * 32 : 32;

		/// <summary>Bytes of the GPU triangle buffer: 64 a triangle (v0, edge1, edge2, normal and flags).</summary>
		public int GpuTriangleBytes => _nodeCount > 0 && _triangles.Length > 0 ? _triangles.Length * 64 : 64;

		public void ExportGpuBuffers(out byte[] nodeBytes, out byte[] triBytes)
		{
			nodeBytes = new byte[GpuNodeBytes];
			triBytes = new byte[GpuTriangleBytes];
			WriteGpuNodes(0, nodeBytes);
			WriteGpuTriangles(0, triBytes);
		}

		/// <summary>Writes nodes from <paramref name="first"/> into <paramref name="dest"/> (32 bytes a node), so a
		/// buffer can be uploaded in pieces instead of from one array of its full size.</summary>
		public void WriteGpuNodes(int first, Span<byte> dest)
		{
			if (_nodeCount <= 0 || _triangles.Length == 0)
			{
				dest.Clear();
				return;
			}

			Span<float> nFloats = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(dest);
			Span<int> nInts = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, int>(dest);
			int count = dest.Length / 32;
			for (int k = 0; k < count; k++)
			{
				ref readonly Node n = ref _nodes[first + k];
				int o = k * 8;
				nFloats[o] = n.Min.X;
				nFloats[o + 1] = n.Min.Y;
				nFloats[o + 2] = n.Min.Z;
				nInts[o + 3] = n.LeftOrFirst;
				nFloats[o + 4] = n.Max.X;
				nFloats[o + 5] = n.Max.Y;
				nFloats[o + 6] = n.Max.Z;
				nInts[o + 7] = n.Count;
			}
		}

		/// <summary>Writes triangles from <paramref name="first"/> into <paramref name="dest"/> (64 bytes a triangle),
		/// packing unpacked linear diffuse bounce albedo into the 3 existing <c>.w</c> padding floats.</summary>
		public void WriteGpuTriangles(int first, Span<byte> dest)
		{
			if (_nodeCount <= 0 || _triangles.Length == 0)
			{
				dest.Clear();
				return;
			}

			const float inv255 = 1.0f / 255.0f;
			Span<float> tFloats = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(dest);
			Span<uint> tUints = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, uint>(dest);
			int count = dest.Length / 64;
			for (int k = 0; k < count; k++)
			{
				ref readonly BvhTriangle t = ref _triangles[first + k];
				int o = k * 16;
				Vector3 edge1 = t.Edge1;
				Vector3 edge2 = t.Edge2;
				Vector3 normal = t.Normal;
				uint rgb = t.AlbedoRgb8;
				float ar = ((rgb >> 16) & 0xFFu) * inv255;
				float ag = ((rgb >> 8) & 0xFFu) * inv255;
				float ab = (rgb & 0xFFu) * inv255;
				tFloats[o] = t.V0.X;
				tFloats[o + 1] = t.V0.Y;
				tFloats[o + 2] = t.V0.Z;
				tFloats[o + 3] = ar * ar;
				tFloats[o + 4] = edge1.X;
				tFloats[o + 5] = edge1.Y;
				tFloats[o + 6] = edge1.Z;
				tFloats[o + 7] = ag * ag;
				tFloats[o + 8] = edge2.X;
				tFloats[o + 9] = edge2.Y;
				tFloats[o + 10] = edge2.Z;
				tFloats[o + 11] = ab * ab;
				tFloats[o + 12] = normal.X;
				tFloats[o + 13] = normal.Y;
				tFloats[o + 14] = normal.Z;
				tUints[o + 15] = t.Flags;
			}
		}

		public BvhTree(List<BvhTriangle> sourceTriangles)
			: this(sourceTriangles.ToArray())
		{
		}

		/// <summary>Builds over <paramref name="triangles"/>, which the tree takes over and reorders.</summary>
		public BvhTree(BvhTriangle[] triangles)
		{
			_triangles = triangles;
			if (_triangles.Length == 0)
			{
				_nodes = Array.Empty<Node>();
				return;
			}

			int count = _triangles.Length;
			var indices = new int[count];
			var bounds = new TriBounds[count];
			if (count >= 8192)
			{
				Parallel.For(0, count, i =>
				{
					indices[i] = i;
					ref readonly BvhTriangle tri = ref _triangles[i];
					bounds[i] = new TriBounds(tri.Min, tri.Max, tri.Centroid);
				});
			}
			else
			{
				for (int i = 0; i < count; i++)
				{
					indices[i] = i;
					ref readonly BvhTriangle tri = ref _triangles[i];
					bounds[i] = new TriBounds(tri.Min, tri.Max, tri.Centroid);
				}
			}

			_nodes = new Node[Math.Max(1, count * 2)];
			_nodeCount = 1;
			_activeBuildTasks = 0;
			int maxParallelTasks = Math.Max(4, System.Environment.ProcessorCount * 2);
			SubtreeSummary rootSummary = BuildRecursive(0, 0, count, 0, indices, bounds, maxParallelTasks);

			var reordered = new BvhTriangle[count];
			if (count >= 8192)
			{
				Parallel.For(0, count, i => reordered[i] = _triangles[indices[i]]);
			}
			else
			{
				for (int i = 0; i < count; i++)
				{
					reordered[i] = _triangles[indices[i]];
				}
			}
			_triangles = reordered;

			HasPropBounds = rootSummary.HasProps;
			PropMin = rootSummary.HasProps ? rootSummary.PropMin : Vector3.Zero;
			PropMax = rootSummary.HasProps ? rootSummary.PropMax : Vector3.Zero;

			// The build reserves the worst case, two nodes a triangle; give back what it did not use.
			if (_nodeCount < _nodes.Length)
			{
				Array.Resize(ref _nodes, _nodeCount);
			}
		}

		private SubtreeSummary MakeLeaf(int nodeIdx, int start, int count, int[] indices, TriBounds[] bounds)
		{
			_nodes[nodeIdx].LeftOrFirst = start;
			_nodes[nodeIdx].Count = count;

			uint mask = 0u;
			bool hasProps = false;
			Vector3 pMin = new(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity);
			Vector3 pMax = new(float.NegativeInfinity, float.NegativeInfinity, float.NegativeInfinity);
			int end = start + count;
			for (int i = start; i < end; i++)
			{
				int triIdx = indices[i];
				ref readonly BvhTriangle tri = ref _triangles[triIdx];
				mask |= SubtreeBitForTriangleFlags(tri.Flags);
				if ((tri.Flags & (BvhTriangle.FlagTerrain | BvhTriangle.FlagVista)) == 0u)
				{
					hasProps = true;
					ref readonly TriBounds tb = ref bounds[triIdx];
					pMin = pMin.Min(tb.Min);
					pMax = pMax.Max(tb.Max);
				}
			}

			return new SubtreeSummary(mask, hasProps, pMin, pMax);
		}

		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		private static float HalfSurfaceArea(Vector3 bMin, Vector3 bMax)
		{
			Vector3 d = bMax - bMin;
			if (d.X < 0.0f || d.Y < 0.0f || d.Z < 0.0f)
			{
				return 0.0f;
			}

			return (d.X * d.Y) + (d.Y * d.Z) + (d.Z * d.X);
		}

		private SubtreeSummary BuildRecursive(
			int nodeIdx, int start, int count, int depth, int[] indices, TriBounds[] bounds,
			int maxParallelTasks)
		{
			Vector3 bMin = new(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity);
			Vector3 bMax = new(float.NegativeInfinity, float.NegativeInfinity, float.NegativeInfinity);
			Vector3 cMin = bMin;
			Vector3 cMax = bMax;

			int end = start + count;
			for (int i = start; i < end; i++)
			{
				ref readonly TriBounds tb = ref bounds[indices[i]];
				bMin = bMin.Min(tb.Min);
				bMax = bMax.Max(tb.Max);
				cMin = cMin.Min(tb.Centroid);
				cMax = cMax.Max(tb.Centroid);
			}

			_nodes[nodeIdx].Min = bMin;
			_nodes[nodeIdx].Max = bMax;

			if (count <= 4 || depth >= 30)
			{
				return MakeLeaf(nodeIdx, start, count, indices, bounds);
			}

			Vector3 extent = cMax - cMin;
			float maxExtent = MathF.Max(extent.X, MathF.Max(extent.Y, extent.Z));
			if (maxExtent <= 1e-6f)
			{
				if (count <= 8)
				{
					return MakeLeaf(nodeIdx, start, count, indices, bounds);
				}

				int halfMid = start + (count >> 1);
				return SplitAtMid(nodeIdx, start, end, count, depth, halfMid, indices, bounds, maxParallelTasks);
			}

			int bestAxis = 0;
			if (extent.Y > extent.X && extent.Y >= extent.Z)
			{
				bestAxis = 1;
			}
			else if (extent.Z > extent.X && extent.Z >= extent.Y)
			{
				bestAxis = 2;
			}

			float bestSplitPos = bestAxis == 0
				? (cMin.X + cMax.X) * 0.5f
				: bestAxis == 1
					? (cMin.Y + cMax.Y) * 0.5f
					: (cMin.Z + cMax.Z) * 0.5f;

			// 8-bin Surface Area Heuristic (SAH) across active centroid axes to isolate large architectural/terrain
			// triangles from dense prop clusters, cutting GPU shadow and AO ray-node intersections by ~2-3x.
			if (count >= 10)
			{
				const int Bins = 8;
				Span<Vector3> binMin = stackalloc Vector3[Bins];
				Span<Vector3> binMax = stackalloc Vector3[Bins];
				Span<int> binCount = stackalloc int[Bins];
				Span<float> leftArea = stackalloc float[Bins - 1];
				Span<int> leftSum = stackalloc int[Bins - 1];

				float bestSahCost = float.PositiveInfinity;
				Vector3 posInf = new(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity);
				Vector3 negInf = new(float.NegativeInfinity, float.NegativeInfinity, float.NegativeInfinity);

				for (int candAxis = 0; candAxis < 3; candAxis++)
				{
					float axisExtent = candAxis == 0 ? extent.X : candAxis == 1 ? extent.Y : extent.Z;
					if (axisExtent < maxExtent * 0.35f || axisExtent <= 1e-5f)
					{
						continue;
					}

					float axisMin = candAxis == 0 ? cMin.X : candAxis == 1 ? cMin.Y : cMin.Z;
					float scale = Bins / axisExtent;

					for (int b = 0; b < Bins; b++)
					{
						binMin[b] = posInf;
						binMax[b] = negInf;
						binCount[b] = 0;
					}

					for (int i = start; i < end; i++)
					{
						ref readonly TriBounds tb = ref bounds[indices[i]];
						float c = candAxis == 0 ? tb.Centroid.X : candAxis == 1 ? tb.Centroid.Y : tb.Centroid.Z;
						int bin = (int)((c - axisMin) * scale);
						if (bin < 0) bin = 0;
						else if (bin >= Bins) bin = Bins - 1;

						binCount[bin]++;
						binMin[bin] = binMin[bin].Min(tb.Min);
						binMax[bin] = binMax[bin].Max(tb.Max);
					}

					Vector3 curLMin = posInf;
					Vector3 curLMax = negInf;
					int curLCount = 0;
					for (int s = 0; s < Bins - 1; s++)
					{
						if (binCount[s] > 0)
						{
							curLCount += binCount[s];
							curLMin = curLMin.Min(binMin[s]);
							curLMax = curLMax.Max(binMax[s]);
						}

						leftSum[s] = curLCount;
						leftArea[s] = curLCount > 0 ? HalfSurfaceArea(curLMin, curLMax) : 0.0f;
					}

					Vector3 curRMin = posInf;
					Vector3 curRMax = negInf;
					int curRCount = 0;
					for (int s = Bins - 2; s >= 0; s--)
					{
						int rBin = s + 1;
						if (binCount[rBin] > 0)
						{
							curRCount += binCount[rBin];
							curRMin = curRMin.Min(binMin[rBin]);
							curRMax = curRMax.Max(binMax[rBin]);
						}

						int lCount = leftSum[s];
						if (lCount > 0 && curRCount > 0)
						{
							float rArea = HalfSurfaceArea(curRMin, curRMax);
							float cost = (leftArea[s] * lCount) + (rArea * curRCount);
							if (cost < bestSahCost)
							{
								bestSahCost = cost;
								bestAxis = candAxis;
								bestSplitPos = axisMin + ((s + 1) * (axisExtent * (1.0f / Bins)));
							}
						}
					}
				}

				if (count <= 6)
				{
					float parentArea = MathF.Max(HalfSurfaceArea(bMin, bMax), 1e-8f);
					float leafCost = parentArea * count;
					if (bestSahCost >= leafCost * 0.95f)
					{
						return MakeLeaf(nodeIdx, start, count, indices, bounds);
					}
				}
			}

			int mid = start;
			for (int i = start; i < end; i++)
			{
				ref readonly TriBounds tb = ref bounds[indices[i]];
				float c = bestAxis == 0
					? tb.Centroid.X
					: bestAxis == 1
						? tb.Centroid.Y
						: tb.Centroid.Z;
				if (c < bestSplitPos)
				{
					(indices[i], indices[mid]) = (indices[mid], indices[i]);
					mid++;
				}
			}

			if (mid == start || mid == end)
			{
				mid = start + (count >> 1);
			}

			return SplitAtMid(nodeIdx, start, end, count, depth, mid, indices, bounds, maxParallelTasks);
		}

		private SubtreeSummary SplitAtMid(
			int nodeIdx, int start, int end, int count, int depth, int mid, int[] indices, TriBounds[] bounds,
			int maxParallelTasks)
		{
			int leftIdx = System.Threading.Interlocked.Add(ref _nodeCount, 2) - 2;
			if (leftIdx + 2 > _nodes.Length)
			{
				System.Threading.Interlocked.Add(ref _nodeCount, -2);
				return MakeLeaf(nodeIdx, start, count, indices, bounds);
			}

			SubtreeSummary leftSummary = default;
			SubtreeSummary rightSummary = default;
			bool runParallel = false;
			if (count >= 32768 && System.Environment.ProcessorCount > 2)
			{
				int claimed = System.Threading.Interlocked.Increment(ref _activeBuildTasks);
				if (claimed <= maxParallelTasks)
				{
					runParallel = true;
				}
				else
				{
					System.Threading.Interlocked.Decrement(ref _activeBuildTasks);
				}
			}

			if (runParallel)
			{
				try
				{
					Parallel.Invoke(
						() => leftSummary = BuildRecursive(leftIdx, start, mid - start, depth + 1, indices, bounds, maxParallelTasks),
						() => rightSummary = BuildRecursive(leftIdx + 1, mid, end - mid, depth + 1, indices, bounds, maxParallelTasks));
				}
				finally
				{
					System.Threading.Interlocked.Decrement(ref _activeBuildTasks);
				}
			}
			else
			{
				leftSummary = BuildRecursive(leftIdx, start, mid - start, depth + 1, indices, bounds, maxParallelTasks);
				rightSummary = BuildRecursive(leftIdx + 1, mid, end - mid, depth + 1, indices, bounds, maxParallelTasks);
			}

			uint combinedMask = leftSummary.Mask | rightSummary.Mask;
			_nodes[nodeIdx].LeftOrFirst = leftIdx;
			_nodes[nodeIdx].Count = -(int)combinedMask;

			bool hasProps = leftSummary.HasProps || rightSummary.HasProps;
			Vector3 pMin = leftSummary.HasProps && rightSummary.HasProps
				? leftSummary.PropMin.Min(rightSummary.PropMin)
				: leftSummary.HasProps ? leftSummary.PropMin : rightSummary.PropMin;
			Vector3 pMax = leftSummary.HasProps && rightSummary.HasProps
				? leftSummary.PropMax.Max(rightSummary.PropMax)
				: leftSummary.HasProps ? leftSummary.PropMax : rightSummary.PropMax;
			return new SubtreeSummary(combinedMask, hasProps, pMin, pMax);
		}

		/// <summary>
		/// Builds a compact cropped SAH <see cref="BvhTree"/> containing only AO-participating triangles
		/// (<c>FlagAoOccluder | FlagTerrain</c>) whose XZ bounds overlap the cropped AO rectangle expanded by
		/// <paramref name="margin"/> meters. Returns <see langword="this"/> when pruning saves fewer than 15% of triangles.
		/// </summary>
		public BvhTree BuildCroppedAoBvh(
			float cropOriginLocalX,
			float cropOriginLocalZ,
			float cropSpanX,
			float cropSpanZ,
			float margin)
		{
			if (_triangles.Length < 4096)
			{
				return this;
			}

			// World X is mirrored (-localX), so local [origin .. origin + span] maps to world [-(origin + span) .. -origin].
			float minWX = -(cropOriginLocalX + cropSpanX) - margin;
			float maxWX = -cropOriginLocalX + margin;
			float minWZ = cropOriginLocalZ - margin;
			float maxWZ = cropOriginLocalZ + cropSpanZ + margin;
			const uint aoMask = BvhTriangle.FlagAoOccluder | BvhTriangle.FlagTerrain;

			var kept = new List<BvhTriangle>(_triangles.Length / 2);
			for (int i = 0; i < _triangles.Length; i++)
			{
				ref readonly BvhTriangle tri = ref _triangles[i];
				if ((tri.Flags & aoMask) == 0u)
				{
					continue;
				}

				if (tri.Max.X < minWX || tri.Min.X > maxWX || tri.Max.Z < minWZ || tri.Min.Z > maxWZ)
				{
					continue;
				}

				kept.Add(tri);
			}

			if (kept.Count == 0 || kept.Count > (_triangles.Length * 85) / 100)
			{
				return this;
			}

			return new BvhTree(kept.ToArray());
		}

		/// <summary>
		/// Precomputes a <paramref name="gridRes"/>x<paramref name="gridRes"/> 2D XZ lookup table of
		/// <c>(aoSubtreeRoot, propColSubtreeRoot)</c> pairs over the cropped AO rectangle so the GPU compute
		/// shader never performs global top-down <c>find_local_root</c> walks per texel.
		/// </summary>
		public int[] BuildXzSubtreeGrid(
			float cropOriginLocalX,
			float cropOriginLocalZ,
			float cropSpanX,
			float cropSpanZ,
			float aoRadius,
			int gridRes = 256)
		{
			int res = Math.Clamp(gridRes, 8, 512);
			var grid = new int[res * res * 2];
			if (_triangles.Length == 0 || _nodeCount <= 0)
			{
				Array.Fill(grid, -1);
				return grid;
			}

			float minY = RootMin.Y - 1.0f;
			float maxY = RootMax.Y + 1.0f;
			float cellSpanX = MathF.Max(cropSpanX, 1e-4f) / res;
			float cellSpanZ = MathF.Max(cropSpanZ, 1e-4f) / res;
			float aoPad = MathF.Max(0.1f, aoRadius + 0.06f);

			Parallel.For(0, res, gz =>
			{
				float lz0 = cropOriginLocalZ + (gz * cellSpanZ);
				float lz1 = lz0 + cellSpanZ;
				int rowBase = gz * res * 2;
				for (int gx = 0; gx < res; gx++)
				{
					float lx0 = cropOriginLocalX + (gx * cellSpanX);
					float lx1 = lx0 + cellSpanX;
					float wx0 = -lx1;
					float wx1 = -lx0;

					int aoRoot = FindLocalSubtreeRoot(
						new Vector3(wx0 - aoPad, minY, lz0 - aoPad),
						new Vector3(wx1 + aoPad, maxY, lz1 + aoPad),
						SubtreeHasPropAo | SubtreeHasTerrainAo);
					int colRoot = aoRoot >= 0
						? FindLocalSubtreeRoot(
							new Vector3(wx0 - 0.04f, minY, lz0 - 0.04f),
							new Vector3(wx1 + 0.04f, maxY, lz1 + 0.04f),
							SubtreeHasPropAo)
						: -1;

					int cellIdx = rowBase + (gx * 2);
					grid[cellIdx] = aoRoot;
					grid[cellIdx + 1] = colRoot;
				}
			});

			return grid;
		}

		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		private static bool OverlapsAabb(in Node node, Vector3 boxMin, Vector3 boxMax) =>
			node.Max.X >= boxMin.X && node.Min.X <= boxMax.X &&
			node.Max.Y >= boxMin.Y && node.Min.Y <= boxMax.Y &&
			node.Max.Z >= boxMin.Z && node.Min.Z <= boxMax.Z;

		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		private bool NodeMatchesSubtreeMask(in Node node, uint requiredSubtreeMask)
		{
			if (requiredSubtreeMask == 0u)
			{
				return true;
			}

			if (node.Count <= 0)
			{
				return ((uint)(-node.Count) & requiredSubtreeMask) != 0u;
			}

			int end = node.LeftOrFirst + node.Count;
			for (int i = node.LeftOrFirst; i < end; i++)
			{
				if ((SubtreeBitForTriangleFlags(_triangles[i].Flags) & requiredSubtreeMask) != 0u)
				{
					return true;
				}
			}

			return false;
		}

		/// <summary>
		/// Descends from the root while at most one child overlaps <c>[boxMin, boxMax]</c> and carries
		/// <paramref name="requiredSubtreeMask"/>. Returns <c>-1</c> if no matching triangles overlap the box,
		/// or the deepest single enclosing node index (<c>&gt;= 0</c>) from which all bounded rays can start.
		/// </summary>
		public int FindLocalSubtreeRoot(Vector3 boxMin, Vector3 boxMax, uint requiredSubtreeMask = 0u)
		{
			if (_triangles.Length == 0 || _nodeCount <= 0)
			{
				return -1;
			}

			if (!OverlapsAabb(in _nodes[0], boxMin, boxMax) || !NodeMatchesSubtreeMask(in _nodes[0], requiredSubtreeMask))
			{
				return -1;
			}

			int cur = 0;
			for (int step = 0; step < 64; step++)
			{
				ref readonly Node node = ref _nodes[cur];
				if (node.Count > 0)
				{
					return cur;
				}

				int leftIdx = node.LeftOrFirst;
				int rightIdx = leftIdx + 1;
				bool hitL = OverlapsAabb(in _nodes[leftIdx], boxMin, boxMax) &&
				            NodeMatchesSubtreeMask(in _nodes[leftIdx], requiredSubtreeMask);
				bool hitR = OverlapsAabb(in _nodes[rightIdx], boxMin, boxMax) &&
				            NodeMatchesSubtreeMask(in _nodes[rightIdx], requiredSubtreeMask);
				if (hitL && hitR)
				{
					return cur;
				}

				if (hitL)
				{
					cur = leftIdx;
					continue;
				}

				if (hitR)
				{
					cur = rightIdx;
					continue;
				}

				return -1;
			}

			return cur;
		}

		/// <summary>
		/// Collects all triangles whose AABB intersects the axis-aligned bounding box [boxMin, boxMax].
		/// Used to build a tiny per-light local BVH before tracing that light's octahedral tile.
		/// </summary>
		public void CollectInBounds(Vector3 boxMin, Vector3 boxMax, List<BvhTriangle> into, uint requiredFlags = 0u)
		{
			if (_triangles.Length == 0)
			{
				return;
			}

			Span<int> stack = stackalloc int[64];
			int sp = 0;
			stack[sp++] = 0;

			while (sp > 0)
			{
				ref readonly Node node = ref _nodes[stack[--sp]];
				if (node.Max.X < boxMin.X || node.Min.X > boxMax.X ||
				    node.Max.Y < boxMin.Y || node.Min.Y > boxMax.Y ||
				    node.Max.Z < boxMin.Z || node.Min.Z > boxMax.Z)
				{
					continue;
				}

				if (node.Count > 0)
				{
					int end = node.LeftOrFirst + node.Count;
					for (int i = node.LeftOrFirst; i < end; i++)
					{
						ref readonly BvhTriangle tri = ref _triangles[i];
						if (requiredFlags != 0u && (tri.Flags & requiredFlags) != requiredFlags)
						{
							continue;
						}

						if (tri.Max.X >= boxMin.X && tri.Min.X <= boxMax.X &&
						    tri.Max.Y >= boxMin.Y && tri.Min.Y <= boxMax.Y &&
						    tri.Max.Z >= boxMin.Z && tri.Min.Z <= boxMax.Z)
						{
							into.Add(tri);
						}
					}
				}
				else if (sp + 2 <= stack.Length)
				{
					stack[sp++] = node.LeftOrFirst + 1;
					stack[sp++] = node.LeftOrFirst;
				}
			}
		}

		/// <summary>
		/// Traces a ray from <paramref name="origin"/> along unit <paramref name="dir"/> over
		/// [tMin, tMax] and returns the closest hit distance and geometric surface normal for triangles
		/// satisfying <c>(tri.Flags &amp; flagMask) == flagExpected</c>, optionally starting at a narrowed
		/// <paramref name="startNode"/> and pruning internal nodes with <paramref name="requiredSubtreeMask"/>.
		/// </summary>
		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		public bool TraceClosestHit(
			Vector3 origin,
			Vector3 dir,
			float tMin,
			float tMax,
			out float hitDist,
			out Vector3 hitNormal,
			uint flagMask = BvhTriangle.FlagShadowCaster,
			uint flagExpected = BvhTriangle.FlagShadowCaster,
			int startNode = 0,
			uint requiredSubtreeMask = 0u)
		{
			hitDist = tMax;
			hitNormal = Vector3.Up;
			if (_triangles.Length == 0 || _nodeCount <= 0 || startNode < 0 || startNode >= _nodeCount)
			{
				return false;
			}

			float invX = MathF.Abs(dir.X) > 1e-8f ? 1.0f / dir.X : MathF.CopySign(1e8f, dir.X);
			float invY = MathF.Abs(dir.Y) > 1e-8f ? 1.0f / dir.Y : MathF.CopySign(1e8f, dir.Y);
			float invZ = MathF.Abs(dir.Z) > 1e-8f ? 1.0f / dir.Z : MathF.CopySign(1e8f, dir.Z);

			if (!IntersectAabb(origin, invX, invY, invZ, _nodes[startNode].Min, _nodes[startNode].Max, tMin, hitDist, out _))
			{
				return false;
			}

			Span<int> stack = stackalloc int[64];
			Span<float> tstack = stackalloc float[64];
			int sp = 0;
			int nodeIdx = startNode;
			bool anyHit = false;

			while (true)
			{
				ref readonly Node node = ref _nodes[nodeIdx];
				if (node.Count > 0)
				{
					int end = node.LeftOrFirst + node.Count;
					for (int i = node.LeftOrFirst; i < end; i++)
					{
						ref readonly BvhTriangle tri = ref _triangles[i];
						if ((tri.Flags & flagMask) != flagExpected)
						{
							continue;
						}

						if (IntersectTriangleTwoSided(origin, dir, in tri, tMin, hitDist, out float t))
						{
							hitDist = t;
							hitNormal = tri.Normal;
							anyHit = true;
						}
					}
				}
				else
				{
					int leftIdx = node.LeftOrFirst;
					int rightIdx = leftIdx + 1;
					bool maskL = requiredSubtreeMask == 0u || NodeMatchesSubtreeMask(in _nodes[leftIdx], requiredSubtreeMask);
					bool maskR = requiredSubtreeMask == 0u || NodeMatchesSubtreeMask(in _nodes[rightIdx], requiredSubtreeMask);
					float tminL = 0.0f;
					float tminR = 0.0f;
					bool hitL = maskL && IntersectAabb(origin, invX, invY, invZ, _nodes[leftIdx].Min, _nodes[leftIdx].Max, tMin, hitDist, out tminL);
					bool hitR = maskR && IntersectAabb(origin, invX, invY, invZ, _nodes[rightIdx].Min, _nodes[rightIdx].Max, tMin, hitDist, out tminR);

					if (hitL && hitR)
					{
						if (tminL <= tminR)
						{
							if (sp < stack.Length)
							{
								stack[sp] = rightIdx;
								tstack[sp] = tminR;
								sp++;
							}
							nodeIdx = leftIdx;
						}
						else
						{
							if (sp < stack.Length)
							{
								stack[sp] = leftIdx;
								tstack[sp] = tminL;
								sp++;
							}
							nodeIdx = rightIdx;
						}
						continue;
					}

					if (hitL)
					{
						nodeIdx = leftIdx;
						continue;
					}

					if (hitR)
					{
						nodeIdx = rightIdx;
						continue;
					}
				}

				bool popped = false;
				while (sp > 0)
				{
					--sp;
					if (tstack[sp] < hitDist)
					{
						nodeIdx = stack[sp];
						popped = true;
						break;
					}
				}

				if (!popped)
				{
					break;
				}
			}

			return anyHit;
		}

		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		private static bool IntersectAabb(
			Vector3 origin,
			float invX,
			float invY,
			float invZ,
			Vector3 bMin,
			Vector3 bMax,
			float tMin,
			float tMax,
			out float entryT)
		{
			float tx1 = (bMin.X - origin.X) * invX;
			float tx2 = (bMax.X - origin.X) * invX;
			float tmin = MathF.Max(tMin, MathF.Min(tx1, tx2));
			float tmax = MathF.Min(tMax, MathF.Max(tx1, tx2));

			float ty1 = (bMin.Y - origin.Y) * invY;
			float ty2 = (bMax.Y - origin.Y) * invY;
			tmin = MathF.Max(tmin, MathF.Min(ty1, ty2));
			tmax = MathF.Min(tmax, MathF.Max(ty1, ty2));

			float tz1 = (bMin.Z - origin.Z) * invZ;
			float tz2 = (bMax.Z - origin.Z) * invZ;
			tmin = MathF.Max(tmin, MathF.Min(tz1, tz2));
			tmax = MathF.Min(tmax, MathF.Max(tz1, tz2));

			entryT = tmin;
			return tmax >= tmin;
		}

		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		private static bool IntersectTriangleTwoSided(
			Vector3 origin,
			Vector3 dir,
			in BvhTriangle tri,
			float tMin,
			float tMax,
			out float t)
		{
			t = 0.0f;
			Vector3 edge1 = tri.Edge1;
			Vector3 edge2 = tri.Edge2;
			Vector3 pvec = dir.Cross(edge2);
			float det = edge1.Dot(pvec);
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

			Vector3 qvec = tvec.Cross(edge1);
			float v = dir.Dot(qvec) * invDet;
			if (v < 0.0f || u + v > 1.0f)
			{
				return false;
			}

			float hit = edge2.Dot(qvec) * invDet;
			if (hit <= tMin || hit >= tMax)
			{
				return false;
			}

			t = hit;
			return true;
		}
	}

	public readonly record struct BakeLightSpec(
		ulong Key,
		Vector3 WorldOrigin,
		float MaxRange,
		bool IsSpot,
		Vector3 SpotForward,
		float SpotCosLimit);

	/// <summary>
	/// Computes the tightest axis-aligned world bounding box enclosing every active ray emitted by
	/// <paramref name="light"/> (full sphere for omni lights, exact spherical-cap cone AABB for acute spotlights).
	/// </summary>
	public static void ComputeBakeLightBounds(in BakeLightSpec light, out Vector3 boxMin, out Vector3 boxMax)
	{
		float r = MathF.Max(0.0f, light.MaxRange);
		if (!light.IsSpot || light.SpotCosLimit <= 0.0f)
		{
			Vector3 rVec = new(r, r, r);
			boxMin = light.WorldOrigin - rVec;
			boxMax = light.WorldOrigin + rVec;
			return;
		}

		Vector3 fwd = light.SpotForward.Normalized();
		float cosTheta = Math.Clamp(light.SpotCosLimit, 0.0f, 1.0f);
		float sinTheta = MathF.Sqrt(MathF.Max(0.0f, 1.0f - cosTheta * cosTheta));
		const float pad = 0.05f;

		static void ConeAxisExtrema(float fa, float cosLimit, float sinLimit, out float minDir, out float maxDir)
		{
			maxDir = fa >= cosLimit ? 1.0f : MathF.Max(0.0f, fa * cosLimit + MathF.Sqrt(MathF.Max(0.0f, 1.0f - fa * fa)) * sinLimit);
			float negFa = -fa;
			float maxNeg = negFa >= cosLimit ? 1.0f : MathF.Max(0.0f, negFa * cosLimit + MathF.Sqrt(MathF.Max(0.0f, 1.0f - negFa * negFa)) * sinLimit);
			minDir = -maxNeg;
		}

		ConeAxisExtrema(fwd.X, cosTheta, sinTheta, out float minDx, out float maxDx);
		ConeAxisExtrema(fwd.Y, cosTheta, sinTheta, out float minDy, out float maxDy);
		ConeAxisExtrema(fwd.Z, cosTheta, sinTheta, out float minDz, out float maxDz);

		boxMin = new Vector3(
			light.WorldOrigin.X + r * minDx - pad,
			light.WorldOrigin.Y + r * minDy - pad,
			light.WorldOrigin.Z + r * minDz - pad);
		boxMax = new Vector3(
			light.WorldOrigin.X + r * maxDx + pad,
			light.WorldOrigin.Y + r * maxDy + pad,
			light.WorldOrigin.Z + r * maxDz + pad);
	}

	/// <summary>
	/// Bakes a <see cref="StaticShadowMapContainer"/> from a pre-built <see cref="BvhTree"/> and a
	/// list of shadow-casting lights, partitioned across multiple atlas slices according to <paramref name="lightsPerMap"/>.
	/// </summary>
	public static StaticShadowMapContainer BakeFromBvh(
		BvhTree worldBvh,
		IReadOnlyList<BakeLightSpec> lights,
		int atlasResolution,
		int lightsPerMap,
		float placedReachScale,
		float interiorReachScale,
		Func<bool>? isCancelled = null) =>
		BakeFromBvh(worldBvh, lights, atlasResolution, lightsPerMap, placedReachScale, interiorReachScale, isCancelled, liveGameplayPaced: false, gpuSession: null);

	/// <summary>
	/// Bakes a <see cref="StaticShadowMapContainer"/> from a pre-built <see cref="BvhTree"/>, optionally sharing
	/// <paramref name="gpuSession"/> with a subsequent ground-AO pass and using gentle frame yields when
	/// <paramref name="liveGameplayPaced"/> is true.
	/// </summary>
	internal static StaticShadowMapContainer BakeFromBvh(
		BvhTree worldBvh,
		IReadOnlyList<BakeLightSpec> lights,
		int atlasResolution,
		int lightsPerMap,
		float placedReachScale,
		float interiorReachScale,
		Func<bool>? isCancelled,
		bool liveGameplayPaced,
		Engine_GpuBvhBaker.GpuBakeSession? gpuSession)
	{
		atlasResolution = Math.Clamp(atlasResolution, 64, 16384);
		lightsPerMap = Math.Clamp(lightsPerMap, 1, 256);

		int sliceCount = Math.Max(1, (int)MathF.Ceiling((float)lights.Count / lightsPerMap));
		int sliceTexelCount = atlasResolution * atlasResolution;
		var texels = new ushort[sliceCount * sliceTexelCount];
		Array.Fill(texels, MaxHalfDepthBits);
		var rects = new Dictionary<ulong, Vector4>(lights.Count);

		if (lights.Count == 0)
		{
			return new StaticShadowMapContainer
			{
				AtlasSize = atlasResolution,
				SliceCount = 1,
				LightsPerMap = lightsPerMap,
				PlacedReachScale = placedReachScale,
				BuildingInteriorReachScale = interiorReachScale,
				LightRects = rects,
				Texels = texels,
			};
		}

		int tilesPerRow = Math.Max(1, (int)MathF.Ceiling(MathF.Sqrt(lightsPerMap)));
		int tileTotalSize = atlasResolution / tilesPerRow;
		int innerSize = Math.Max(2, tileTotalSize - 2);

		float invAtlas = 1.0f / atlasResolution;
		float rectScale = innerSize * invAtlas;

		for (int i = 0; i < lights.Count; i++)
		{
			int sliceIndex = i / lightsPerMap;
			int localIndex = i % lightsPerMap;
			int tileX = (localIndex % tilesPerRow) * tileTotalSize;
			int tileY = (localIndex / tilesPerRow) * tileTotalSize;

			rects[lights[i].Key] = new Vector4(
				(tileX + 1.0f) * invAtlas,
				(tileY + 1.0f) * invAtlas,
				rectScale,
				sliceIndex);
		}

		float texelAngle = 2.0f / Math.Max(1, innerSize);

		if (!Refii.Core.Engine_AppRoot.IsTestHost &&
		    worldBvh.TriangleCount > 0 &&
		    Engine_GpuBvhBaker.TryBakeShadowAtlasGpu(
		        worldBvh,
		        lights,
		        atlasResolution,
		        lightsPerMap,
		        tilesPerRow,
		        tileTotalSize,
		        innerSize,
		        sliceTexelCount,
		        texelAngle,
		        texels,
		        isCancelled,
		        liveGameplayPaced,
		        gpuSession))
		{
			return new StaticShadowMapContainer
			{
				AtlasSize = atlasResolution,
				SliceCount = sliceCount,
				LightsPerMap = lightsPerMap,
				PlacedReachScale = placedReachScale,
				BuildingInteriorReachScale = interiorReachScale,
				LightRects = rects,
				Texels = texels,
			};
		}

		if (isCancelled?.Invoke() == true)
		{
			return new StaticShadowMapContainer
			{
				AtlasSize = atlasResolution,
				SliceCount = sliceCount,
				LightsPerMap = lightsPerMap,
				PlacedReachScale = placedReachScale,
				BuildingInteriorReachScale = interiorReachScale,
				LightRects = rects,
				Texels = texels,
			};
		}

		Parallel.For(0, lights.Count, i =>
		{
			int sliceIndex = i / lightsPerMap;
			int localIndex = i % lightsPerMap;
			int tileX = (localIndex % tilesPerRow) * tileTotalSize;
			int tileY = (localIndex / tilesPerRow) * tileTotalSize;
			int sliceOffset = sliceIndex * sliceTexelCount;

			BakeLightSpec light = lights[i];
			Vector3 rangeVec = new(light.MaxRange, light.MaxRange, light.MaxRange);
			var localTris = new List<BvhTriangle>(256);
			worldBvh.CollectInBounds(light.WorldOrigin - rangeVec, light.WorldOrigin + rangeVec, localTris, BvhTriangle.FlagShadowCaster);
			if (localTris.Count == 0)
			{
				return;
			}

			var localBvh = new BvhTree(localTris);
			float invInner = 1.0f / innerSize;

			// 1. Trace inner texels [1 .. innerSize].
			for (int iy = 0; iy < innerSize; iy++)
			{
				int py = tileY + 1 + iy;
				int rowOffset = sliceOffset + py * atlasResolution;
				float v = (iy + 0.5f) * invInner;

				for (int ix = 0; ix < innerSize; ix++)
				{
					float u = (ix + 0.5f) * invInner;
					Vector3 dir = DirectionFromOctahedralUv(new Vector2(u, v));

					if (light.IsSpot && dir.Dot(light.SpotForward) < light.SpotCosLimit)
					{
						continue;
					}

					if (localBvh.TraceClosestHit(
						light.WorldOrigin, dir, 0.20f, light.MaxRange, out float hitDist, out Vector3 hitNormal))
					{
						float cosTheta = MathF.Abs(hitNormal.Dot(dir));
						float sinTheta = MathF.Sqrt(MathF.Max(0.0f, 1.0f - cosTheta * cosTheta));
						float tanTheta = MathF.Min(sinTheta / MathF.Max(cosTheta, 0.08f), 8.0f);
						float biased = hitDist + 0.025f + hitDist * texelAngle * (0.75f + tanTheta);
						ushort halfBits = BitConverter.HalfToUInt16Bits((Half)MathF.Min(biased, MaxHalfDepth));
						texels[rowOffset + tileX + 1 + ix] = halfBits;
					}
				}
			}

			// 2. Populate the 1-texel octahedral wrapped border gutter around the tile.
			for (int by = 0; by < tileTotalSize; by++)
			{
				for (int bx = 0; bx < tileTotalSize; bx++)
				{
					bool isBorder = bx == 0 || bx == tileTotalSize - 1 || by == 0 || by == tileTotalSize - 1;
					if (!isBorder)
					{
						continue;
					}

					float rawU = (bx - 1 + 0.5f) * invInner;
					float rawV = (by - 1 + 0.5f) * invInner;
					Vector2 wrapped = WrapOctahedralUv(new Vector2(rawU, rawV));
					int srcIx = Math.Clamp((int)MathF.Floor(wrapped.X * innerSize), 0, innerSize - 1);
					int srcIy = Math.Clamp((int)MathF.Floor(wrapped.Y * innerSize), 0, innerSize - 1);

					int srcIdx = sliceOffset + (tileY + 1 + srcIy) * atlasResolution + (tileX + 1 + srcIx);
					int dstIdx = sliceOffset + (tileY + by) * atlasResolution + (tileX + bx);
					texels[dstIdx] = texels[srcIdx];
				}
			}
		});

		return new StaticShadowMapContainer
		{
			AtlasSize = atlasResolution,
			SliceCount = sliceCount,
			LightsPerMap = lightsPerMap,
			PlacedReachScale = placedReachScale,
			BuildingInteriorReachScale = interiorReachScale,
			LightRects = rects,
			Texels = texels,
		};
	}

	/// <summary>
	/// Bakes a <see cref="StaticShadowMapContainer"/> from a pre-built <see cref="BvhTree"/> using configured CVars.
	/// </summary>
	public static StaticShadowMapContainer BakeFromBvh(
		BvhTree worldBvh,
		IReadOnlyList<BakeLightSpec> lights,
		int atlasResolution)
		=> BakeFromBvh(
			worldBvh,
			lights,
			atlasResolution,
			GetConfiguredLightsPerMapForResolution(atlasResolution),
			Engine_LevelLights.PlacedRange,
			Engine_LevelLights.BuildingInteriorReachScale);

	private static readonly ConcurrentDictionary<string, Vector3[]?> ModelTriangleCache =
		new(StringComparer.OrdinalIgnoreCase);

	public static void ClearBakeCaches() => ModelTriangleCache.Clear();

	/// <summary>Drops every model's triangles read so far, which a sweep otherwise holds for all its areas.</summary>
	internal static void ClearBakeTriangles() => ModelTriangleCache.Clear();

	/// <summary>The bound static shadow atlas's texels, for the heap census.</summary>
	internal static (long Atlases, long Bytes) AtlasCensus() =>
		Current is { } atlas ? (1, atlas.Texels.LongLength * 2) : (0, 0);

	/// <summary>The bake's per-model triangle soups still cached, for the heap census.</summary>
	internal static (long Models, long Bytes) TriangleCensus()
	{
		long models = 0, bytes = 0;
		foreach (Vector3[]? triangles in ModelTriangleCache.Values)
		{
			++models;
			bytes += (triangles?.LongLength ?? 0) * 12;
		}

		return (models, bytes);
	}

	/// <summary>
	/// Builds the shared static world <see cref="BvhTree"/> and bake inputs directly from an already-parsed
	/// <see cref="Engine_LevelProps.StaticLightingBakeSnapshot"/> captured during <c>level-build</c>, avoiding
	/// duplicate GDB/GMD/GHF parsing while decoding <c>.mdl</c> caster meshes and assembling world triangles in parallel.
	/// </summary>
	public static bool TryBuildWorldGeometryFromSnapshot(
		LevelEntry level,
		Engine_LevelProps.StaticLightingBakeSnapshot snapshot,
		Func<string, byte[]?> read,
		Func<bool>? isCancelled,
		out BvhTree? worldBvh,
		out List<Engine_LevelProps.StaticShadowPropBlock> propBlocks,
		out HashSet<uint> lightHosts,
		out HashSet<string> fixtureModelPaths,
		out List<BakeLightSpec> bakeLights,
		out List<GhfHeights> terrainHeights,
		out string gdbPath,
		out int triangleCount,
		out string error) =>
		TryBuildWorldGeometryFromSnapshot(
			level,
			snapshot,
			read,
			isCancelled,
			out worldBvh,
			out propBlocks,
			out lightHosts,
			out fixtureModelPaths,
			out bakeLights,
			out terrainHeights,
			out gdbPath,
			out triangleCount,
			out error,
			out _);

	public static bool TryBuildWorldGeometryFromSnapshot(
		LevelEntry level,
		Engine_LevelProps.StaticLightingBakeSnapshot snapshot,
		Func<string, byte[]?> read,
		Func<bool>? isCancelled,
		out BvhTree? worldBvh,
		out List<Engine_LevelProps.StaticShadowPropBlock> propBlocks,
		out HashSet<uint> lightHosts,
		out HashSet<string> fixtureModelPaths,
		out List<BakeLightSpec> bakeLights,
		out List<GhfHeights> terrainHeights,
		out string gdbPath,
		out int triangleCount,
		out string error,
		out List<Engine_LevelLights.ResolvedLightInstance> resolvedLights)
	{
		worldBvh = null;
		propBlocks = snapshot.PropBlocks;
		lightHosts = snapshot.LightHosts;
		fixtureModelPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		bakeLights = new List<BakeLightSpec>();
		terrainHeights = new List<GhfHeights>();
		gdbPath = snapshot.GdbPath;
		triangleCount = 0;
		error = string.Empty;
		resolvedLights = snapshot.ResolvedLights;

		if (isCancelled?.Invoke() == true)
		{
			error = "cancelled";
			return false;
		}

		var terrainTriangles = new List<BvhTriangle>(65536);
		if (snapshot.TerrainHeights.Count != 0)
		{
			foreach (GhfHeights heights in snapshot.TerrainHeights)
			{
				terrainHeights.Add(heights);
				AppendDecodedTerrainTriangles(heights, terrainTriangles);
			}
		}
		else
		{
			Engine_LevelVfsConfig.Apply(level, read);
			Engine_LevelManifest.TryResolve(level, read, out ScenarioManifest? manifest, out _, out _);
			AppendTerrainTriangles(level, manifest, read, terrainTriangles, terrainHeights);
		}

		return AssembleWorldBvhFromResolvedData(
			propBlocks,
			lightHosts,
			snapshot.LightHostModels,
			snapshot.ResolvedLights,
			terrainTriangles,
			read,
			isCancelled,
			out worldBvh,
			out fixtureModelPaths,
			out bakeLights,
			out triangleCount,
			out error);
	}

	/// <summary>
	/// Extracts all static world triangles (terrain + static shadow-casting props), resolved
	/// static prop blocks, terrain heightfields, and placed light specs for <paramref name="level"/>,
	/// building a shared <see cref="BvhTree"/> that both shadow-map baking and level AO baking can use.
	/// </summary>
	public static bool TryBuildWorldGeometry(
		LevelEntry level,
		Func<string, byte[]?> read,
		out BvhTree? worldBvh,
		out List<Engine_LevelProps.StaticShadowPropBlock> propBlocks,
		out HashSet<uint> lightHosts,
		out HashSet<string> fixtureModelPaths,
		out List<BakeLightSpec> bakeLights,
		out List<GhfHeights> terrainHeights,
		out string gdbPath,
		out int triangleCount,
		out string error) =>
		TryBuildWorldGeometry(
			level,
			read,
			out worldBvh,
			out propBlocks,
			out lightHosts,
			out fixtureModelPaths,
			out bakeLights,
			out terrainHeights,
			out gdbPath,
			out triangleCount,
			out error,
			out _);

	public static bool TryBuildWorldGeometry(
		LevelEntry level,
		Func<string, byte[]?> read,
		out BvhTree? worldBvh,
		out List<Engine_LevelProps.StaticShadowPropBlock> propBlocks,
		out HashSet<uint> lightHosts,
		out HashSet<string> fixtureModelPaths,
		out List<BakeLightSpec> bakeLights,
		out List<GhfHeights> terrainHeights,
		out string gdbPath,
		out int triangleCount,
		out string error,
		out List<Engine_LevelLights.ResolvedLightInstance> resolvedLights)
	{
		worldBvh = null;
		propBlocks = new List<Engine_LevelProps.StaticShadowPropBlock>();
		lightHosts = new HashSet<uint>();
		fixtureModelPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		bakeLights = new List<BakeLightSpec>();
		terrainHeights = new List<GhfHeights>();
		gdbPath = string.Empty;
		triangleCount = 0;
		error = string.Empty;
		resolvedLights = new List<Engine_LevelLights.ResolvedLightInstance>();

		Engine_LevelVfsConfig.Apply(level, read);
		if (Engine_LevelManifest.TryResolve(
			level, read, out ScenarioManifest manifest, out _, out string scenarioUsed) &&
		    level.Scenario.Length == 0)
		{
			level.Scenario = scenarioUsed;
		}

		if (!Engine_LevelProps.TryCollectStaticGeometryAndLights(
			level, read,
			out propBlocks,
			out lightHosts,
			out HashSet<string> lightHostModels,
			out resolvedLights,
			out gdbPath))
		{
			error = "no GDB or static props resolved";
			return false;
		}

		var terrainTriangles = new List<BvhTriangle>(65536);
		AppendTerrainTriangles(level, manifest, read, terrainTriangles, terrainHeights);

		return AssembleWorldBvhFromResolvedData(
			propBlocks,
			lightHosts,
			lightHostModels,
			resolvedLights,
			terrainTriangles,
			read,
			isCancelled: null,
			out worldBvh,
			out fixtureModelPaths,
			out bakeLights,
			out triangleCount,
			out error);
	}

	private static bool AssembleWorldBvhFromResolvedData(
		List<Engine_LevelProps.StaticShadowPropBlock> propBlocks,
		HashSet<uint> lightHosts,
		HashSet<string> lightHostModels,
		List<Engine_LevelLights.ResolvedLightInstance> resolvedLights,
		List<BvhTriangle> terrainTriangles,
		Func<string, byte[]?> read,
		Func<bool>? isCancelled,
		out BvhTree? worldBvh,
		out HashSet<string> fixtureModelPaths,
		out List<BakeLightSpec> bakeLights,
		out int triangleCount,
		out string error)
	{
		worldBvh = null;
		fixtureModelPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		bakeLights = new List<BakeLightSpec>(resolvedLights.Count);
		triangleCount = 0;
		error = string.Empty;

		// Filter to active placed lights and compute their world-space origins & ranges.
		foreach (Engine_LevelLights.ResolvedLightInstance item in resolvedLights)
		{
			if (!item.Light.Active || item.Light.Range <= 0.05f || item.Light.Intensity <= 0.0f)
			{
				continue;
			}

			float maxRange = Engine_LevelLights.ComputeMaxBakeRange(item);
			Vector3 localOrigin = item.Transform.Origin;
			Vector3 worldOrigin = new(-localOrigin.X, localOrigin.Y, localOrigin.Z);

			bool isSpot = item.Light.Type == Engine_LevelLights.LightTypeSpot;
			Vector3 localForward = -item.Transform.Basis.Z;
			Vector3 worldForward = new Vector3(-localForward.X, localForward.Y, localForward.Z).Normalized();
			float halfAngle = Mathf.Clamp(item.Light.HalfAngleRadians, 0.05f, MathF.PI * 0.49f);
			float spotCosLimit = MathF.Cos(MathF.Min(MathF.PI * 0.5f, halfAngle + 0.08f));

			bakeLights.Add(new BakeLightSpec(
				item.LightKey,
				worldOrigin,
				maxRange,
				isSpot,
				worldForward,
				spotCosLimit));
		}

		foreach (string hostModel in lightHostModels)
		{
			if (!IsStructuralLightHostModel(hostModel))
			{
				fixtureModelPaths.Add(hostModel);
			}
		}

		foreach (Engine_LevelProps.StaticShadowPropBlock block in propBlocks)
		{
			if (IsLightFixtureModel(block.ModelPath))
			{
				fixtureModelPaths.Add(block.ModelPath);
				continue;
			}

			for (int i = 0; i < block.InstanceHashes.Count; i++)
			{
				uint h = block.InstanceHashes[i];
				if (h != 0u && lightHosts.Contains(h) && !IsStructuralLightHostModel(block.ModelPath))
				{
					fixtureModelPaths.Add(block.ModelPath);
					break;
				}
			}
		}

		// Decode unique shadow-caster .mdl meshes in parallel across cores.
		int workerDop = Math.Max(1, System.Environment.ProcessorCount - 2);
		var uniqueCasterJobs = new Dictionary<string, (string Path, bool IsTree)>(StringComparer.OrdinalIgnoreCase);
		for (int b = 0; b < propBlocks.Count; b++)
		{
			Engine_LevelProps.StaticShadowPropBlock block = propBlocks[b];
			if (block.Foliage)
			{
				continue;
			}

			bool isTree = block.ModelClass == PropModelClass.Tree;
			string casterPath = isTree ? block.ShadowModelPath : block.ModelPath;
			if (casterPath.Length == 0)
			{
				continue;
			}

			string key = isTree ? $"tree_shadow|{casterPath}" : casterPath;
			uniqueCasterJobs.TryAdd(key, (casterPath, isTree));
		}

		if (uniqueCasterJobs.Count > 1 && workerDop > 1)
		{
			Parallel.ForEach(
				uniqueCasterJobs.Values,
				new ParallelOptions { MaxDegreeOfParallelism = workerDop },
				job =>
				{
					if (isCancelled?.Invoke() == true)
					{
						return;
					}

					_ = GetShadowCasterTriangles(job.Path, read, isTreeShadowModel: job.IsTree);
				});
		}

		if (isCancelled?.Invoke() == true)
		{
			error = "cancelled";
			return false;
		}

		var casterVerts = new Vector3[]?[propBlocks.Count];
		var blockTriOffsets = new int[propBlocks.Count];
		long total = terrainTriangles.Count;
		for (int b = 0; b < propBlocks.Count; b++)
		{
			Engine_LevelProps.StaticShadowPropBlock block = propBlocks[b];
			if (block.Foliage)
			{
				continue;
			}

			bool isTree = block.ModelClass == PropModelClass.Tree;
			string casterPath = isTree ? block.ShadowModelPath : block.ModelPath;
			if (casterPath.Length == 0)
			{
				continue;
			}

			Vector3[]? modelVerts = GetShadowCasterTriangles(casterPath, read, isTreeShadowModel: isTree);
			if (modelVerts is null || modelVerts.Length < 3)
			{
				continue;
			}

			casterVerts[b] = modelVerts;
			blockTriOffsets[b] = (int)total;
			total += (long)(modelVerts.Length / 3) * block.Instances.Count;
		}

		var worldTriangles = new BvhTriangle[total];
		terrainTriangles.CopyTo(worldTriangles);
		int terrainCount = terrainTriangles.Count;
		terrainTriangles.Clear();

		HashSet<string> localFixturePaths = fixtureModelPaths;
		Action<int> populateBlock = b =>
		{
			Vector3[]? modelVerts = casterVerts[b];
			if (modelVerts is null || isCancelled?.Invoke() == true)
			{
				return;
			}

			Engine_LevelProps.StaticShadowPropBlock block = propBlocks[b];
			bool isTree = block.ModelClass == PropModelClass.Tree;
			string casterPath = isTree ? block.ShadowModelPath : block.ModelPath;
			bool isFixtureModel = localFixturePaths.Contains(block.ModelPath) || IsLightFixtureModel(casterPath);
			bool isVistaProp = IsVistaPropPath(block.ModelPath) || IsVistaPropPath(casterPath);
			int writeIdx = blockTriOffsets[b];
			int modelTriVerts = (modelVerts.Length / 3) * 3;

			for (int i = 0; i < block.Instances.Count; i++)
			{
				byte casting = i < block.InstanceCasting.Count
					? block.InstanceCasting[i]
					: Engine_ClassicShadows.CastsDefault;
				uint instanceHash = i < block.InstanceHashes.Count ? block.InstanceHashes[i] : 0u;
				bool castsLampShadow = casting != 0 &&
					!isFixtureModel &&
					!(instanceHash != 0u && lightHosts.Contains(instanceHash));
				uint triFlags = BvhTriangle.FlagAoOccluder |
					(castsLampShadow ? BvhTriangle.FlagShadowCaster : 0u) |
					(isVistaProp ? BvhTriangle.FlagVista : 0u);

				Transform3D inst = block.Instances[i];
				uint blockAlbedoRgb8 = ClassifyBounceAlbedoRgb8(block.ModelPath, isTree);
				for (int v = 0; v < modelTriVerts; v += 3)
				{
					Vector3 a = MirrorX(inst * modelVerts[v]);
					Vector3 b2 = MirrorX(inst * modelVerts[v + 1]);
					Vector3 c = MirrorX(inst * modelVerts[v + 2]);
					worldTriangles[writeIdx++] = new BvhTriangle(a, b2, c, triFlags, blockAlbedoRgb8);
				}
			}
		};

		if (total - terrainCount >= 16384 && propBlocks.Count > 1 && workerDop > 1)
		{
			Parallel.For(0, propBlocks.Count, new ParallelOptions { MaxDegreeOfParallelism = workerDop }, populateBlock);
		}
		else
		{
			for (int b = 0; b < propBlocks.Count; b++)
			{
				populateBlock(b);
			}
		}

		if (isCancelled?.Invoke() == true)
		{
			error = "cancelled";
			return false;
		}

		triangleCount = (int)total;
		worldBvh = new BvhTree(worldTriangles);
		return true;
	}

	/// <summary>
	/// Extracts all static world triangles (terrain + static shadow-casting props) and placed
	/// lights for <paramref name="level"/> and bakes a <see cref="StaticShadowMapContainer"/>.
	/// </summary>
	public static bool BakeScenario(
		LevelEntry level,
		Func<string, byte[]?> read,
		int atlasResolution,
		int lightsPerMap,
		float placedReachScale,
		float interiorReachScale,
		out StaticShadowMapContainer? container,
		out string gdbPath,
		out int triangleCount,
		out string error)
	{
		container = null;
		if (!TryBuildWorldGeometry(
			level, read,
			out BvhTree? bvh,
			out _,
			out _,
			out _,
			out List<BakeLightSpec> bakeLights,
			out _,
			out gdbPath,
			out triangleCount,
			out error) || bvh is null)
		{
			return false;
		}

		container = BakeFromBvh(bvh, bakeLights, atlasResolution, lightsPerMap, placedReachScale, interiorReachScale);
		return true;
	}

	/// <summary>
	/// Extracts all static world triangles and placed lights using configured CVars.
	/// </summary>
	public static bool BakeScenario(
		LevelEntry level,
		Func<string, byte[]?> read,
		int atlasResolution,
		out StaticShadowMapContainer? container,
		out string gdbPath,
		out int triangleCount,
		out string error)
		=> BakeScenario(
			level,
			read,
			atlasResolution,
			GetConfiguredLightsPerMapForResolution(atlasResolution),
			Engine_LevelLights.PlacedRange,
			Engine_LevelLights.BuildingInteriorReachScale,
			out container,
			out gdbPath,
			out triangleCount,
			out error);

	public static bool IsStructuralLightHostModel(string modelPath)
	{
		if (string.IsNullOrEmpty(modelPath))
		{
			return false;
		}

		return modelPath.Contains("marketstall", StringComparison.OrdinalIgnoreCase) ||
		       modelPath.Contains("building", StringComparison.OrdinalIgnoreCase) ||
		       modelPath.Contains("interior", StringComparison.OrdinalIgnoreCase) ||
		       modelPath.Contains("chamber", StringComparison.OrdinalIgnoreCase);
	}

	public static bool IsLightFixtureModel(string modelPath)
	{
		if (string.IsNullOrEmpty(modelPath))
		{
			return false;
		}

		return modelPath.Contains("bs_lights_", StringComparison.OrdinalIgnoreCase) ||
		       modelPath.Contains("light_ceiling", StringComparison.OrdinalIgnoreCase) ||
		       modelPath.Contains("lightfixing", StringComparison.OrdinalIgnoreCase) ||
		       modelPath.Contains("streetlight", StringComparison.OrdinalIgnoreCase) ||
		       modelPath.Contains("street_light", StringComparison.OrdinalIgnoreCase) ||
		       modelPath.Contains("lamp", StringComparison.OrdinalIgnoreCase) ||
		       modelPath.Contains("lantern", StringComparison.OrdinalIgnoreCase) ||
		       modelPath.Contains("sconce", StringComparison.OrdinalIgnoreCase) ||
		       modelPath.Contains("chandelier", StringComparison.OrdinalIgnoreCase) ||
		       modelPath.Contains("candelabra", StringComparison.OrdinalIgnoreCase) ||
		       modelPath.Contains("candle", StringComparison.OrdinalIgnoreCase) ||
		       modelPath.Contains("brazier", StringComparison.OrdinalIgnoreCase) ||
		       modelPath.Contains("torch", StringComparison.OrdinalIgnoreCase) ||
		       modelPath.Contains("fireplacegrate", StringComparison.OrdinalIgnoreCase) ||
		       modelPath.Contains("firegrate", StringComparison.OrdinalIgnoreCase);
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	internal static Vector3 MirrorX(Vector3 v) => new(-v.X, v.Y, v.Z);

	/// <summary>
	/// Returns true when <paramref name="path"/> refers to a distant backdrop vista model
	/// outside the playable region so <c>.lgi</c> bounds stay focused on playable geometry.
	/// </summary>
	public static bool IsVistaPropPath(string? path)
	{
		if (string.IsNullOrEmpty(path))
		{
			return false;
		}

		return path.Contains("/vistas/", StringComparison.OrdinalIgnoreCase) ||
		       path.Contains("\\vistas\\", StringComparison.OrdinalIgnoreCase) ||
		       path.Contains("/vista/", StringComparison.OrdinalIgnoreCase) ||
		       path.Contains("\\vista\\", StringComparison.OrdinalIgnoreCase) ||
		       path.Contains("vista_", StringComparison.OrdinalIgnoreCase);
	}

	/// <summary>
	/// Returns true when <paramref name="path"/> refers to a distant non-playable vista backdrop heightfield
	/// (<c>/vistas/</c> or <c>\vistas\</c>) outside the playable region.
	/// </summary>
	public static bool IsVistaHeightfieldPath(string path)
	{
		if (string.IsNullOrEmpty(path))
		{
			return false;
		}

		return path.Contains("/vistas/", StringComparison.OrdinalIgnoreCase) ||
		       path.Contains("\\vistas\\", StringComparison.OrdinalIgnoreCase);
	}

	private static void AppendDecodedTerrainTriangles(GhfHeights heights, List<BvhTriangle> into)
	{
		TerrainMesh mesh = Engine_GhfTerrain.BuildMesh(heights);
		float[] pos = mesh.Positions;
		int[] idx = mesh.Indices;
		for (int i = 0; i + 2 < idx.Length; i += 3)
		{
			int i0 = idx[i] * 3;
			int i1 = idx[i + 1] * 3;
			int i2 = idx[i + 2] * 3;
			Vector3 a = new(-pos[i0], pos[i0 + 1], pos[i0 + 2]);
			Vector3 b = new(-pos[i1], pos[i1 + 1], pos[i1 + 2]);
			Vector3 c = new(-pos[i2], pos[i2 + 1], pos[i2 + 2]);
			into.Add(new BvhTriangle(a, b, c, BvhTriangle.FlagShadowCaster | BvhTriangle.FlagTerrain | BvhTriangle.FlagAoOccluder, 0x787662u));
		}
	}

	private static uint ClassifyBounceAlbedoRgb8(string modelPath, bool isTree)
	{
		if (isTree || modelPath.Contains("foliage", StringComparison.OrdinalIgnoreCase) ||
		    modelPath.Contains("hedge", StringComparison.OrdinalIgnoreCase) ||
		    modelPath.Contains("bush", StringComparison.OrdinalIgnoreCase) ||
		    modelPath.Contains("grass", StringComparison.OrdinalIgnoreCase))
		{
			return 0x4C743Cu; // natural foliage olive-green
		}

		if (modelPath.Contains("rug", StringComparison.OrdinalIgnoreCase) ||
		    modelPath.Contains("carpet", StringComparison.OrdinalIgnoreCase) ||
		    modelPath.Contains("tapest", StringComparison.OrdinalIgnoreCase) ||
		    modelPath.Contains("curtain", StringComparison.OrdinalIgnoreCase))
		{
			return 0x964E38u; // rich warm textile crimson-amber
		}

		if (modelPath.Contains("wood", StringComparison.OrdinalIgnoreCase) ||
		    modelPath.Contains("timber", StringComparison.OrdinalIgnoreCase) ||
		    modelPath.Contains("table", StringComparison.OrdinalIgnoreCase) ||
		    modelPath.Contains("chair", StringComparison.OrdinalIgnoreCase) ||
		    modelPath.Contains("bookcase", StringComparison.OrdinalIgnoreCase))
		{
			return 0x8A6242u; // warm oak/timber
		}

		if (modelPath.Contains("marble", StringComparison.OrdinalIgnoreCase) ||
		    modelPath.Contains("plaster", StringComparison.OrdinalIgnoreCase) ||
		    modelPath.Contains("stone", StringComparison.OrdinalIgnoreCase))
		{
			return 0x9E988Eu; // warm architectural stone
		}

		return BvhTriangle.DefaultAlbedoRgb8;
	}

	private static void AppendTerrainTriangles(
		LevelEntry level,
		ScenarioManifest? manifest,
		Func<string, byte[]?> read,
		List<BvhTriangle> into,
		List<GhfHeights>? decodedTerrains = null)
	{
		var ghfPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		if (level.HeightfieldPath.Length != 0)
		{
			ghfPaths.Add(level.HeightfieldPath);
		}

		if (manifest is not null)
		{
			foreach (string line in manifest.Ghf)
			{
				if (Engine_LevelManifest.TryResolvePath(line, read, out string resolved) &&
				    !IsVistaHeightfieldPath(resolved))
				{
					ghfPaths.Add(resolved);
				}
			}
		}

		foreach (string ghfPath in ghfPaths)
		{
			if (read(ghfPath) is not { } ghfBytes ||
			    !Engine_GhfTerrain.TryDecode(ghfBytes, out GhfHeights heights, out _))
			{
				continue;
			}

			decodedTerrains?.Add(heights);
			AppendDecodedTerrainTriangles(heights, into);
		}
	}

	private static Vector3[]? GetShadowCasterTriangles(
		string modelPath,
		Func<string, byte[]?> read,
		bool isTreeShadowModel)
	{
		string cacheKey = isTreeShadowModel ? $"tree_shadow|{modelPath}" : modelPath;
		return ModelTriangleCache.GetOrAdd(cacheKey, _ =>
		{
			byte[]? bytes = Engine_BnkMeshLoader.ReadBytes(modelPath) ?? read(modelPath);
			if (bytes is null)
			{
				return null;
			}

			if (!Engine_MdlData.TryParseInfo(bytes, modelPath, out MdlInfo info, out string _) ||
			    info.IsStub)
			{
				return null;
			}

			// Swaying low plants (mode 1 with wind amplitude > 0) cast no shadows.
			if (!isTreeShadowModel && info.SwaysInWind && info.MovementMode == 1 && info.WindAmplitude > 0.0f)
			{
				return null;
			}

			if (!Engine_MdlGeometry.TryBuild(bytes, info, out List<MdlGeometry> geometries))
			{
				return null;
			}

			bool vegetation = info.MeshKind is 1 or 4;
			if (!vegetation)
			{
				foreach (MdlMeshBuffer mb in info.MeshBuffers)
				{
					if (mb.IsFoliagePath || mb.IsEngineTree)
					{
						vegetation = true;
						break;
					}
				}
			}

			var tris = new List<Vector3>(512);
			foreach (MdlGeometry geo in geometries)
			{
				if (geo.VertexCount == 0 || geo.TriangleCount == 0)
				{
					continue;
				}

				// Skip alpha-cutout (0x20, e.g. cobwebs, ivy cards) and translucent (0x80, e.g. window glass)
				// surfaces on standard meshes so light shines through windows and cobweb cards do not cast
				// solid triangles. Dedicated tree _shadow models are untextured/cast-only proxies and are kept.
				if (!isTreeShadowModel)
				{
					if (vegetation)
					{
						continue;
					}

					string diffuse = geo.Material?.Diffuse ?? string.Empty;
					if (diffuse.Length != 0)
					{
						int flags = Engine_TexLibrary.HeaderFlags(
							diffuse, p => Engine_BnkMeshLoader.ReadBytes(p) ?? read(p));
						if ((flags & 0xA0) != 0)
						{
							continue;
						}
					}
				}

				float[] pos = geo.Positions;
				uint[] indices = geo.Indices;
				for (int i = 0; i + 2 < indices.Length; i += 3)
				{
					int i0 = (int)indices[i] * 3;
					int i1 = (int)indices[i + 1] * 3;
					int i2 = (int)indices[i + 2] * 3;
					if (i0 + 2 >= pos.Length || i1 + 2 >= pos.Length || i2 + 2 >= pos.Length)
					{
						continue;
					}

					Vector3 a = new(pos[i0], pos[i0 + 1], pos[i0 + 2]);
					Vector3 b = new(pos[i1], pos[i1 + 1], pos[i1 + 2]);
					Vector3 c = new(pos[i2], pos[i2 + 1], pos[i2 + 2]);
					if (!a.IsFinite() || !b.IsFinite() || !c.IsFinite())
					{
						continue;
					}

					tris.Add(a);
					tris.Add(b);
					tris.Add(c);
				}
			}

			return tris.Count == 0 ? null : tris.ToArray();
		});
	}
}
