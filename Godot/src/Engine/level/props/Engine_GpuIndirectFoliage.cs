using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Godot;
using Godot.Collections;
using Refii.Core;
using Refii.Lighting;

namespace Refii.Level;

/// <summary>
/// Godot 4.7 GPU-driven Indirect MultiMesh foliage culling manager.
/// Upgrades dense, non-shadowed foliage batches (&gt;= 64 instances on Forward+) to
/// <c>useIndirect: true</c> and dispatches per-plant frustum, draw-distance, and Hi-Z
/// occlusion culling directly into Godot's indirect draw command &amp; instance SSBOs.
/// </summary>
public static class Engine_GpuIndirectFoliage
{
    public const string CullShaderPath = "res://src/Engine/level/props/fable_multimesh_cull.glsl";
    public const int MinInstances = 64;

    private const int SourceInstanceFloats = 20; // 16 transform+color + 4 world_sphere
    private const int SourceInstanceBytes = SourceInstanceFloats * sizeof(float);
    private const int CullParamsBytes = 16 * 4 + 6 * 16 + 16 + 16 + 16 + 6 * 16 + 16; // mat4 + 6 planes v0 + cam v0 + hiz + uvec4 + 6 planes v1 + cam v1 = 320 bytes
    private const int PushBytesSize = 16;

    /// <summary>Automatic feature toggle (enabled by default on Forward+; falls back cleanly if RD unsupported).</summary>
    public static bool Enabled { get; set; } = true;

    /// <summary>Opt-in 2 Hz readback of GPU indirect command buffers (0.00 ms overhead when false).</summary>
    public static bool DiagnosticsReadbackEnabled { get; set; }

    private static bool? _runtimeSupported;
    private static bool _setMeshBeforeAllocate;
    public static bool IsRuntimeSupported =>
        _runtimeSupported ?? (!Engine_AppRoot.IsTestHost && !Engine_Platform.IsMobileRenderer);

    public readonly record struct BatchDiagnostic(string Label, int TotalInstances, int DrawnInstances)
    {
        public float CulledPercent => TotalInstances > 0
            ? MathF.Max(0f, (TotalInstances - DrawnInstances) * 100f / TotalInstances)
            : 0f;
    }

    public static int ActiveBatchCount { get; private set; }
    public static long TotalIndirectInstances { get; private set; }

    internal sealed class BatchEntry
    {
        public required string Label;
        public Rid MultiMeshRid;
        public volatile bool BuffersResolved;
        public Rid SourceBuffer;
        public Rid DestBuffer;
        public Rid CommandBuffer;
        public byte[]? PendingSourceBytes;
        public required int InstanceCount;
        public required int SurfaceCount;
        public required float MaxDrawDist;
        public volatile bool Detached;
        public int LastDrawnInstances;
        public readonly Engine_UniformSetKey UniformSet = new(6);
    }

    private static long _lastDiagReadbackTicks;

    private static readonly object Sync = new();
    private static readonly List<BatchEntry> Batches = new();
    private static volatile BatchEntry[] _snapshot = System.Array.Empty<BatchEntry>();
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<MultiMesh, float[]> StagedSourceBuffers = new();

    /// <summary>Stages probe-colored 16-float instance slots at build time to avoid a render-thread buffer readback on upgrade.</summary>
    public static void StageSourceBuffer(MultiMesh mm, float[] slots16) =>
        StagedSourceBuffers.AddOrUpdate(mm, slots16);

    public static float[]? ConsumeStagedBuffer(MultiMesh mm)
    {
        if (StagedSourceBuffers.TryGetValue(mm, out float[]? buf))
        {
            StagedSourceBuffers.Remove(mm);
            return buf;
        }
        return null;
    }

    private static bool _subscribed;
    private static bool _initAttempted;
    private static bool _ready;
    private static bool _loggedDispatchError;
    private static Rid _shader;
    private static Rid _pipeline;
    private static Rid _nearestSampler;
    private static Rid _sharedParamsBuffer;
    private static readonly float[] _paramsFloats = new float[CullParamsBytes / 4];
    private static readonly byte[] _paramsBytes = new byte[CullParamsBytes];
    private static readonly byte[] _pushScratch = new byte[PushBytesSize];
    private static readonly List<(BatchEntry Entry, Rid Set, Rid CmdBuffer)> _dispatchQueue = new();

    /// <summary>Packs the 16-byte std430 per-batch push constant struct for <c>fable_multimesh_cull.glsl</c>. Pure.</summary>
    public static void PackBatchPushConstants(
        uint mode,
        uint instanceCount,
        uint surfaceCount,
        float maxDist,
        Span<byte> destination)
    {
        MemoryMarshal.Write(destination[..4], mode);
        MemoryMarshal.Write(destination.Slice(4, 4), instanceCount);
        MemoryMarshal.Write(destination.Slice(8, 4), surfaceCount);
        MemoryMarshal.Write(destination.Slice(12, 4), maxDist);
    }

