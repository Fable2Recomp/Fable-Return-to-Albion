using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using Refii.Core;
using Refii.Level;

namespace Refii.Lighting;

/// <summary>
/// GPU compute BVH ray-tracer for on-demand static lamp shadow atlases (<see cref="Engine_LevelShadowMaps"/>)
/// and high-resolution cropped surface-aware ground contact AO maps (<see cref="Engine_LevelAmbientOcclusion"/>).
/// Executes entirely on a worker-owned local <see cref="RenderingDevice"/> off the main thread so scene loading
/// and live rendering never stall in <c>gpu_upload_pump</c>.
/// </summary>
public static class Engine_GpuBvhBaker
{
	private static readonly object SyncRoot = new();
	private static readonly object SpirvCacheLock = new();

	private static byte[]? _cachedShadowSpirv;
	private static byte[]? _cachedGroundAoSpirv;
	private static byte[]? _cachedGroundAoFilterSpirv;
	private static byte[]? _cachedStaticGiSpirv;

	private static int _gpuShadowBakeCount;
	private static int _gpuAoBakeCount;
	private static int _gpuGiBakeCount;
	private static int _cpuFallbackCount;

	/// <summary>Total number of shadow-atlas bakes completed on the GPU in this process.</summary>
	public static int GpuShadowBakeCount => Volatile.Read(ref _gpuShadowBakeCount);

	/// <summary>Total number of ground-AO bakes completed on the GPU in this process.</summary>
	public static int GpuAoBakeCount => Volatile.Read(ref _gpuAoBakeCount);

	/// <summary>Total number of static GI brickmap bakes completed on the GPU in this process.</summary>
	public static int GpuGiBakeCount => Volatile.Read(ref _gpuGiBakeCount);

	/// <summary>Total number of GPU bakes that fell back to CPU ray-tracing.</summary>
	public static int CpuFallbackCount => Volatile.Read(ref _cpuFallbackCount);

	/// <summary>Texels traced on the very first load-cover AO probe submission to calibrate slice speed without risking a TDR.</summary>
	public const int InitialLoadAoProbeTexels = 65536;

	/// <summary>Texels traced on the first live-gameplay AO probe submission.</summary>
	public const int InitialLiveAoProbeTexels = 16384;

	/// <summary>Interval in bytes between staging flushes during large BVH buffer uploads.</summary>
	private const int UploadFlushIntervalBytes = 32 * 1024 * 1024;

	/// <summary>Bytes a BVH goes up to the GPU in at a time.</summary>
	private const int BvhUploadChunkBytes = 4 * 1024 * 1024;

	/// <summary>Target GPU dispatch duration (ms) when baking behind an active loading cover.</summary>
	public const double LoadCoverTargetSliceMs = 160.0;

	/// <summary>Target GPU dispatch duration (ms) when baking live during gameplay (e.g. CVar reload).</summary>
	public const double LiveGameplayTargetSliceMs = 6.0;

	/// <summary>Tighter GPU dispatch duration (ms) for live-gameplay static GI slices so iGPUs hold 60 FPS.</summary>
	public const double LiveGameplayGiTargetSliceMs = 3.5;

	/// <summary>Maximum initial probe batch for live-gameplay GPU static GI baking before adaptive scaling.</summary>
	public const int InitialLiveGiBatchProbes = 128;

	/// <summary>Maximum initial probe batch for load-cover GPU static GI baking before adaptive scaling.</summary>
	public const int InitialLoadGiBatchProbes = 4096;

	/// <summary>Resolution of the 2D XZ local-subtree root lookup grid uploaded for GPU ground AO bakes.</summary>
	public const int XzGridResolution = 256;

	/// <summary>
	/// Reusable worker-thread GPU compute session holding one local <see cref="RenderingDevice"/>
	/// and uploaded world BVH buffers across both shadow-atlas and ground-AO bakes for a scenario.
	/// </summary>
	internal sealed class GpuBakeSession : IDisposable
	{
		private bool _disposed;

		/// <summary>Worker-owned local rendering device.</summary>
		public RenderingDevice Device { get; }

		/// <summary>Uploaded BVH node storage buffer.</summary>
		public Rid NodeBuffer { get; }

		/// <summary>Uploaded BVH triangle storage buffer.</summary>
		public Rid TriangleBuffer { get; }

		internal GpuBakeSession(RenderingDevice device, Rid nodeBuffer, Rid triangleBuffer)
		{
			Device = device;
			NodeBuffer = nodeBuffer;
			TriangleBuffer = triangleBuffer;
		}

		/// <summary>Releases the uploaded BVH buffers and frees the underlying local <see cref="RenderingDevice"/>.</summary>
		public void Dispose()
		{
			lock (SyncRoot)
			{
				if (_disposed)
				{
					return;
				}

				_disposed = true;
				FreeIfValid(Device, TriangleBuffer);
				FreeIfValid(Device, NodeBuffer);
				try
				{
					Device.Free();
				}
				catch
				{
				}
			}
		}
	}

	/// <summary>
	/// Creates a shared <see cref="GpuBakeSession"/> on the calling worker thread when supported by
	/// the bake policy (<see cref="Engine_BakePolicy.SharesLocalBakeDevice"/>).
	/// </summary>
	internal static GpuBakeSession? TryCreateSession(Engine_LevelShadowMaps.BvhTree worldBvh)
	{
		if (worldBvh.TriangleCount <= 0 ||
		    Engine_AppRoot.IsTestHost ||
		    Engine_RdHealth.IsDeviceLost ||
		    !Engine_BakePolicy.SharesLocalBakeDevice)
		{
			return null;
		}

		lock (SyncRoot)
		{
			if (Engine_RdHealth.IsDeviceLost)
			{
				return null;
			}

			RenderingDevice? rd = null;
			Rid nodeBuf = default;
			Rid triBuf = default;
			try
			{
				rd = RenderingServer.CreateLocalRenderingDevice();
				if (rd is null)
				{
					return null;
				}

				UploadBvh(rd, worldBvh, out nodeBuf, out triBuf);
				if (!nodeBuf.IsValid || !triBuf.IsValid)
				{
					FreeIfValid(rd, triBuf);
					FreeIfValid(rd, nodeBuf);
					rd.Free();
					return null;
				}

				return new GpuBakeSession(rd, nodeBuf, triBuf);
			}
			catch
			{
				if (rd is not null)
				{
					FreeIfValid(rd, triBuf);
					FreeIfValid(rd, nodeBuf);
					try { rd.Free(); } catch { }
				}

				return null;
			}
		}
	}

	/// <summary>
	/// Computes the next adaptive GPU dispatch batch size from the measured wall-time of the previous slice,
	/// clamping scaling steps so sudden sparse or dense regions transition smoothly without overshooting.
	/// </summary>
	public static int ComputeNextSliceUnits(
		int currentUnits,
		double elapsedMs,
		double targetSliceMs,
		int minUnits,
		int maxUnits)
	{
		int safeMin = Math.Max(1, minUnits);
		int safeMax = Math.Max(safeMin, maxUnits);
		int clampedCurrent = Math.Clamp(currentUnits, safeMin, safeMax);
		if (targetSliceMs <= 0.1)
		{
			return safeMin;
		}

		if (elapsedMs <= 0.05)
		{
			return Math.Clamp(clampedCurrent * 2, safeMin, safeMax);
		}

		double ratio = Math.Clamp(targetSliceMs / elapsedMs, 0.25, 2.0);
		int next = (int)Math.Round(clampedCurrent * ratio);
		return Math.Clamp(next, safeMin, safeMax);
	}