    /// <summary>Probes Godot 4.7 indirect MultiMesh RD buffer support once on the main thread.</summary>
    public static bool ProbeIndirectSupport()
    {
        if (_runtimeSupported.HasValue)
        {
            return _runtimeSupported.Value;
        }

        if (!Enabled || Engine_AppRoot.IsTestHost || Engine_Platform.IsMobileRenderer ||
            Engine_RdHealth.IsDeviceLost || RenderingServer.GetRenderingDevice() is null)
        {
            _runtimeSupported = false;
            return false;
        }

        // Pre-verify that the cull compute shader resource can be loaded so batches never upgrade to 0-drawn indirect buffers.
        bool shaderAvailable = (ResourceLoader.Exists(CullShaderPath) && GD.Load<RDShaderFile>(CullShaderPath)?.GetSpirV()?.CompileErrorCompute.Length == 0) ||
            FileAccess.FileExists(CullShaderPath);
        if (!shaderAvailable)
        {
            _runtimeSupported = false;
            GD.PrintErr($"[indirect-foliage] probe: cull compute shader unavailable at '{CullShaderPath}'; indirect foliage disabled");
            return false;
        }

        // Godot's indirect command buffer is sized per mesh surface: a probe MultiMesh MUST have
        // a mesh attached or MultimeshGetCommandBufferRdRid returns an invalid RID.
        var probeMesh = new ArrayMesh();
        var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = new Vector3[] { Vector3.Zero, Vector3.Right, Vector3.Up };
        arrays[(int)Mesh.ArrayType.Index] = new int[] { 0, 1, 2 };
        Engine_ArrayMeshes.AddSurface(probeMesh, Mesh.PrimitiveType.Triangles, arrays);

        try
        {
            if (TryProbeOrder(probeMesh.GetRid(), setMeshFirst: false))
            {
                _setMeshBeforeAllocate = false;
                _runtimeSupported = true;
            }
            else if (TryProbeOrder(probeMesh.GetRid(), setMeshFirst: true))
            {
                _setMeshBeforeAllocate = true;
                _runtimeSupported = true;
            }
            else
            {
                _runtimeSupported = false;
            }

            GD.Print($"[indirect-foliage] probe: supported={_runtimeSupported.Value}, setMeshBeforeAllocate={_setMeshBeforeAllocate}");
            return _runtimeSupported.Value;
        }
        finally
        {
            probeMesh.Dispose();
        }
    }

    private static bool TryProbeOrder(Rid meshRid, bool setMeshFirst)
    {
        Rid mm = RenderingServer.MultimeshCreate();
        try
        {
            if (setMeshFirst)
            {
                RenderingServer.MultimeshSetMesh(mm, meshRid);
                RenderingServer.MultimeshAllocateData(
                    mm, 1, RenderingServer.MultimeshTransformFormat.Transform3D,
                    colorFormat: true, customDataFormat: false, useIndirect: true);
            }
            else
            {
                RenderingServer.MultimeshAllocateData(
                    mm, 1, RenderingServer.MultimeshTransformFormat.Transform3D,
                    colorFormat: true, customDataFormat: false, useIndirect: true);
                RenderingServer.MultimeshSetMesh(mm, meshRid);
            }

            Rid dst = RenderingServer.MultimeshGetBufferRdRid(mm);
            Rid cmd = RenderingServer.MultimeshGetCommandBufferRdRid(mm);
            return dst.IsValid && cmd.IsValid;
        }
        finally
        {
            if (mm.IsValid)
            {
                RenderingServer.FreeRid(mm);
            }
        }
    }

    /// <summary>Pure geometric/policy eligibility check independent of GPU/RD probe state.</summary>
    public static bool IsCandidateEligible(bool forwardPlus, bool isFoliage, bool castsShadow, int instanceCount) =>
        forwardPlus && isFoliage && !castsShadow && instanceCount >= MinInstances;

    /// <summary>Runtime eligibility check: Forward+ with verified RD indirect support, foliage, non-shadowed, &gt;= 64 instances.</summary>
    public static bool IsEligible(bool forwardPlus, bool isFoliage, bool castsShadow, int instanceCount) =>
        Enabled && IsRuntimeSupported && IsCandidateEligible(forwardPlus, isFoliage, castsShadow, instanceCount);

    /// <summary>
    /// Attempts to upgrade <paramref name="node"/>'s static <see cref="MultiMesh"/> to a Godot 4.7
    /// GPU-driven indirect MultiMesh. Returns <c>false</c> cleanly if RD or indirect buffers are unavailable,
    /// leaving the caller's static MultiMesh untouched as fallback.
    /// </summary>
    public static bool TryUpgradeBatch(
        MultiMeshInstance3D node,
        ArrayMesh mesh,
        IReadOnlyList<Transform3D> localTransforms,
        float[]? sourceBuffer16,
        float maxDrawDist,
        string? label = null)
    {
        if (!Enabled || Engine_AppRoot.IsTestHost || Engine_Platform.IsMobileRenderer ||
            Engine_RdHealth.IsDeviceLost || localTransforms.Count < MinInstances)
        {
            return false;
        }

        RenderingDevice? rd = RenderingServer.GetRenderingDevice();
        if (rd is null)
        {
            _runtimeSupported = false;
            return false;
        }

        int surfaceCount = mesh.GetSurfaceCount();
        if (surfaceCount <= 0)
        {
            return false;
        }

        int count = localTransforms.Count;
        var indirectMm = new MultiMesh();
        Rid mmRid = indirectMm.GetRid();

        static void AllocateIndirectMultiMesh(Rid rid, Rid meshRid, int instanceCount, bool setMeshFirst)
        {
            if (setMeshFirst)
            {
                RenderingServer.MultimeshSetMesh(rid, meshRid);
                RenderingServer.MultimeshAllocateData(
                    rid,
                    instanceCount,
                    RenderingServer.MultimeshTransformFormat.Transform3D,
                    colorFormat: true,
                    customDataFormat: false,
                    useIndirect: true);
            }
            else
            {
                RenderingServer.MultimeshAllocateData(
                    rid,
                    instanceCount,
                    RenderingServer.MultimeshTransformFormat.Transform3D,
                    colorFormat: true,
                    customDataFormat: false,
                    useIndirect: true);
                RenderingServer.MultimeshSetMesh(rid, meshRid);
            }
        }

        Rid dstBuf = default;
        Rid cmdBuf = default;
        bool buffersResolved = false;

        if (_runtimeSupported == true)
        {
            // Fast non-blocking path under `--render-thread separate`: enqueue Multimesh allocation
            // and resolve its internal RD RIDs sequentially on the render thread after allocation drains.
            AllocateIndirectMultiMesh(mmRid, mesh.GetRid(), count, _setMeshBeforeAllocate);
        }
        else
        {
            AllocateIndirectMultiMesh(mmRid, mesh.GetRid(), count, _setMeshBeforeAllocate);
            dstBuf = RenderingServer.MultimeshGetBufferRdRid(mmRid);
            cmdBuf = RenderingServer.MultimeshGetCommandBufferRdRid(mmRid);
            if (!dstBuf.IsValid || !cmdBuf.IsValid)
            {
                indirectMm.Dispose();
                indirectMm = new MultiMesh();
                mmRid = indirectMm.GetRid();
                bool altOrder = !_setMeshBeforeAllocate;
                AllocateIndirectMultiMesh(mmRid, mesh.GetRid(), count, altOrder);
                dstBuf = RenderingServer.MultimeshGetBufferRdRid(mmRid);
                cmdBuf = RenderingServer.MultimeshGetCommandBufferRdRid(mmRid);
                if (dstBuf.IsValid && cmdBuf.IsValid)
                {
                    _setMeshBeforeAllocate = altOrder;
                }
            }

            if (!dstBuf.IsValid || !cmdBuf.IsValid)
            {
                _runtimeSupported = false;
                indirectMm.Dispose();
                return false;
            }

            _runtimeSupported = true;
            buffersResolved = true;
        }

        Aabb localAabb = mesh.GetAabb();
        Vector3 localCenter = localAabb.GetCenter();
        float localRadius = MathF.Max(localAabb.Size.Length() * 0.5f, 0.25f);
        Transform3D nodeWorld = node.IsInsideTree() ? node.GlobalTransform : node.Transform;

        // Pack directly into the final upload byte buffer (eliminates duplicate LOH float[] + BlockCopy).
        byte[] srcBytes = new byte[count * SourceInstanceBytes];
        Span<float> srcFloats = MemoryMarshal.Cast<byte, float>(srcBytes.AsSpan());
        for (int i = 0; i < count; i++)
        {
            int dstOff = i * SourceInstanceFloats;
            Transform3D xform = localTransforms[i];
            if (sourceBuffer16 is not null && sourceBuffer16.Length >= (i + 1) * 16)
            {
                sourceBuffer16.AsSpan(i * 16, 16).CopyTo(srcFloats.Slice(dstOff, 16));
            }
            else
            {
                Engine_PropShadow.WriteSlot(srcFloats, dstOff, xform);
                srcFloats[dstOff + 12] = 1f;
                srcFloats[dstOff + 13] = 1f;
                srcFloats[dstOff + 14] = 1f;
                srcFloats[dstOff + 15] = 1f;
            }

            Transform3D worldInst = nodeWorld * xform;
            Vector3 worldCenter = worldInst * localCenter;
            Vector3 scale = worldInst.Basis.Scale.Abs();
            float maxScale = MathF.Max(scale.X, MathF.Max(scale.Y, scale.Z));
            srcFloats[dstOff + 16] = worldCenter.X;
            srcFloats[dstOff + 17] = worldCenter.Y;
            srcFloats[dstOff + 18] = worldCenter.Z;
            srcFloats[dstOff + 19] = localRadius * MathF.Max(0.1f, maxScale);
        }

        // Preserve tight batch CustomAabb and disable coarse node-center VisibilityRangeEnd so
        // consolidated region foliage is culled strictly per plant by fable_multimesh_cull.glsl.
        if (node.Multimesh is { } prevMm)
        {
            indirectMm.CustomAabb = prevMm.CustomAabb;
        }

        node.Multimesh = indirectMm;
        node.VisibilityRangeEnd = 0f;
        node.VisibilityRangeEndMargin = 0f;
        // Ground foliage indirect batches never cast recognisable features in rippled 272p planar water reflections.
        node.Layers &= ~Engine_ReflectionLayer.Mask;

        // Defer StorageBuffer/UniformBuffer creation onto the render thread inside DispatchCore
        // so separate-render-thread D3D12 never allocates/uploads RD buffers from the main thread.
        var entry = new BatchEntry
        {
            Label = !string.IsNullOrWhiteSpace(label) ? label : node.Name.ToString(),
            MultiMeshRid = mmRid,
            BuffersResolved = buffersResolved,
            SourceBuffer = default,
            DestBuffer = dstBuf,
            CommandBuffer = cmdBuf,
            PendingSourceBytes = srcBytes,
            InstanceCount = count,
            SurfaceCount = surfaceCount,
            MaxDrawDist = maxDrawDist,
        };

        node.TreeExiting += () => DetachBatch(entry);

        lock (Sync)
        {
            if (!_subscribed)
            {
                _subscribed = true;
                Engine_HiZPyramidEffect.OnHiZPyramidReady += DispatchOnRenderThread;
            }

            Batches.Add(entry);
            _snapshot = Batches.ToArray();
            ActiveBatchCount = Batches.Count;
            TotalIndirectInstances += count;
        }

        if (!buffersResolved)
        {
            // Queued on RenderingServer's command queue strictly AFTER MultimeshAllocateData,
            // preventing premature MultimeshGetBufferRdRid calls inside OnHiZPyramidReady.
            RenderingServer.CallOnRenderThread(Callable.From(() => ResolveBatchOnRenderThread(entry)));
        }

        return true;
    }