	/// <summary>
	/// Computes how many rendered frames a live-gameplay background GPU bake should yield after a slice
	/// that took <paramref name="elapsedMs"/> milliseconds.
	/// </summary>
	public static int ComputeYieldFrames(double elapsedMs, double targetSliceMs = LiveGameplayTargetSliceMs)
	{
		double budget = Math.Max(1.0, targetSliceMs);
		if (elapsedMs <= budget * 1.5)
		{
			return 1;
		}

		if (elapsedMs <= budget * 3.0)
		{
			return 2;
		}

		return 3;
	}

	/// <summary>
	/// Computes a conservative initial Ground AO strip height for the first probe dispatch so slow/TDR-sensitive
	/// GPUs can calibrate slice timing before ramping up to <paramref name="maxStripH"/>.
	/// </summary>
	public static int ComputeInitialAoStripRows(int terrainW, int maxStripH, bool paceLive)
	{
		int safeMax = Math.Max(1, maxStripH);
		int probeTexels = paceLive ? InitialLiveAoProbeTexels : InitialLoadAoProbeTexels;
		return Math.Clamp(probeTexels / Math.Max(1, terrainW), 1, safeMax);
	}

	/// <summary>
	/// Computes a conservative initial shadow-atlas batch light count for the first probe dispatch.
	/// </summary>
	public static int ComputeInitialShadowBatchLights(int hardCapLights, bool paceLive)
	{
		int safeCap = Math.Max(1, hardCapLights);
		return Math.Clamp(paceLive ? 1 : 2, 1, safeCap);
	}

	/// <summary>
	/// Computes the next probe batch size for GPU static GI baking based on the last slice duration,
	/// scaling quickly up under load cover and keeping slices small during live gameplay. Pure.
	/// </summary>
	public static int ComputeNextGiBatchSize(int currentBatch, double sliceMs, double targetMs, int hardCapBatch) =>
		ComputeNextSliceUnits(currentBatch, sliceMs, targetMs, 128, Math.Max(128, hardCapBatch));

	/// <summary>
	/// Computes a conservative initial static GI probe batch size depending on whether live gameplay pacing is active. Pure.
	/// </summary>
	public static int ComputeInitialGiBatchProbes(int probeCount, bool paceLive)
	{
		int cap = Math.Min(Math.Max(1, probeCount), paceLive ? InitialLiveGiBatchProbes : InitialLoadGiBatchProbes);
		return paceLive ? cap : Math.Max(64, cap);
	}

	/// <summary>
	/// Returns true when even minimal strip heights exceed twice the slice budget and whole-strip dispatches
	/// should dynamically switch to column-piece chunking via <see cref="Engine_BakePolicy.TraceAoInPieces"/>.
	/// </summary>
	public static bool ShouldEngageDynamicAoColumnChunking(
		int stripH,
		double sliceElapsedMs,
		double targetSliceMs,
		int activeTraceColumns,
		int terrainW) =>
		activeTraceColumns >= terrainW &&
		stripH <= 2 &&
		sliceElapsedMs > Math.Max(1.0, targetSliceMs) * 2.0;

	/// <summary>
	/// Puts a tree's nodes and triangles on <paramref name="rd"/> a few megabytes at a time. Exporting each
	/// whole buffer first held it twice more (the array and its native copy) next to the GPU's own: in a
	/// 5.7-million-triangle area that was over 700 MB at the peak, and a phone stopped the bake for memory.
	/// Flushes staging periodically and at completion so DMA transfers never stack into the first compute TDR budget.
	/// </summary>
	private static void UploadBvh(RenderingDevice rd, Engine_LevelShadowMaps.BvhTree bvh, out Rid nodeBuf, out Rid triBuf)
	{
		int nodeBytes = bvh.GpuNodeBytes;
		int triBytes = bvh.GpuTriangleBytes;
		nodeBuf = rd.StorageBufferCreate((uint)nodeBytes);
		triBuf = rd.StorageBufferCreate((uint)triBytes);
		byte[] chunk = new byte[Math.Min(BvhUploadChunkBytes, Math.Max(nodeBytes, triBytes))];
		UploadInChunks(rd, nodeBuf, nodeBytes, 32, chunk, bvh.WriteGpuNodes);
		UploadInChunks(rd, triBuf, triBytes, 64, chunk, bvh.WriteGpuTriangles);
		rd.Submit();
		rd.Sync();
	}

	private delegate void ChunkWriter(int first, Span<byte> dest);

	private static void UploadInChunks(RenderingDevice rd, Rid buffer, int totalBytes, int stride, byte[] chunk, ChunkWriter write)
	{
		int perChunk = Math.Max(1, chunk.Length / stride);
		int items = totalBytes / stride;
		long bytesSinceFlush = 0;
		for (int first = 0; first < items; first += perChunk)
		{
			int count = Math.Min(perChunk, items - first);
			int bytes = count * stride;
			byte[] block = bytes == chunk.Length ? chunk : new byte[bytes];
			write(first, block);
			rd.BufferUpdate(buffer, (uint)(first * stride), (uint)bytes, block);
			bytesSinceFlush += bytes;
			if (bytesSinceFlush >= UploadFlushIntervalBytes && (first + count) < items)
			{
				rd.Submit();
				rd.Sync();
				bytesSinceFlush = 0;
			}
		}
	}

	private static Rid CreateComputeShaderCached(
		RenderingDevice rd,
		string glslSource,
		string shaderName,
		ref byte[]? bytecodeCache,
		out string? compileError)
	{
		compileError = null;
		byte[]? cached;
		lock (SpirvCacheLock)
		{
			cached = bytecodeCache;
		}

		if (cached is { Length: > 0 })
		{
			using var cachedSpirv = new RDShaderSpirV
			{
				BytecodeCompute = cached,
			};
			Rid fromCache = rd.Shader(cachedSpirv, shaderName);
			if (fromCache.IsValid)
			{
				return fromCache;
			}
		}

		using RDShaderSpirV compiled = rd.CompileSpirV(new RDShaderSource
		{
			SourceCompute = glslSource,
			Language = RenderingDevice.ShaderLanguage.Glsl,
		});
		if (!string.IsNullOrEmpty(compiled.CompileErrorCompute))
		{
			compileError = compiled.CompileErrorCompute;
			return default;
		}

		byte[] freshBytes = compiled.BytecodeCompute;
		if (freshBytes is { Length: > 0 })
		{
			lock (SpirvCacheLock)
			{
				bytecodeCache ??= freshBytes;
			}
		}

		return rd.Shader(compiled, shaderName);
	}