    public static bool ShouldDispatchBatch(bool detached, bool buffersResolved, bool multiMeshRidValid) =>
        !detached && buffersResolved && multiMeshRidValid;

    private static void ResolveBatchOnRenderThread(BatchEntry entry)
    {
        if (entry.Detached || !entry.MultiMeshRid.IsValid)
        {
            return;
        }

        Rid resolvedDst = RenderingServer.MultimeshGetBufferRdRid(entry.MultiMeshRid);
        Rid resolvedCmd = RenderingServer.MultimeshGetCommandBufferRdRid(entry.MultiMeshRid);
        if (!resolvedDst.IsValid || !resolvedCmd.IsValid)
        {
            return;
        }

        lock (Sync)
        {
            if (entry.Detached)
            {
                return;
            }

            entry.DestBuffer = resolvedDst;
            entry.CommandBuffer = resolvedCmd;
            entry.BuffersResolved = true;
        }
    }

    private static void DetachBatch(BatchEntry entry)
    {
        lock (Sync)
        {
            entry.Detached = true;
            entry.PendingSourceBytes = null;
            if (Batches.Remove(entry))
            {
                _snapshot = Batches.Count == 0 ? System.Array.Empty<BatchEntry>() : Batches.ToArray();
                ActiveBatchCount = Batches.Count;
                TotalIndirectInstances = Math.Max(0, TotalIndirectInstances - entry.InstanceCount);
            }
            if (entry.SourceBuffer.IsValid)
            {
                Engine_RdRetire.RetireBuffer(entry.SourceBuffer);
                entry.SourceBuffer = default;
            }
        }
    }

    /// <summary>
    /// Updates the per-instance culling cutoff for an already-registered indirect foliage batch.
    /// Returns true if the node owns an active indirect batch.
    /// </summary>
    public static bool UpdateBatchMaxDrawDist(MultiMeshInstance3D node, float maxDrawDist)
    {
        if (node.Multimesh is not { } mm)
        {
            return false;
        }

        Rid rid = mm.GetRid();
        if (!rid.IsValid)
        {
            return false;
        }

        float clamped = maxDrawDist > 0f && float.IsFinite(maxDrawDist) ? maxDrawDist : 0f;
        bool updated = false;
        lock (Sync)
        {
            foreach (BatchEntry entry in Batches)
            {
                if (entry.MultiMeshRid == rid)
                {
                    entry.MaxDrawDist = clamped;
                    updated = true;
                }
            }
        }

        return updated;
    }

    /// <summary>Opaque handle holding suspended indirect foliage batches for a parked region.</summary>
    public sealed class ParkedBatches
    {
        internal readonly List<BatchEntry> Items;
        internal ParkedBatches(List<BatchEntry> items) => Items = items;
    }

    /// <summary>Suspends active indirect batches for region parking without retiring their GPU RD buffers.</summary>
    public static ParkedBatches? ParkActiveBatches()
    {
        lock (Sync)
        {
            if (Batches.Count == 0)
            {
                return null;
            }

            _snapshot = System.Array.Empty<BatchEntry>();
            var items = new List<BatchEntry>(Batches.Count);
            for (int i = 0; i < Batches.Count; i++)
            {
                BatchEntry b = Batches[i];
                b.Detached = true;
                items.Add(b);
            }

            Batches.Clear();
            ActiveBatchCount = 0;
            TotalIndirectInstances = 0;
            return new ParkedBatches(items);
        }
    }

    /// <summary>Resumes previously parked indirect batches when their region remounts.</summary>
    public static void RestoreParkedBatches(ParkedBatches? parked)
    {
        if (parked is null || parked.Items.Count == 0)
        {
            return;
        }

        lock (Sync)
        {
            long totalInstances = 0;
            for (int i = 0; i < parked.Items.Count; i++)
            {
                BatchEntry b = parked.Items[i];
                b.Detached = false;
                Batches.Add(b);
            }

            for (int i = 0; i < Batches.Count; i++)
            {
                totalInstances += Batches[i].InstanceCount;
            }

            _snapshot = Batches.ToArray();
            ActiveBatchCount = Batches.Count;
            TotalIndirectInstances = totalInstances;
            parked.Items.Clear();
        }
    }

    /// <summary>Retires GPU RD buffers of parked indirect batches when their region is evicted.</summary>
    public static void DiscardParkedBatches(ParkedBatches? parked)
    {
        if (parked is null)
        {
            return;
        }

        for (int i = 0; i < parked.Items.Count; i++)
        {
            BatchEntry b = parked.Items[i];
            b.Detached = true;
            b.PendingSourceBytes = null;
            if (b.SourceBuffer.IsValid)
            {
                Engine_RdRetire.RetireBuffer(b.SourceBuffer);
                b.SourceBuffer = default;
            }
        }

        parked.Items.Clear();
    }

    /// <summary>
    /// Synchronously detaches all indirect batches BEFORE region <c>QueueFree()</c> so the render
    /// thread never dispatches against freed MultiMesh RD buffers or cross-thread freeing nodes.
    /// </summary>
    public static void DetachAllOnMainThread()
    {
        lock (Sync)
        {
            _snapshot = System.Array.Empty<BatchEntry>();
            for (int i = 0; i < Batches.Count; i++)
            {
                BatchEntry b = Batches[i];
                b.Detached = true;
                b.PendingSourceBytes = null;
                if (b.SourceBuffer.IsValid)
                {
                    Engine_RdRetire.RetireBuffer(b.SourceBuffer);
                    b.SourceBuffer = default;
                }
            }

            Batches.Clear();
            ActiveBatchCount = 0;
            TotalIndirectInstances = 0;
        }
    }

    private static bool EnsurePipeline(RenderingDevice rd)
    {
        if (_ready)
        {
            return _pipeline.IsValid;
        }

        if (_initAttempted)
        {
            return false;
        }

        _initAttempted = true;
        RDShaderSpirV? spirv = null;
        if (ResourceLoader.Exists(CullShaderPath) && GD.Load<RDShaderFile>(CullShaderPath) is { } imported)
        {
            spirv = imported.GetSpirV();
        }

        if (spirv is null || spirv.CompileErrorCompute.Length != 0)
        {
            string raw = FileAccess.GetFileAsString(CullShaderPath);
            if (string.IsNullOrEmpty(raw))
            {
                GD.PrintErr($"[indirect-foliage] could not load compute shader '{CullShaderPath}'");
                return false;
            }

            int nl = raw.IndexOf('\n');
            if (raw.StartsWith("#[compute]", StringComparison.Ordinal) && nl >= 0)
            {
                raw = raw[(nl + 1)..];
            }

            spirv = rd.ShaderCompileSpirVFromSource(new RDShaderSource
            {
                Language = RenderingDevice.ShaderLanguage.Glsl,
                SourceCompute = raw,
            });
        }

        if (spirv.CompileErrorCompute.Length != 0)
        {
            GD.PrintErr($"[indirect-foliage] shader compile failed: {spirv.CompileErrorCompute}");
            return false;
        }

        _shader = rd.Shader(spirv);
        if (!_shader.IsValid)
        {
            GD.PrintErr("[indirect-foliage] failed to create RD shader");
            return false;
        }

        _pipeline = rd.ComputePipeline(_shader);
        _nearestSampler = rd.Sampler(new RDSamplerState
        {
            MinFilter = RenderingDevice.SamplerFilter.Nearest,
            MagFilter = RenderingDevice.SamplerFilter.Nearest,
            MipFilter = RenderingDevice.SamplerFilter.Nearest,
            RepeatU = RenderingDevice.SamplerRepeatMode.ClampToEdge,
            RepeatV = RenderingDevice.SamplerRepeatMode.ClampToEdge,
        });
        _sharedParamsBuffer = rd.UniformBufferCreate(CullParamsBytes, new byte[CullParamsBytes]);
        _ready = _pipeline.IsValid && _nearestSampler.IsValid && _sharedParamsBuffer.IsValid;
        if (!_ready)
        {
            GD.PrintErr($"[indirect-foliage] failed to create compute pipeline (pipeline={_pipeline.IsValid}, sampler={_nearestSampler.IsValid}, params={_sharedParamsBuffer.IsValid})");
        }
        return _ready;
    }