	/// <summary>GLSL 450 compute shader for baking octahedral static lamp shadow tiles.</summary>
	private static string LoadComputeShader(string fileName)
	{
		var asm = typeof(Engine_GpuBvhBaker).Assembly;
		string suffix = "." + fileName;
		foreach (string name in asm.GetManifestResourceNames())
		{
			if (name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
			{
				using var stream = asm.GetManifestResourceStream(name)
					?? throw new InvalidOperationException($"Missing embedded compute shader '{name}'.");
				using var reader = new System.IO.StreamReader(stream);
				return reader.ReadToEnd();
			}
		}
		throw new InvalidOperationException($"Missing embedded compute shader matching '*{suffix}'.");
	}

	private static readonly Lazy<string> _ShadowAtlasShaderSource = new(() => LoadComputeShader("bvh_shadow_atlas.glsl"));

	/// <summary>Loaded from embedded <c>shaders/bvh_shadow_atlas.glsl</c>.</summary>
	public static string ShadowAtlasShaderSource => _ShadowAtlasShaderSource.Value;

	/// <summary>GLSL 450 compute shader for baking surface-aware ground and walkable-floor contact AO.</summary>
	private static readonly Lazy<string> _GroundAoShaderSource = new(() => LoadComputeShader("bvh_ground_ao.glsl"));

	/// <summary>Loaded from embedded <c>shaders/bvh_ground_ao.glsl</c>.</summary>
	public static string GroundAoShaderSource => _GroundAoShaderSource.Value;

	/// <summary>GLSL 450 compute shader for 5x5 height-aware bilateral filtering and RGBA8 packing of ground AO.</summary>
	private static readonly Lazy<string> _GroundAoFilterShaderSource = new(() => LoadComputeShader("bvh_ground_ao_filter.glsl"));

	/// <summary>Loaded from embedded <c>shaders/bvh_ground_ao_filter.glsl</c>.</summary>
	public static string GroundAoFilterShaderSource => _GroundAoFilterShaderSource.Value;

	private static readonly Lazy<string> _StaticGiShaderSource = new(() => LoadComputeShader("bvh_static_gi.glsl"));

	/// <summary>Loaded from embedded <c>shaders/bvh_static_gi.glsl</c>.</summary>
	public static string StaticGiShaderSource => _StaticGiShaderSource.Value;

	/// <summary>
	/// Ray-traces static shadow tiles on a worker-owned local <see cref="RenderingDevice"/> without stalling the main thread.
	/// </summary>
	public static bool TryBakeShadowAtlasGpu(
		Engine_LevelShadowMaps.BvhTree worldBvh,
		IReadOnlyList<Engine_LevelShadowMaps.BakeLightSpec> lights,
		int atlasResolution,
		int lightsPerMap,
		int tilesPerRow,
		int tileTotalSize,
		int innerSize,
		int sliceTexelCount,
		float texelAngle,
		ushort[] texels,
		Func<bool>? isCancelled = null) =>
		TryBakeShadowAtlasGpu(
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
			liveGameplayPaced: false,
			gpuSession: null);

	/// <summary>
	/// Ray-traces static shadow tiles on a worker-owned local <see cref="RenderingDevice"/>, optionally sharing
	/// <paramref name="gpuSession"/> and adapting slice sizes + inter-frame yields when <paramref name="liveGameplayPaced"/> is active.
	/// </summary>
	internal static bool TryBakeShadowAtlasGpu(
		Engine_LevelShadowMaps.BvhTree worldBvh,
		IReadOnlyList<Engine_LevelShadowMaps.BakeLightSpec> lights,
		int atlasResolution,
		int lightsPerMap,
		int tilesPerRow,
		int tileTotalSize,
		int innerSize,
		int sliceTexelCount,
		float texelAngle,
		ushort[] texels,
		Func<bool>? isCancelled,
		bool liveGameplayPaced,
		GpuBakeSession? gpuSession)
	{
		if (lights.Count == 0 || worldBvh.TriangleCount == 0 || Engine_AppRoot.IsTestHost || Engine_RdHealth.IsDeviceLost)
		{
			return false;
		}

		lock (SyncRoot)
		{
			if (isCancelled?.Invoke() == true || Engine_RdHealth.IsDeviceLost)
			{
				return false;
			}

			long bytesPerLight = (long)tileTotalSize * tileTotalSize * sizeof(uint);
			int hardCapLights = (int)Math.Clamp(
				Math.Min(Engine_BakePolicy.ShadowBatchLights(64), 32L * 1024L * 1024L / Math.Max(1L, bytesPerLight)),
				1L,
				lights.Count);
			bool initialPaceLive = liveGameplayPaced && !Engine_ServerSyncs.LoadCoverActive;
			int currentBatchLights = ComputeInitialShadowBatchLights(hardCapLights, initialPaceLive);

			// 48 bytes per light (3 x vec4: origin+range, spotFwd+spotCos, startNode+pad).
			const int strideBytes = 48;
			byte[] lightBytes = new byte[hardCapLights * strideBytes];
			int[] activeLightIndices = new int[hardCapLights];
			int outBufferBytes = (int)(hardCapLights * bytesPerLight);
			float invInner = 1.0f / innerSize;
			byte[] push = new byte[32];
			int groupsX = (tileTotalSize + 7) / 8;
			int groupsY = (tileTotalSize + 7) / 8;

			bool ownsDevice = gpuSession is null;
			RenderingDevice? rd = gpuSession?.Device;
			Rid shader = default;
			Rid pipeline = default;
			Rid nodeBuf = gpuSession?.NodeBuffer ?? default;
			Rid triBuf = gpuSession?.TriangleBuffer ?? default;
			Rid lightBuf = default;
			Rid outBuf = default;
			Rid uniformSet = default;
			bool pendingSubmission = false;

			try
			{
				if (ownsDevice)
				{
					rd = RenderingServer.CreateLocalRenderingDevice();
				}

				if (rd is null)
				{
					Interlocked.Increment(ref _cpuFallbackCount);
					return false;
				}

				shader = CreateComputeShaderCached(
					rd,
					ShadowAtlasShaderSource,
					"gpu_shadow_atlas_baker",
					ref _cachedShadowSpirv,
					out string? compileErr);
				if (!shader.IsValid)
				{
					if (!string.IsNullOrEmpty(compileErr) && !Engine_AppRoot.IsTestHost)
					{
						GD.PushWarning($"[gpu-bake] shadow atlas compute shader compile error: {compileErr}");
					}
					Interlocked.Increment(ref _cpuFallbackCount);
					return false;
				}

				pipeline = rd.ComputePipeline(shader);
				if (!pipeline.IsValid)
				{
					Interlocked.Increment(ref _cpuFallbackCount);
					return false;
				}

				if (ownsDevice)
				{
					UploadBvh(rd, worldBvh, out nodeBuf, out triBuf);
				}

				lightBuf = rd.StorageBufferCreate((uint)lightBytes.Length, lightBytes);
				outBuf = rd.StorageBufferCreate((uint)outBufferBytes);
				uniformSet = rd.UniformSet(new RDUniform[]
				{
					CreateStorageUniform(nodeBuf, 0),
					CreateStorageUniform(triBuf, 1),
					CreateStorageUniform(lightBuf, 2),
					CreateStorageUniform(outBuf, 3),
				}, shader, 0);

				if (!uniformSet.IsValid)
				{
					Interlocked.Increment(ref _cpuFallbackCount);
					return false;
				}

				int batchStart = 0;
				while (batchStart < lights.Count)
				{
					if (isCancelled?.Invoke() == true || Engine_RdHealth.IsDeviceLost)
					{
						return false;
					}

					int batchCount = Math.Min(currentBatchLights, lights.Count - batchStart);
					Span<float> lFloats = MemoryMarshal.Cast<byte, float>(lightBytes.AsSpan());
					Span<int> lInts = MemoryMarshal.Cast<byte, int>(lightBytes.AsSpan());
					int activeInBatch = 0;
					for (int k = 0; k < batchCount; k++)
					{
						int originalIdx = batchStart + k;
						Engine_LevelShadowMaps.BakeLightSpec l = lights[originalIdx];
						Engine_LevelShadowMaps.ComputeBakeLightBounds(in l, out Vector3 lMin, out Vector3 lMax);
						int startNode = worldBvh.FindLocalSubtreeRoot(
							lMin,
							lMax,
							Engine_LevelShadowMaps.BvhTree.SubtreeHasShadowCaster);
						if (startNode < 0)
						{
							continue;
						}

						int o = activeInBatch * 12;
						lFloats[o] = l.WorldOrigin.X;
						lFloats[o + 1] = l.WorldOrigin.Y;
						lFloats[o + 2] = l.WorldOrigin.Z;
						lFloats[o + 3] = l.MaxRange;
						lFloats[o + 4] = l.SpotForward.X;
						lFloats[o + 5] = l.SpotForward.Y;
						lFloats[o + 6] = l.SpotForward.Z;
						lFloats[o + 7] = l.IsSpot ? l.SpotCosLimit : -2.0f;
						lInts[o + 8] = startNode;
						lInts[o + 9] = 0;
						lInts[o + 10] = 0;
						lInts[o + 11] = 0;
						activeLightIndices[activeInBatch++] = originalIdx;
					}

					// If zero lights in this batch have any shadow caster in range, texels[] is already
					// pre-filled with MaxHalfDepthBits (0x7BFFu); skip the GPU dispatch completely!
					if (activeInBatch == 0)
					{
						batchStart += batchCount;
						continue;
					}

					BitConverter.TryWriteBytes(push.AsSpan(0), innerSize);
					BitConverter.TryWriteBytes(push.AsSpan(4), activeInBatch);
					BitConverter.TryWriteBytes(push.AsSpan(8), 0); // row_offset
					BitConverter.TryWriteBytes(push.AsSpan(12), tileTotalSize); // row_count (includes 1-texel gutter)
					BitConverter.TryWriteBytes(push.AsSpan(16), invInner);
					BitConverter.TryWriteBytes(push.AsSpan(20), texelAngle);
					BitConverter.TryWriteBytes(push.AsSpan(24), tileTotalSize); // pad0 = tile_total
					BitConverter.TryWriteBytes(push.AsSpan(28), 0);

					uint readBytes = (uint)(activeInBatch * bytesPerLight);
					long sliceStartTick = Stopwatch.GetTimestamp();

					rd.BufferUpdate(lightBuf, 0, (uint)(activeInBatch * strideBytes), lightBytes.AsSpan(0, activeInBatch * strideBytes).ToArray());
					long list = rd.ComputeListBegin();
					rd.ComputeListBindComputePipeline(list, pipeline);
					rd.ComputeListBindUniformSet(list, uniformSet, 0);
					rd.ComputeListSetPushConstant(list, push, (uint)push.Length);
					rd.ComputeListDispatch(list, (uint)groupsX, (uint)groupsY, (uint)activeInBatch);
					rd.ComputeListEnd();
					rd.Submit();
					pendingSubmission = true;

					rd.Sync();
					pendingSubmission = false;
					byte[] rawOut = rd.BufferGetData(outBuf, 0, readBytes);
					double sliceElapsedMs = (Stopwatch.GetTimestamp() - sliceStartTick) * (1000.0 / Stopwatch.Frequency);

					if (rawOut is null || rawOut.Length < readBytes)
					{
						return false;
					}

					byte[] batchBytes = rawOut;
					int tileTexelTotal = tileTotalSize * tileTotalSize;
					Parallel.For(0, activeInBatch, k =>
					{
						int lightIdx = activeLightIndices[k];
						int sliceIndex = lightIdx / lightsPerMap;
						int localIndex = lightIdx % lightsPerMap;
						int tileX = (localIndex % tilesPerRow) * tileTotalSize;
						int tileY = (localIndex / tilesPerRow) * tileTotalSize;
						int sliceOffset = sliceIndex * sliceTexelCount;

						ReadOnlySpan<uint> uintSpan = MemoryMarshal.Cast<byte, uint>(
							batchBytes.AsSpan(k * tileTexelTotal * sizeof(uint), tileTexelTotal * sizeof(uint)));

						for (int ty = 0; ty < tileTotalSize; ty++)
						{
							int dstRow = sliceOffset + (tileY + ty) * atlasResolution + tileX;
							int srcRow = ty * tileTotalSize;
							for (int tx = 0; tx < tileTotalSize; tx++)
							{
								texels[dstRow + tx] = (ushort)(uintSpan[srcRow + tx] & 0xFFFFu);
							}
						}
					});

					batchStart += batchCount;
					bool paceLive = liveGameplayPaced && !Engine_ServerSyncs.LoadCoverActive;
					double targetMs = paceLive ? LiveGameplayTargetSliceMs : LoadCoverTargetSliceMs;
					const int minBatchLights = 1;
					currentBatchLights = ComputeNextSliceUnits(batchCount, sliceElapsedMs, targetMs, minBatchLights, hardCapLights);
					if (paceLive && batchStart < lights.Count)
					{
						Engine_ServerSyncs.WaitForNextDrawnFrame(ComputeYieldFrames(sliceElapsedMs, LiveGameplayTargetSliceMs), 50, isCancelled);
					}
				}

				Interlocked.Increment(ref _gpuShadowBakeCount);
				return true;
			}
			catch (Exception ex)
			{
				Interlocked.Increment(ref _cpuFallbackCount);
				if (!Engine_AppRoot.IsTestHost)
				{
					GD.PushWarning($"[gpu-bake] shadow atlas GPU bake fell back to CPU: {ex.Message}");
				}
				return false;
			}
			finally
			{
				if (rd is not null)
				{
					if (pendingSubmission)
					{
						try { rd.Sync(); } catch { }
					}

					FreeIfValid(rd, uniformSet);
					FreeIfValid(rd, outBuf);
					FreeIfValid(rd, lightBuf);
					FreeIfValid(rd, pipeline);
					FreeIfValid(rd, shader);
					if (ownsDevice)
					{
						FreeIfValid(rd, triBuf);
						FreeIfValid(rd, nodeBuf);
						try { rd.Free(); } catch { }
					}
				}
			}
		}
	}

	/// <summary>
	/// Computes tight terrain height bounds over the crop rectangle directly from <paramref name="ghf"/>
	/// on the CPU in &lt;0.05 ms without allocating any intermediate <c>float[]</c> arrays.
	/// </summary>
	public static void ComputeTerrainHeightBounds(
		in GhfHeights ghf,
		float cropOriginX,
		float cropOriginZ,
		float cropSpanX,
		float cropSpanZ,
		out float minH,
		out float maxH)
	{
		minH = float.MaxValue;
		maxH = float.MinValue;
		if (ghf.Width < 2 || ghf.Height < 2 || ghf.Spacing <= 0.0f || ghf.Values.Length < ghf.Width * ghf.Height)
		{
			minH = 0.0f;
			maxH = 1.0f;
			return;
		}

		float invSpacing = 1.0f / ghf.Spacing;
		int x0 = Math.Clamp((int)MathF.Floor((cropOriginX - ghf.OriginX) * invSpacing), 0, ghf.Width - 1);
		int x1 = Math.Clamp((int)MathF.Ceiling((cropOriginX + cropSpanX - ghf.OriginX) * invSpacing), 0, ghf.Width - 1);
		int z0 = Math.Clamp((int)MathF.Floor((cropOriginZ - ghf.OriginZ) * invSpacing), 0, ghf.Height - 1);
		int z1 = Math.Clamp((int)MathF.Ceiling((cropOriginZ + cropSpanZ - ghf.OriginZ) * invSpacing), 0, ghf.Height - 1);

		float[] values = ghf.Values;
		int w = ghf.Width;
		for (int z = z0; z <= z1; z++)
		{
			int row = z * w;
			for (int x = x0; x <= x1; x++)
			{
				float h = values[row + x];
				if (float.IsFinite(h))
				{
					if (h < minH) minH = h;
					if (h > maxH) maxH = h;
				}
			}
		}

		if (minH > maxH)
		{
			minH = 0.0f;
			maxH = 1.0f;
		}
	}

	/// <summary>
	/// Ray-traces ground and walkable-floor contact AO on a worker-owned local <see cref="RenderingDevice"/>
	/// without stalling the main thread.
	/// </summary>
	public static bool TryBakeGroundAoGpu(
		Engine_LevelShadowMaps.BvhTree worldBvh,
		GhfHeights? primaryTerrain,
		int terrainW,
		int terrainH,
		float cropOriginX,
		float cropOriginZ,
		float cropSpanX,
		float cropSpanZ,
		float maxRadius,
		float minAo,
		out byte[] terrainAoBytes,
		out float terrainMinH,
		out float terrainMaxH,
		Func<bool>? isCancelled = null) =>
		TryBakeGroundAoGpu(
			worldBvh,
			primaryTerrain,
			terrainW,
			terrainH,
			cropOriginX,
			cropOriginZ,
			cropSpanX,
			cropSpanZ,
			maxRadius,
			minAo,
			out terrainAoBytes,
			out terrainMinH,
			out terrainMaxH,
			isCancelled,
			liveGameplayPaced: false,
			gpuSession: null);

	/// <summary>
	/// Ray-traces ground and walkable-floor contact AO on a worker-owned local <see cref="RenderingDevice"/>,
	/// optionally sharing <paramref name="gpuSession"/> and adapting strip heights + inter-frame yields when
	/// <paramref name="liveGameplayPaced"/> is active.
	/// </summary>
	internal static bool TryBakeGroundAoGpu(
		Engine_LevelShadowMaps.BvhTree worldBvh,
		GhfHeights? primaryTerrain,
		int terrainW,
		int terrainH,
		float cropOriginX,
		float cropOriginZ,
		float cropSpanX,
		float cropSpanZ,
		float maxRadius,
		float minAo,
		out byte[] terrainAoBytes,
		out float terrainMinH,
		out float terrainMaxH,
		Func<bool>? isCancelled,
		bool liveGameplayPaced,
		GpuBakeSession? gpuSession)
	{
		terrainAoBytes = Array.Empty<byte>();
		terrainMinH = 0.0f;
		terrainMaxH = 1.0f;

		if (terrainW <= 0 || terrainH <= 0 || worldBvh.TriangleCount == 0 || Engine_AppRoot.IsTestHost || Engine_RdHealth.IsDeviceLost)
		{
			return false;
		}

		lock (SyncRoot)
		{
			if (isCancelled?.Invoke() == true || Engine_RdHealth.IsDeviceLost)
			{
				return false;
			}

			Engine_LevelShadowMaps.BvhTree? aoBvh = worldBvh.BuildCroppedAoBvh(
				cropOriginX,
				cropOriginZ,
				cropSpanX,
				cropSpanZ,
				maxRadius + 0.35f);

			bool hasGhf = primaryTerrain is { Width: >= 2, Height: >= 2, Spacing: > 0.0f } validGhf &&
				validGhf.Values.Length >= validGhf.Width * validGhf.Height;
			GhfHeights ghf = hasGhf ? primaryTerrain! : new GhfHeights();

			if (hasGhf)
			{
				ComputeTerrainHeightBounds(
					in ghf,
					cropOriginX,
					cropOriginZ,
					cropSpanX,
					cropSpanZ,
					out terrainMinH,
					out terrainMaxH);
				if (float.IsFinite(aoBvh.RootMin.Y))
				{
					terrainMinH = MathF.Min(terrainMinH, aoBvh.RootMin.Y);
				}
				if (float.IsFinite(aoBvh.RootMax.Y))
				{
					terrainMaxH = MathF.Max(terrainMaxH, aoBvh.RootMax.Y);
				}
			}
			else
			{
				terrainMinH = float.IsFinite(aoBvh.RootMin.Y) ? aoBvh.RootMin.Y : 0.0f;
				terrainMaxH = float.IsFinite(aoBvh.RootMax.Y) ? aoBvh.RootMax.Y : 1.0f;
				if (terrainMaxH <= terrainMinH)
				{
					terrainMaxH = terrainMinH + 1.0f;
				}
			}

			float invHeightSpan = (terrainMaxH - terrainMinH) > 1e-4f ? 1.0f / (terrainMaxH - terrainMinH) : 0.0f;

			byte[]? ghfBytes;
			if (hasGhf)
			{
				ghfBytes = new byte[ghf.Values.Length * sizeof(float)];
				Buffer.BlockCopy(ghf.Values, 0, ghfBytes, 0, ghfBytes.Length);
			}
			else
			{
				ghfBytes = new byte[4];
			}

			int[]? xzGridInts = aoBvh.BuildXzSubtreeGrid(
				cropOriginX,
				cropOriginZ,
				cropSpanX,
				cropSpanZ,
				maxRadius,
				XzGridResolution);
			byte[]? xzGridBytes = new byte[xzGridInts.Length * sizeof(int)];
			Buffer.BlockCopy(xzGridInts, 0, xzGridBytes, 0, xzGridBytes.Length);
			xzGridInts = null;

			int desktopMaxRows = terrainW >= 7168 ? 256 : 512;
			int maxStripH = Math.Clamp(
				Engine_BakePolicy.AoStripRows(terrainW, desktopMaxRows),
				1,
				terrainH);
			bool initialPaceLive = liveGameplayPaced && !Engine_ServerSyncs.LoadCoverActive;
			int currentStripH = ComputeInitialAoStripRows(terrainW, maxStripH, initialPaceLive);

			// 5x5 height-aware bilateral filter requires a 2-row halo above and below each strip (+4 rows).
			int maxHaloH = maxStripH + 4;
			int midBufferBytes = terrainW * maxHaloH * 16;
			int outBufferBytes = terrainW * maxStripH * sizeof(uint);

			int ghfW = hasGhf ? ghf.Width : 0;
			int ghfH = hasGhf ? ghf.Height : 0;
			float ghfOriginX = hasGhf ? ghf.OriginX : 0.0f;
			float ghfOriginZ = hasGhf ? ghf.OriginZ : 0.0f;
			float ghfSpacing = hasGhf ? ghf.Spacing : 1.0f;

			bool ownsDevice = gpuSession is null;
			bool ownsAoBvhBuffers = ownsDevice || !ReferenceEquals(aoBvh, worldBvh);
			RenderingDevice? rd = gpuSession?.Device;
			Rid traceShader = default;
			Rid tracePipeline = default;
			Rid filterShader = default;
			Rid filterPipeline = default;
			Rid nodeBuf = ownsAoBvhBuffers ? default : gpuSession!.NodeBuffer;
			Rid triBuf = ownsAoBvhBuffers ? default : gpuSession!.TriangleBuffer;
			Rid ghfBuf = default;
			Rid xzGridBuf = default;
			Rid midBuf = default;
			Rid outBuf = default;
			Rid traceSet = default;
			Rid filterSet = default;
			bool pendingSubmission = false;

			try
			{
				if (ownsDevice)
				{
					rd = RenderingServer.CreateLocalRenderingDevice();
				}

				if (rd is null)
				{
					Interlocked.Increment(ref _cpuFallbackCount);
					return false;
				}

				traceShader = CreateComputeShaderCached(
					rd,
					GroundAoShaderSource,
					"gpu_ground_ao_baker",
					ref _cachedGroundAoSpirv,
					out string? traceCompileErr);
				filterShader = CreateComputeShaderCached(
					rd,
					GroundAoFilterShaderSource,
					"gpu_ground_ao_filter",
					ref _cachedGroundAoFilterSpirv,
					out string? filterCompileErr);
				if (!traceShader.IsValid || !filterShader.IsValid)
				{
					string? err = traceCompileErr ?? filterCompileErr;
					if (!string.IsNullOrEmpty(err) && !Engine_AppRoot.IsTestHost)
					{
						GD.PushWarning($"[gpu-bake] ground AO compute shader compile error: {err}");
					}
					Interlocked.Increment(ref _cpuFallbackCount);
					return false;
				}

				tracePipeline = rd.ComputePipeline(traceShader);
				filterPipeline = rd.ComputePipeline(filterShader);
				if (!tracePipeline.IsValid || !filterPipeline.IsValid)
				{
					Interlocked.Increment(ref _cpuFallbackCount);
					return false;
				}

				if (ownsAoBvhBuffers)
				{
					UploadBvh(rd, aoBvh!, out nodeBuf, out triBuf);
				}

				ghfBuf = rd.StorageBufferCreate((uint)ghfBytes!.Length, ghfBytes);
				xzGridBuf = rd.StorageBufferCreate((uint)xzGridBytes!.Length, xzGridBytes);
				// Release temporary cropped BVH + uploaded staging copies before allocating the output buffer.
				aoBvh = null;
				ghfBytes = null;
				xzGridInts = null;
				xzGridBytes = null;
				Engine_BakePolicy.BetweenSteps();
				midBuf = rd.StorageBufferCreate((uint)midBufferBytes);
				outBuf = rd.StorageBufferCreate((uint)outBufferBytes);

				traceSet = rd.UniformSet(new RDUniform[]
				{
					CreateStorageUniform(nodeBuf, 0),
					CreateStorageUniform(triBuf, 1),
					CreateStorageUniform(ghfBuf, 2),
					CreateStorageUniform(midBuf, 3),
					CreateStorageUniform(xzGridBuf, 4),
				}, traceShader, 0);

				filterSet = rd.UniformSet(new RDUniform[]
				{
					CreateStorageUniform(midBuf, 0),
					CreateStorageUniform(outBuf, 1),
				}, filterShader, 0);

				if (!traceSet.IsValid || !filterSet.IsValid)
				{
					Interlocked.Increment(ref _cpuFallbackCount);
					return false;
				}

				byte[] resultRgba8 = new byte[terrainW * terrainH * 4];
				byte[] tracePush = new byte[64];
				byte[] filterPush = new byte[32];
				int traceGroupsX = (terrainW + 7) / 8;
				int filterGroupsX = traceGroupsX;
				int activeTraceColumns = Engine_BakePolicy.AoTraceColumns(terrainW, maxStripH + 4);
				float minHCopy = terrainMinH;

				int rowOffset = 0;
				while (rowOffset < terrainH)
				{
					if (isCancelled?.Invoke() == true || Engine_RdHealth.IsDeviceLost)
					{
						return false;
					}

					int stripH = Math.Min(currentStripH, terrainH - rowOffset);
					int haloH = stripH + 4;
					int traceGroupsY = (haloH + 7) / 8;
					int filterGroupsY = (stripH + 7) / 8;

					BitConverter.TryWriteBytes(tracePush.AsSpan(0), terrainW);
					BitConverter.TryWriteBytes(tracePush.AsSpan(4), terrainH);
					BitConverter.TryWriteBytes(tracePush.AsSpan(8), rowOffset);
					BitConverter.TryWriteBytes(tracePush.AsSpan(12), haloH);
					BitConverter.TryWriteBytes(tracePush.AsSpan(16), ghfW);
					BitConverter.TryWriteBytes(tracePush.AsSpan(20), ghfH);
					BitConverter.TryWriteBytes(tracePush.AsSpan(24), ghfOriginX);
					BitConverter.TryWriteBytes(tracePush.AsSpan(28), ghfOriginZ);
					BitConverter.TryWriteBytes(tracePush.AsSpan(32), ghfSpacing);
					BitConverter.TryWriteBytes(tracePush.AsSpan(36), cropOriginX);
					BitConverter.TryWriteBytes(tracePush.AsSpan(40), cropOriginZ);
					BitConverter.TryWriteBytes(tracePush.AsSpan(44), cropSpanX);
					BitConverter.TryWriteBytes(tracePush.AsSpan(48), cropSpanZ);
					BitConverter.TryWriteBytes(tracePush.AsSpan(52), maxRadius);
					BitConverter.TryWriteBytes(tracePush.AsSpan(56), minAo);
					BitConverter.TryWriteBytes(tracePush.AsSpan(60), 0); // col_offset (whole strip by default)

					BitConverter.TryWriteBytes(filterPush.AsSpan(0), terrainW);
					BitConverter.TryWriteBytes(filterPush.AsSpan(4), stripH);
					BitConverter.TryWriteBytes(filterPush.AsSpan(8), 0);
					BitConverter.TryWriteBytes(filterPush.AsSpan(12), 0);
					BitConverter.TryWriteBytes(filterPush.AsSpan(16), minHCopy);
					BitConverter.TryWriteBytes(filterPush.AsSpan(20), invHeightSpan);
					BitConverter.TryWriteBytes(filterPush.AsSpan(24), 0.0f);
					BitConverter.TryWriteBytes(filterPush.AsSpan(28), 0.0f);

					int rowStrideBytes = terrainW * sizeof(uint);
					uint readBytes = (uint)(stripH * rowStrideBytes);
					long sliceStartTick = Stopwatch.GetTimestamp();

					if (activeTraceColumns < terrainW)
					{
						pendingSubmission = true;
						if (!Engine_BakePolicy.TraceAoInPieces(rd, tracePipeline, traceSet, tracePush,
							    activeTraceColumns, terrainW, traceGroupsY, filterPipeline, filterSet, filterPush, filterGroupsX, filterGroupsY))
						{
							pendingSubmission = false;
							return false;
						}
					}
					else
					{
						long list1 = rd.ComputeListBegin();
						rd.ComputeListBindComputePipeline(list1, tracePipeline);
						rd.ComputeListBindUniformSet(list1, traceSet, 0);
						rd.ComputeListSetPushConstant(list1, tracePush, (uint)tracePush.Length);
						rd.ComputeListDispatch(list1, (uint)traceGroupsX, (uint)traceGroupsY, 1);
						rd.ComputeListEnd();

						long list2 = rd.ComputeListBegin();
						rd.ComputeListBindComputePipeline(list2, filterPipeline);
						rd.ComputeListBindUniformSet(list2, filterSet, 0);
						rd.ComputeListSetPushConstant(list2, filterPush, (uint)filterPush.Length);
						rd.ComputeListDispatch(list2, (uint)filterGroupsX, (uint)filterGroupsY, 1);
						rd.ComputeListEnd();

						rd.Submit();
						pendingSubmission = true;
					}

					rd.Sync();
					pendingSubmission = false;
					byte[] stripOut = rd.BufferGetData(outBuf, 0, readBytes);
					double sliceElapsedMs = (Stopwatch.GetTimestamp() - sliceStartTick) * (1000.0 / Stopwatch.Frequency);

					if (stripOut is null || stripOut.Length < readBytes)
					{
						return false;
					}

					Buffer.BlockCopy(stripOut, 0, resultRgba8, rowOffset * rowStrideBytes, stripH * rowStrideBytes);
					rowOffset += stripH;

					bool paceLive = liveGameplayPaced && !Engine_ServerSyncs.LoadCoverActive;
					double targetMs = paceLive ? LiveGameplayTargetSliceMs : LoadCoverTargetSliceMs;
					const int stepMinStrip = 1;
					if (ShouldEngageDynamicAoColumnChunking(stripH, sliceElapsedMs, targetMs, activeTraceColumns, terrainW))
					{
						activeTraceColumns = Engine_BakePolicy.ConstrainedAoTraceColumns(terrainW, Math.Min(stripH + 4, maxStripH + 4));
					}
					currentStripH = ComputeNextSliceUnits(stripH, sliceElapsedMs, targetMs, stepMinStrip, maxStripH);
					if (paceLive && rowOffset < terrainH)
					{
						Engine_ServerSyncs.WaitForNextDrawnFrame(ComputeYieldFrames(sliceElapsedMs, LiveGameplayTargetSliceMs), 50, isCancelled);
					}
				}

				terrainAoBytes = resultRgba8;
				Interlocked.Increment(ref _gpuAoBakeCount);
				return true;
			}
			catch (Exception ex)
			{
				Interlocked.Increment(ref _cpuFallbackCount);
				if (!Engine_AppRoot.IsTestHost)
				{
					GD.PushWarning($"[gpu-bake] ground AO GPU bake fell back to CPU: {ex.Message}");
				}
				return false;
			}
			finally
			{
				if (rd is not null)
				{
					if (pendingSubmission)
					{
						try { rd.Sync(); } catch { }
					}

					FreeIfValid(rd, filterSet);
					FreeIfValid(rd, traceSet);
					FreeIfValid(rd, outBuf);
					FreeIfValid(rd, midBuf);
					FreeIfValid(rd, xzGridBuf);
					FreeIfValid(rd, ghfBuf);
					FreeIfValid(rd, filterPipeline);
					FreeIfValid(rd, tracePipeline);
					FreeIfValid(rd, filterShader);
					FreeIfValid(rd, traceShader);
					if (ownsAoBvhBuffers)
					{
						FreeIfValid(rd, triBuf);
						FreeIfValid(rd, nodeBuf);
					}
					if (ownsDevice)
					{
						try { rd.Free(); } catch { }
					}
				}
			}
		}
	}

	/// <summary>
	/// Ray-traces multi-bounce Directional L1-SH static lighting probes across sparse brick pools
	/// on a worker-owned local <see cref="RenderingDevice"/>, optionally sharing <paramref name="gpuSession"/>.
	/// </summary>
	internal static bool BakeStaticLighting(
		Engine_LevelShadowMaps.BvhTree worldBvh,
		IReadOnlyList<BakeGiLightSpec> lights,
		Vector3[] probePositions,
		int rayCount,
		int bounces,
		bool hasSky,
		bool liveGameplayPaced,
		Func<bool>? isCancelled,
		float[] outProbeResults,
		GpuBakeSession? gpuSession)
	{
		if (probePositions.Length == 0 ||
		    worldBvh.TriangleCount == 0 ||
		    outProbeResults.Length < probePositions.Length * 16 ||
		    Engine_AppRoot.IsTestHost ||
		    Engine_RdHealth.IsDeviceLost)
		{
			return false;
		}

		lock (SyncRoot)
		{
			if (isCancelled?.Invoke() == true || Engine_RdHealth.IsDeviceLost)
			{
				return false;
			}

			int probeCount = probePositions.Length;
			int lightCount = lights.Count;
			// 48 bytes per light (3 x vec4: pos_range, col_flags, spot_dir_cos).
			int lightBytesLen = Math.Max(48, lightCount * 48);
			byte[] lightBytes = new byte[lightBytesLen];
			Span<float> lightFloats = MemoryMarshal.Cast<byte, float>(lightBytes.AsSpan());
			Span<uint> lightUints = MemoryMarshal.Cast<byte, uint>(lightBytes.AsSpan());
			for (int i = 0; i < lightCount; i++)
			{
				BakeGiLightSpec l = lights[i];
				int o = i * 12;
				lightFloats[o + 0] = l.WorldOrigin.X;
				lightFloats[o + 1] = l.WorldOrigin.Y;
				lightFloats[o + 2] = l.WorldOrigin.Z;
				lightFloats[o + 3] = l.MaxRange;

				lightFloats[o + 4] = l.LinearColor.X * l.EffectiveEnergy;
				lightFloats[o + 5] = l.LinearColor.Y * l.EffectiveEnergy;
				lightFloats[o + 6] = l.LinearColor.Z * l.EffectiveEnergy;
				uint flags = 0u;
				if (l.Role == Engine_LevelLights.LightBakeRole.StaticBaked) flags |= 1u;
				else if (l.Role == Engine_LevelLights.LightBakeRole.StationaryHero) flags |= 2u;
				if (l.IsIndoor) flags |= 4u;
				if (l.IsSpot) flags |= 8u;
				lightUints[o + 7] = flags;

				lightFloats[o + 8] = l.SpotForward.X;
				lightFloats[o + 9] = l.SpotForward.Y;
				lightFloats[o + 10] = l.SpotForward.Z;
				lightFloats[o + 11] = l.SpotCosLimit;
			}

			byte[] probeBytes = new byte[probeCount * 16];
			Span<float> probeFloats = MemoryMarshal.Cast<byte, float>(probeBytes.AsSpan());
			for (int i = 0; i < probeCount; i++)
			{
				int o = i * 4;
				probeFloats[o + 0] = probePositions[i].X;
				probeFloats[o + 1] = probePositions[i].Y;
				probeFloats[o + 2] = probePositions[i].Z;
				probeFloats[o + 3] = 1.0f;
			}

			bool paceLive = liveGameplayPaced && !Engine_ServerSyncs.LoadCoverActive;
			int hardCapBatch = Math.Min(probeCount, paceLive ? 1024 : InitialLoadGiBatchProbes);
			int currentBatch = ComputeInitialGiBatchProbes(probeCount, paceLive);
			int outBufBytes = Math.Min(probeCount, InitialLoadGiBatchProbes) * 64; // 4 vec4s (64 bytes) per probe
			byte[] push = new byte[32];

			bool ownsDevice = gpuSession is null;
			RenderingDevice? rd = gpuSession?.Device;
			Rid shader = default;
			Rid pipeline = default;
			Rid nodeBuf = gpuSession?.NodeBuffer ?? default;
			Rid triBuf = gpuSession?.TriangleBuffer ?? default;
			Rid lightBuf = default;
			Rid probeBuf = default;
			Rid outBuf = default;
			Rid uniformSet = default;
			bool pendingSubmission = false;

			try
			{
				if (ownsDevice)
				{
					rd = RenderingServer.CreateLocalRenderingDevice();
				}

				if (rd is null)
				{
					Interlocked.Increment(ref _cpuFallbackCount);
					return false;
				}

				shader = CreateComputeShaderCached(
					rd,
					StaticGiShaderSource,
					"gpu_static_gi_baker",
					ref _cachedStaticGiSpirv,
					out string? compileErr);
				if (!shader.IsValid)
				{
					if (!string.IsNullOrEmpty(compileErr) && !Engine_AppRoot.IsTestHost)
					{
						GD.PushWarning($"[gpu-bake] static GI compute shader compile error: {compileErr}");
					}
					Interlocked.Increment(ref _cpuFallbackCount);
					return false;
				}

				pipeline = rd.ComputePipeline(shader);
				if (!pipeline.IsValid)
				{
					Interlocked.Increment(ref _cpuFallbackCount);
					return false;
				}

				if (ownsDevice)
				{
					UploadBvh(rd, worldBvh, out nodeBuf, out triBuf);
				}

				lightBuf = rd.StorageBufferCreate((uint)lightBytes.Length, lightBytes);
				probeBuf = rd.StorageBufferCreate((uint)probeBytes.Length, probeBytes);
				outBuf = rd.StorageBufferCreate((uint)outBufBytes);
				uniformSet = rd.UniformSet(new RDUniform[]
				{
					CreateStorageUniform(nodeBuf, 0),
					CreateStorageUniform(triBuf, 1),
					CreateStorageUniform(lightBuf, 2),
					CreateStorageUniform(probeBuf, 3),
					CreateStorageUniform(outBuf, 4),
				}, shader, 0);

				if (!uniformSet.IsValid)
				{
					Interlocked.Increment(ref _cpuFallbackCount);
					return false;
				}

				int probeOffset = 0;
				while (probeOffset < probeCount)
				{
					if (isCancelled?.Invoke() == true || Engine_RdHealth.IsDeviceLost)
					{
						return false;
					}

					int batchCount = Math.Min(currentBatch, probeCount - probeOffset);
					BitConverter.TryWriteBytes(push.AsSpan(0), probeOffset);
					BitConverter.TryWriteBytes(push.AsSpan(4), batchCount);
					BitConverter.TryWriteBytes(push.AsSpan(8), lightCount);
					BitConverter.TryWriteBytes(push.AsSpan(12), Math.Max(8, rayCount));
					BitConverter.TryWriteBytes(push.AsSpan(16), Math.Max(1, bounces));
					BitConverter.TryWriteBytes(push.AsSpan(20), hasSky ? 1 : 0);
					BitConverter.TryWriteBytes(push.AsSpan(24), 0.72f);
					BitConverter.TryWriteBytes(push.AsSpan(28), 0.55f);

					long sliceStart = Stopwatch.GetTimestamp();
					long list = rd.ComputeListBegin();
					rd.ComputeListBindComputePipeline(list, pipeline);
					rd.ComputeListBindUniformSet(list, uniformSet, 0);
					rd.ComputeListSetPushConstant(list, push, (uint)push.Length);
					rd.ComputeListDispatch(list, (uint)((batchCount + 63) / 64), 1, 1);
					rd.ComputeListEnd();

					pendingSubmission = true;
					rd.Submit();
					rd.Sync();
					pendingSubmission = false;

					uint readBytes = (uint)(batchCount * 64);
					byte[] sliceData = rd.BufferGetData(outBuf, 0, readBytes);
					if (sliceData is null || sliceData.Length < (int)readBytes)
					{
						Interlocked.Increment(ref _cpuFallbackCount);
						return false;
					}

					Buffer.BlockCopy(sliceData, 0, outProbeResults, probeOffset * 64, (int)readBytes);
					probeOffset += batchCount;

					double sliceMs = Stopwatch.GetElapsedTime(sliceStart).TotalMilliseconds;
					bool paceLiveNow = liveGameplayPaced && !Engine_ServerSyncs.LoadCoverActive;
					double targetMs = paceLiveNow ? LiveGameplayGiTargetSliceMs : LoadCoverTargetSliceMs;
					int activeHardCap = Math.Min(probeCount, paceLiveNow ? 1024 : InitialLoadGiBatchProbes);
					currentBatch = ComputeNextGiBatchSize(currentBatch, sliceMs, targetMs, activeHardCap);

					if (paceLiveNow && probeOffset < probeCount)
					{
						Engine_ServerSyncs.WaitForNextDrawnFrame(
							ComputeYieldFrames(sliceMs, LiveGameplayGiTargetSliceMs), 50, isCancelled);
					}
				}

				Interlocked.Increment(ref _gpuGiBakeCount);
				return true;
			}
			catch (Exception ex)
			{
				Interlocked.Increment(ref _cpuFallbackCount);
				if (!Engine_AppRoot.IsTestHost)
				{
					GD.PushWarning($"[gpu-bake] static GI GPU bake fell back to CPU: {ex.Message}");
				}
				return false;
			}
			finally
			{
				if (rd is not null)
				{
					if (pendingSubmission)
					{
						try { rd.Sync(); } catch { }
					}

					FreeIfValid(rd, uniformSet);
					FreeIfValid(rd, outBuf);
					FreeIfValid(rd, probeBuf);
					FreeIfValid(rd, lightBuf);
					FreeIfValid(rd, pipeline);
					FreeIfValid(rd, shader);
					if (ownsDevice)
					{
						FreeIfValid(rd, triBuf);
						FreeIfValid(rd, nodeBuf);
						try { rd.Free(); } catch { }
					}
				}
			}
		}
	}

	private static RDUniform CreateStorageUniform(Rid buffer, int binding)
	{
		var u = new RDUniform
		{
			UniformType = RenderingDevice.UniformType.StorageBuffer,
			Binding = binding,
		};
		u.AddId(buffer);
		return u;
	}

	private static void FreeIfValid(RenderingDevice rd, Rid rid)
	{
		if (rid.IsValid)
		{
			try
			{
				rd.FreeRid(rid);
			}
			catch
			{
			}
		}
	}
}