    private static void DispatchOnRenderThread(
        RenderingDevice rd,
        Rid hizTex,
        Vector2I hizSize,
        int mipCount,
        Projection viewProj)
    {
        if (!Enabled || Engine_RdHealth.IsDeviceLost || !hizTex.IsValid)
        {
            return;
        }

        BatchEntry[] snapshot = _snapshot;
        if (snapshot.Length == 0)
        {
            return;
        }

        try
        {
            DispatchCore(rd, hizTex, hizSize, mipCount, in viewProj, snapshot);
        }
        catch (Exception ex)
        {
            if (!_loggedDispatchError)
            {
                _loggedDispatchError = true;
                GD.PrintErr($"[indirect-foliage] dispatch error (suppressed further logs): {ex}");
            }
        }
    }

    private static void DispatchCore(
        RenderingDevice rd,
        Rid hizTex,
        Vector2I hizSize,
        int mipCount,
        in Projection viewProj,
        BatchEntry[] snapshot)
    {
        if (!EnsurePipeline(rd))
        {
            return;
        }

        if (!Engine_VisibilityOracle.TryGetViewEye(0, out Vector3 camEye) ||
            Engine_VisibilityOracle.GetViewPlanes(0) is not { Length: >= 6 } planes)
        {
            return;
        }

        // Disable Hi-Z in split-screen or during rapid camera turns while still performing
        // full per-plant GPU frustum + draw distance culling.
        Vector3 camEye1 = default;
        Plane[]? planes1 = null;
        bool hasView1 = !Engine_VisibilityOracle.FreezeCamera &&
            Engine_VisibilityOracle.ViewCount > 1 &&
            Engine_VisibilityOracle.TryGetViewEye(1, out camEye1) &&
            Engine_VisibilityOracle.GetViewPlanes(1) is { Length: >= 6 } p1 &&
            (planes1 = p1) is not null;
        uint activeViewCount = hasView1 ? 2u : 1u;
        bool useHiZ = activeViewCount <= 1u && !Engine_VisibilityOracle.IsHiZBypassed;

        Span<Rid> keyRids = stackalloc Rid[6];
        bool sampleDiag = false;
        if (DiagnosticsReadbackEnabled)
        {
            long now = System.Diagnostics.Stopwatch.GetTimestamp();
            if (_lastDiagReadbackTicks == 0 ||
                System.Diagnostics.Stopwatch.GetElapsedTime(_lastDiagReadbackTicks, now).TotalSeconds >= 0.5)
            {
                _lastDiagReadbackTicks = now;
                sampleDiag = true;
            }
        }

        if (!_sharedParamsBuffer.IsValid)
        {
            return;
        }

        int at = 0;
        WriteProjection(_paramsFloats, ref at, in viewProj);
        for (int p = 0; p < 6; p++)
        {
            _paramsFloats[at++] = planes[p].Normal.X;
            _paramsFloats[at++] = planes[p].Normal.Y;
            _paramsFloats[at++] = planes[p].Normal.Z;
            _paramsFloats[at++] = planes[p].D;
        }

        _paramsFloats[at++] = camEye.X;
        _paramsFloats[at++] = camEye.Y;
        _paramsFloats[at++] = camEye.Z;
        _paramsFloats[at++] = Engine_PropStreamer.ReadCullMinPixels();

        _paramsFloats[at++] = hizSize.X;
        _paramsFloats[at++] = hizSize.Y;
        _paramsFloats[at++] = Math.Max(0, mipCount - 1);
        _paramsFloats[at++] = useHiZ ? 1.0f : 0.0f;

        int countsByteOffset = at * 4;
        at += 4; // uvec4 counts (16 bytes) written below via MemoryMarshal

        (_, float folUvPadX, float folUvPadY) = Engine_VisibilityOracle.GetCurrentMotionHiZPadding(0);
        float folUvPad = MathF.Max(folUvPadX, folUvPadY);

        if (hasView1)
        {
            for (int p = 0; p < 6; p++)
            {
                _paramsFloats[at++] = planes1![p].Normal.X;
                _paramsFloats[at++] = planes1[p].Normal.Y;
                _paramsFloats[at++] = planes1[p].Normal.Z;
                _paramsFloats[at++] = planes1[p].D;
            }

            _paramsFloats[at++] = camEye1.X;
            _paramsFloats[at++] = camEye1.Y;
            _paramsFloats[at++] = camEye1.Z;
            _paramsFloats[at++] = folUvPad;
        }
        else
        {
            System.Array.Clear(_paramsFloats, at, 28);
            at += 28;
            _paramsFloats[at - 1] = folUvPad;
        }

        Buffer.BlockCopy(_paramsFloats, 0, _paramsBytes, 0, at * 4);
        MemoryMarshal.Write(_paramsBytes.AsSpan(countsByteOffset, 4), activeViewCount);
        MemoryMarshal.Write(_paramsBytes.AsSpan(countsByteOffset + 4, 4), 0u);
        MemoryMarshal.Write(_paramsBytes.AsSpan(countsByteOffset + 8, 4), 0u);
        MemoryMarshal.Write(_paramsBytes.AsSpan(countsByteOffset + 12, 4), 0u);
        rd.BufferUpdate(_sharedParamsBuffer, 0u, CullParamsBytes, _paramsBytes);

        _dispatchQueue.Clear();
        bool anyMultiSurface = false;

        for (int b = 0; b < snapshot.Length; b++)
        {
            BatchEntry entry = snapshot[b];
            if (!ShouldDispatchBatch(entry.Detached, entry.BuffersResolved, entry.MultiMeshRid.IsValid))
            {
                continue;
            }

            if (!entry.CommandBuffer.IsValid || !entry.DestBuffer.IsValid)
            {
                continue;
            }

            if (entry.PendingSourceBytes is { } pending)
            {
                Rid srcBuf = rd.StorageBufferCreate((uint)pending.Length, pending);
                if (!Engine_RdHealth.CheckRdValid(srcBuf, "Engine_GpuIndirectFoliage.SourceBuffer"))
                {
                    entry.PendingSourceBytes = null;
                    entry.Detached = true;
                    continue;
                }

                lock (Sync)
                {
                    if (entry.Detached)
                    {
                        Engine_RdRetire.RetireBuffer(srcBuf);
                        entry.PendingSourceBytes = null;
                        continue;
                    }

                    entry.SourceBuffer = srcBuf;
                    entry.PendingSourceBytes = null;
                }
            }

            Rid srcBuffer;
            Rid destBuffer;
            Rid cmdBuffer;
            lock (Sync)
            {
                if (entry.Detached || !entry.SourceBuffer.IsValid ||
                    !entry.DestBuffer.IsValid || !entry.CommandBuffer.IsValid)
                {
                    continue;
                }
                srcBuffer = entry.SourceBuffer;
                destBuffer = entry.DestBuffer;
                cmdBuffer = entry.CommandBuffer;
            }

            keyRids[0] = srcBuffer;
            keyRids[1] = destBuffer;
            keyRids[2] = cmdBuffer;
            keyRids[3] = _nearestSampler;
            keyRids[4] = hizTex;
            keyRids[5] = _sharedParamsBuffer;
            Rid set = entry.UniformSet.For(rd, keyRids);
            if (!set.IsValid)
            {
                var uniforms = new Array<RDUniform>();
                var uSrc = new RDUniform { UniformType = RenderingDevice.UniformType.StorageBuffer, Binding = 0 };
                uSrc.AddId(srcBuffer);
                uniforms.Add(uSrc);

                var uDst = new RDUniform { UniformType = RenderingDevice.UniformType.StorageBuffer, Binding = 1 };
                uDst.AddId(destBuffer);
                uniforms.Add(uDst);

                var uCmd = new RDUniform { UniformType = RenderingDevice.UniformType.StorageBuffer, Binding = 2 };
                uCmd.AddId(cmdBuffer);
                uniforms.Add(uCmd);

                var uHiz = new RDUniform { UniformType = RenderingDevice.UniformType.SamplerWithTexture, Binding = 3 };
                uHiz.AddId(_nearestSampler);
                uHiz.AddId(hizTex);
                uniforms.Add(uHiz);

                var uParams = new RDUniform { UniformType = RenderingDevice.UniformType.UniformBuffer, Binding = 4 };
                uParams.AddId(_sharedParamsBuffer);
                uniforms.Add(uParams);

                set = entry.UniformSet.Hold(UniformSetCacheRD.GetCache(_shader, 0, uniforms));
                GC.KeepAlive(uniforms);
            }

            if (!set.IsValid || entry.Detached)
            {
                continue;
            }

            _dispatchQueue.Add((entry, set, cmdBuffer));
            if (entry.SurfaceCount > 1)
            {
                anyMultiSurface = true;
            }
        }

        if (_dispatchQueue.Count == 0)
        {
            return;
        }

        // Single batched ComputeList across all foliage batches:
        // Phase A clears every cmd buffer -> 1 barrier -> Phase B culls/compacts every batch
        // -> optional 1 barrier -> Phase C copies multi-surface counts (max 2 barriers total).
        long cl = rd.ComputeListBegin();
        rd.ComputeListBindComputePipeline(cl, _pipeline);

        for (int i = 0; i < _dispatchQueue.Count; i++)
        {
            (BatchEntry entry, Rid set, _) = _dispatchQueue[i];
            PackBatchPushConstants(2u, (uint)entry.InstanceCount, (uint)entry.SurfaceCount, entry.MaxDrawDist, _pushScratch);
            rd.ComputeListBindUniformSet(cl, set, 0);
            rd.ComputeListSetPushConstant(cl, _pushScratch, PushBytesSize);
            rd.ComputeListDispatch(cl, 1, 1, 1);
        }

        rd.ComputeListAddBarrier(cl);

        for (int i = 0; i < _dispatchQueue.Count; i++)
        {
            (BatchEntry entry, Rid set, _) = _dispatchQueue[i];
            PackBatchPushConstants(0u, (uint)entry.InstanceCount, (uint)entry.SurfaceCount, entry.MaxDrawDist, _pushScratch);
            rd.ComputeListBindUniformSet(cl, set, 0);
            rd.ComputeListSetPushConstant(cl, _pushScratch, PushBytesSize);
            rd.ComputeListDispatch(cl, (uint)((entry.InstanceCount + 63) / 64), 1, 1);
        }

        if (anyMultiSurface)
        {
            rd.ComputeListAddBarrier(cl);
            for (int i = 0; i < _dispatchQueue.Count; i++)
            {
                (BatchEntry entry, Rid set, _) = _dispatchQueue[i];
                if (entry.SurfaceCount <= 1 || entry.Detached)
                {
                    continue;
                }

                PackBatchPushConstants(1u, (uint)entry.InstanceCount, (uint)entry.SurfaceCount, entry.MaxDrawDist, _pushScratch);
                rd.ComputeListBindUniformSet(cl, set, 0);
                rd.ComputeListSetPushConstant(cl, _pushScratch, PushBytesSize);
                rd.ComputeListDispatch(cl, 1, 1, 1);
            }
        }

        rd.ComputeListEnd();

        if (sampleDiag)
        {
            for (int i = 0; i < _dispatchQueue.Count; i++)
            {
                (BatchEntry diagEntry, _, Rid cmdBuffer) = _dispatchQueue[i];
                if (diagEntry.Detached)
                {
                    continue;
                }

                rd.BufferGetDataAsync(cmdBuffer, Callable.From<byte[]>(data =>
                {
                    if (diagEntry.Detached || data is null || data.Length < 8)
                    {
                        return;
                    }

                    uint drawn = BitConverter.ToUInt32(data, 4);
                    diagEntry.LastDrawnInstances = (int)Math.Min(drawn, (uint)diagEntry.InstanceCount);
                }), 0u, 8u);
            }
        }

        _dispatchQueue.Clear();
    }

    /// <summary>Snapshot of active indirect foliage batches and their last sampled drawn counts (for Dev Menu).</summary>
    public static List<BatchDiagnostic> GetBatchDiagnostics()
    {
        lock (Sync)
        {
            var result = new List<BatchDiagnostic>(Batches.Count);
            for (int i = 0; i < Batches.Count; i++)
            {
                BatchEntry b = Batches[i];
                if (!b.Detached)
                {
                    result.Add(new BatchDiagnostic(b.Label, b.InstanceCount, b.LastDrawnInstances));
                }
            }

            return result;
        }
    }

    private static void WriteProjection(float[] dst, ref int at, in Projection p)
    {
        dst[at++] = p.X.X; dst[at++] = p.X.Y; dst[at++] = p.X.Z; dst[at++] = p.X.W;
        dst[at++] = p.Y.X; dst[at++] = p.Y.Y; dst[at++] = p.Y.Z; dst[at++] = p.Y.W;
        dst[at++] = p.Z.X; dst[at++] = p.Z.Y; dst[at++] = p.Z.Z; dst[at++] = p.Z.W;
        dst[at++] = p.W.X; dst[at++] = p.W.Y; dst[at++] = p.W.Z; dst[at++] = p.W.W;
    }

    public static void Clear() => DetachAllOnMainThread();
}
