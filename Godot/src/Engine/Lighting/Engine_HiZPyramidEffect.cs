using System;
using System.Runtime.InteropServices;
using Godot;
using Godot.Collections;
using Refii.Core;

namespace Refii.Lighting;

/// <summary>
/// Builds a conservative Reversed-Z Hi-Z depth mip pyramid (<c>R32F</c>) on Forward+ / Mobile and
/// dispatches batched world-space AABB queries (<see cref="Engine_VisibilityOracle"/>) with a
/// 3-frame lock-free <see cref="RenderingDevice.BufferGetDataAsync"/> readback ring.
/// </summary>
[Tool]
[GlobalClass]
public partial class Engine_HiZPyramidEffect : CompositorEffect
{
    public const string DownsampleShaderPath = "res://src/Engine/Lighting/fable_hiz_downsample.glsl";
    public const string QueryShaderPath = "res://src/Engine/Lighting/fable_hiz_query.glsl";

    private const int ReadbackRingCount = 3;
    private const int ReadbackBytes = Engine_VisibilityOracle.TotalReadbackWordCount * sizeof(uint); // 2048 bytes
    private const int AuditReadbackBytes = Engine_VisibilityOracle.AuditBitWordCount * sizeof(uint); // 128 bytes
    private const int QueryParamsFloats = 16 + 4 + 16 + 16 + 12; // mat4 + hiz_info + near_c[4] + ray_d[4] + sun/shadow/motion[3] = 64 floats
    private const int QueryParamsBytes = QueryParamsFloats * sizeof(float); // 256 bytes
    private const int DownsamplePushBytes = 32;       // ivec2 + ivec2 + 4 uints = 32 bytes

    /// <summary>
    /// Callback invoked on the render thread after the Hi-Z pyramid is built for view 0, allowing
    /// GPU-driven subsystems (e.g. Phase R4 indirect foliage) to consume the latest depth pyramid.
    /// </summary>
    public static Action<RenderingDevice, Rid, Vector2I, int, Projection>? OnHiZPyramidReady;

    private static readonly Rid[] LatestPyramids = new Rid[2];

    /// <summary>Returns the latest built Hi-Z pyramid texture RID for <paramref name="view"/> on the render thread.</summary>
    public static Rid GetLatestPyramidRdRid(int view) =>
        (uint)view < (uint)LatestPyramids.Length ? LatestPyramids[view] : default;

    /// <summary>View index: 0 for primary camera, 1 for split-screen second camera.</summary>
    public int View { get; set; }

    /// <summary>Built for a split camera (GameSplitView); the window camera's chain skips when split.</summary>
    public bool SplitCamera { get; set; }

    private RenderingDevice? _rd;
    private Rid _downsampleShader;
    private Rid _downsamplePipeline;
    private Rid _queryShader;
    private Rid _queryPipeline;
    private Rid _nearestSampler;
    private Rid _queryBoundsBuffer;
    private Rid _queryParamsBuffer;
    private readonly Rid[] _readbackBuffers = new Rid[ReadbackRingCount];

    private Rid _hizTex;
    private Rid[] _mipViews = System.Array.Empty<Rid>();
    private Vector2I _hizSize;
    private int _mipCount;
    private int _ringCursor;
    private bool _ready;
    private volatile bool _released;
    private bool _loggedCallbackError;

    private readonly Engine_VisibilityOracle.GpuQueryBounds[] _stagingBounds =
        new Engine_VisibilityOracle.GpuQueryBounds[Engine_VisibilityOracle.MaxSlots];
    private readonly byte[] _stagingBoundsBytes =
        new byte[Engine_VisibilityOracle.MaxSlots * Marshal.SizeOf<Engine_VisibilityOracle.GpuQueryBounds>()];
    private readonly float[] _queryParamsFloats = new float[QueryParamsFloats];
    private readonly byte[] _queryParamsBytes = new byte[QueryParamsBytes];
    private bool _hasReadbackCallables;
    private Callable _auditReadbackCallable;
    private readonly Callable[] _viewReadbackCallables = new Callable[ReadbackRingCount];
    private Callable _previewReadbackCallable;
    private Vector2I _pendingPreviewSize;
    private readonly byte[] _pushBytes = new byte[DownsamplePushBytes];
    private readonly uint[] _readbackWords = new uint[Engine_VisibilityOracle.TotalReadbackWordCount];
    private readonly ulong[] _ringDispatchFrame = new ulong[ReadbackRingCount];
    private readonly Vector3[] _ringDispatchEye = new Vector3[ReadbackRingCount];
    private readonly Vector3[] _ringDispatchForward = new Vector3[ReadbackRingCount];
    private readonly bool[] _ringHasPose = new bool[ReadbackRingCount];

    private readonly Engine_UniformSetKey[] _downsampleSets = new Engine_UniformSetKey[10];
    private readonly Engine_UniformSetKey[] _querySets =
    {
        new(5),
        new(5),
        new(5),
    };

    // Frozen pyramid & viewProj state when Engine_VisibilityOracle.FreezeCamera is active
    private bool _hasValidPyramid;
    private Projection _lastValidViewProj;
    private bool _hasFrozenPyramid;
    private Projection _frozenViewProj;

    // Lazily allocated gated Deep-Audit query resources (0 allocations unless DeepAuditEnabled == true)
    private Rid _auditBoundsBuffer;
    private Rid _auditParamsBuffer;
    private Rid[]? _auditReadbackBuffers;
    private Engine_UniformSetKey[]? _auditQuerySets;
    private Engine_VisibilityOracle.GpuQueryBounds[]? _auditStagingBounds;
    private byte[]? _auditStagingBoundsBytes;
    private int _auditRingCursor;
    private uint _seenBoundsGen;
    private uint _seenBoundsClearGen;
    private int _lastQueryHighWater;

    // Lazily captured 2 Hz Hi-Z preview image for the Dev Menu Culling tab PiP
    private static readonly object PreviewSync = new();
    private static Image? _latestPreviewImage;
    private static long _lastPreviewReadbackTicks;
    private static bool _previewReadPending;

    public Engine_HiZPyramidEffect()
    {
        EffectCallbackType = Engine_Platform.IsMobileRenderer
            ? EffectCallbackTypeEnum.PreTransparent
            : EffectCallbackTypeEnum.PreOpaque;
        AccessResolvedDepth = true;
        for (int i = 0; i < _downsampleSets.Length; i++)
        {
            _downsampleSets[i] = new Engine_UniformSetKey(3);
        }

        RenderingServer.CallOnRenderThread(Callable.From(Initialise));
    }

    /// <summary>Computes power-of-two Hi-Z top mip size <= fullSize / 2, clamped to 512 x 256.</summary>
    public static (Vector2I Size, int MipCount) ResolvePyramidDimensions(Vector2I fullSize)
    {
        int w = LargestPow2AtMost(Math.Clamp(fullSize.X / 2, 1, 512));
        int h = LargestPow2AtMost(Math.Clamp(fullSize.Y / 2, 1, 256));
        int mips = 1;
        int mw = w;
        int mh = h;
        while (mw > 1 || mh > 1)
        {
            mw = Math.Max(1, mw >> 1);
            mh = Math.Max(1, mh >> 1);
            mips++;
        }

        return (new Vector2I(w, h), mips);
    }

    private static int LargestPow2AtMost(int v)
    {
        int p = 1;
        while ((p << 1) <= v)
        {
            p <<= 1;
        }

        return p;
    }

    private void Initialise()
    {
        if (_released || Engine_RdHealth.IsDeviceLost)
        {
            return;
        }

        _rd = RenderingServer.GetRenderingDevice();
        if (_rd is null)
        {
            return;
        }

        if (!TryBuildShader(DownsampleShaderPath, out _downsampleShader, out _downsamplePipeline) ||
            !TryBuildShader(QueryShaderPath, out _queryShader, out _queryPipeline))
        {
            return;
        }

        _nearestSampler = _rd.Sampler(new RDSamplerState
        {
            MinFilter = RenderingDevice.SamplerFilter.Nearest,
            MagFilter = RenderingDevice.SamplerFilter.Nearest,
            MipFilter = RenderingDevice.SamplerFilter.Nearest,
            RepeatU = RenderingDevice.SamplerRepeatMode.ClampToEdge,
            RepeatV = RenderingDevice.SamplerRepeatMode.ClampToEdge,
        });

        _queryBoundsBuffer = _rd.StorageBufferCreate((uint)_stagingBoundsBytes.Length);
        _queryParamsBuffer = _rd.UniformBufferCreate(QueryParamsBytes, _queryParamsBytes);
        for (int i = 0; i < ReadbackRingCount; i++)
        {
            _readbackBuffers[i] = _rd.StorageBufferCreate(ReadbackBytes);
        }

        bool ringOk = true;
        for (int i = 0; i < ReadbackRingCount; i++)
        {
            ringOk &= _readbackBuffers[i].IsValid;
        }

        _ready = _downsamplePipeline.IsValid &&
                 _queryPipeline.IsValid &&
                 _nearestSampler.IsValid &&
                 _queryBoundsBuffer.IsValid &&
                 _queryParamsBuffer.IsValid &&
                 ringOk;
    }

    private bool TryBuildShader(string path, out Rid shader, out Rid pipeline)
    {
        shader = default;
        pipeline = default;
        if (_rd is null)
        {
            return false;
        }

        RDShaderSpirV? spirv = null;
        if (ResourceLoader.Exists(path) && GD.Load<RDShaderFile>(path) is { } imported)
        {
            spirv = imported.GetSpirV();
        }

        if (spirv is null || spirv.CompileErrorCompute.Length != 0)
        {
            string raw = FileAccess.GetFileAsString(path);
            if (string.IsNullOrEmpty(raw))
            {
                GD.PrintErr($"[hiz] could not read compute shader '{path}'");
                return false;
            }

            int newline = raw.IndexOf('\n');
            if (raw.StartsWith("#[compute]", StringComparison.Ordinal) && newline >= 0)
            {
                raw = raw[(newline + 1)..];
            }

            spirv = _rd.ShaderCompileSpirVFromSource(new RDShaderSource
            {
                Language = RenderingDevice.ShaderLanguage.Glsl,
                SourceCompute = raw,
            });
        }

        if (spirv.CompileErrorCompute.Length != 0)
        {
            GD.PrintErr($"[hiz] {path} failed to compile: {spirv.CompileErrorCompute}");
            return false;
        }

        shader = _rd.Shader(spirv);
        if (!shader.IsValid)
        {
            return false;
        }

        pipeline = _rd.ComputePipeline(shader);
        return pipeline.IsValid;
    }

    private bool EnsurePyramidTargets(Vector2I fullSize)
    {
        if (_rd is null || Engine_RdHealth.IsDeviceLost)
        {
            return false;
        }

        (Vector2I targetSize, int mipCount) = ResolvePyramidDimensions(fullSize);
        if (_hizTex.IsValid && targetSize == _hizSize && _mipCount == mipCount)
        {
            return true;
        }

        RetirePyramidTargets();
        _hizTex = _rd.Texture(new RDTextureFormat
        {
            Width = (uint)targetSize.X,
            Height = (uint)targetSize.Y,
            Mipmaps = (uint)mipCount,
            Format = RenderingDevice.DataFormat.R32Sfloat,
            TextureType = RenderingDevice.TextureType.Type2D,
            UsageBits = RenderingDevice.TextureUsageBits.SamplingBit |
                        RenderingDevice.TextureUsageBits.StorageBit |
                        RenderingDevice.TextureUsageBits.CanCopyFromBit,
        }, new RDTextureView());

        if (!Engine_RdHealth.CheckRdValid(_hizTex, "Engine_HiZPyramidEffect.HiZTex"))
        {
            _hizTex = default;
            _hizSize = default;
            _mipCount = 0;
            return false;
        }

        _mipViews = new Rid[mipCount];
        for (int m = 0; m < mipCount; m++)
        {
            _mipViews[m] = _rd.TextureCreateSharedFromSlice(
                new RDTextureView(),
                _hizTex,
                0u,
                (uint)m,
                1u,
                RenderingDevice.TextureSliceType.Slice2D);
            if (!_mipViews[m].IsValid)
            {
                RetirePyramidTargets();
                return false;
            }
        }

        _hizSize = targetSize;
        _mipCount = mipCount;
        return true;
    }

    private void RetirePyramidTargets()
    {
        if ((uint)View < (uint)LatestPyramids.Length && LatestPyramids[View] == _hizTex)
        {
            LatestPyramids[View] = default;
        }
        for (int i = 0; i < _mipViews.Length; i++)
        {
            if (_mipViews[i].IsValid)
            {
                Engine_RdRetire.Retire(_mipViews[i]);
            }
        }

        _mipViews = System.Array.Empty<Rid>();
        if (_hizTex.IsValid)
        {
            Engine_RdRetire.Retire(_hizTex);
            _hizTex = default;
        }

        _hizSize = default;
        _mipCount = 0;
        _hasValidPyramid = false;
        _hasFrozenPyramid = false;
    }

    public static Image? GetLatestPreviewImage()
    {
        lock (PreviewSync)
        {
            return _latestPreviewImage;
        }
    }

    public override void _RenderCallback(int effectCallbackType, RenderData renderData)
    {
        if (_rd is not null)
        {
            Engine_RdRetire.Pump(_rd);
        }

        if (_released || Engine_RdHealth.IsDeviceLost || !_ready || _rd is null ||
            !Engine_VisibilityOracle.Enabled ||
            !Engine_Views.MayClaimViewSlot(SplitCamera, Engine_Views.SplitDrawn))
        {
            return;
        }

        if (Engine_VisibilityOracle.ActiveCount == 0 &&
            Refii.Level.Engine_GpuIndirectFoliage.ActiveBatchCount == 0 &&
            (!Engine_VisibilityOracle.DeepAuditEnabled || Engine_VisibilityOracle.AuditQueryCount == 0) &&
            !Engine_VisibilityOracle.HiZPreviewEnabled)
        {
            return;
        }

        try
        {
            RenderCallbackCore(renderData);
        }
        catch (Exception ex)
        {
            if (!_loggedCallbackError)
            {
                _loggedCallbackError = true;
                GD.PrintErr($"[hiz] render callback error (suppressed further logs): {ex}");
            }
        }
    }

    private void RenderCallbackCore(RenderData renderData)
    {
        if (_rd is null)
        {
            return;
        }

        using RenderSceneBuffers? sceneBuffers = renderData.GetRenderSceneBuffers();
        if (sceneBuffers is not RenderSceneBuffersRD buffers ||
            renderData.GetRenderSceneData() is not RenderSceneDataRD scene)
        {
            return;
        }

        Vector2I fullSize = buffers.GetInternalSize();
        if (fullSize.X <= 0 || fullSize.Y <= 0)
        {
            return;
        }

        Rid depth = buffers.GetDepthLayer(0, false);
        if (!depth.IsValid || !EnsurePyramidTargets(fullSize))
        {
            return;
        }

        bool freezeActive = View == 0 && Engine_VisibilityOracle.FreezeCamera;
        if (!freezeActive)
        {
            _hasFrozenPyramid = false;
        }
        else if (!_hasFrozenPyramid && _hasValidPyramid)
        {
            _frozenViewProj = _lastValidViewProj;
            _hasFrozenPyramid = true;
        }

        // 1. Build Reversed-Z conservative min-depth mip pyramid in one batched ComputeList (unless frozen at View 0).
        if (!(freezeActive && _hasFrozenPyramid))
        {
            Vector2I srcSize = fullSize;
            Span<Rid> dsKeyRids = stackalloc Rid[3];
            Span<Rid> dsSets = stackalloc Rid[12];
            int mipCount = Math.Min(_mipCount, dsSets.Length);
            for (int m = 0; m < mipCount; m++)
            {
                Vector2I dstSize = new(Math.Max(1, _hizSize.X >> m), Math.Max(1, _hizSize.Y >> m));
                Rid srcTex = m == 0 ? depth : _mipViews[m - 1];
                Rid dstImg = _mipViews[m];

                int dsIdx = Math.Min(m, _downsampleSets.Length - 1);
                dsKeyRids[0] = _nearestSampler;
                dsKeyRids[1] = srcTex;
                dsKeyRids[2] = dstImg;
                Rid dsSet = _downsampleSets[dsIdx].For(_rd, dsKeyRids);
                if (!dsSet.IsValid)
                {
                    var uniforms = new Array<RDUniform>();
                    var uSrc = new RDUniform { UniformType = RenderingDevice.UniformType.SamplerWithTexture, Binding = 0 };
                    uSrc.AddId(_nearestSampler);
                    uSrc.AddId(srcTex);
                    uniforms.Add(uSrc);

                    var uDst = new RDUniform { UniformType = RenderingDevice.UniformType.Image, Binding = 1 };
                    uDst.AddId(dstImg);
                    uniforms.Add(uDst);

                    dsSet = _downsampleSets[dsIdx].Hold(UniformSetCacheRD.GetCache(_downsampleShader, 0, uniforms));
                    GC.KeepAlive(uniforms);
                }

                if (!Engine_RdHealth.CheckRdValid(dsSet, "Engine_HiZPyramidEffect.DownsampleSet"))
                {
                    return;
                }

                dsSets[m] = dsSet;
            }

            long cl = _rd.ComputeListBegin();
            _rd.ComputeListBindComputePipeline(cl, _downsamplePipeline);
            for (int m = 0; m < mipCount; m++)
            {
                if (m > 0)
                {
                    _rd.ComputeListAddBarrier(cl);
                }

                Vector2I dstSize = new(Math.Max(1, _hizSize.X >> m), Math.Max(1, _hizSize.Y >> m));
                BitConverter.TryWriteBytes(_pushBytes.AsSpan(0, 4), srcSize.X);
                BitConverter.TryWriteBytes(_pushBytes.AsSpan(4, 4), srcSize.Y);
                BitConverter.TryWriteBytes(_pushBytes.AsSpan(8, 4), dstSize.X);
                BitConverter.TryWriteBytes(_pushBytes.AsSpan(12, 4), dstSize.Y);
                BitConverter.TryWriteBytes(_pushBytes.AsSpan(16, 4), m == 0 ? 1u : 0u);

                _rd.ComputeListBindUniformSet(cl, dsSets[m], 0);
                _rd.ComputeListSetPushConstant(cl, _pushBytes, DownsamplePushBytes);
                _rd.ComputeListDispatch(cl, (uint)((dstSize.X + 7) / 8), (uint)((dstSize.Y + 7) / 8), 1);

                srcSize = dstSize;
            }
            _rd.ComputeListEnd();
        }

        // Build world -> clip Projection matrix (or reuse frozen matrix when FreezeCamera is active on View 0).
        Projection viewProj;
        if (freezeActive && _hasFrozenPyramid)
        {
            viewProj = _frozenViewProj;
        }
        else
        {
            Projection proj = Engine_ScreenSpaceAoEffect.EnsureReversedZeroToOne(scene.GetCamProjection());
            viewProj = proj * new Projection(scene.GetCamTransform().AffineInverse());
            if (View == 0)
            {
                _lastValidViewProj = viewProj;
                _hasValidPyramid = true;
            }
            if (freezeActive)
            {
                _frozenViewProj = viewProj;
                _hasFrozenPyramid = true;
            }
        }

        // Notify R4 GPU indirect foliage subscriber for primary view and publish latest Hi-Z texture RID.
        if ((uint)View < (uint)LatestPyramids.Length)
        {
            LatestPyramids[View] = _hizTex;
        }
        if (View == 0)
        {
            OnHiZPyramidReady?.Invoke(_rd, _hizTex, _hizSize, _mipCount, viewProj);

            if (Engine_VisibilityOracle.HiZPreviewEnabled && !_previewReadPending)
            {
                long now = System.Diagnostics.Stopwatch.GetTimestamp();
                if (_lastPreviewReadbackTicks == 0 ||
                    System.Diagnostics.Stopwatch.GetElapsedTime(_lastPreviewReadbackTicks, now).TotalSeconds >= 0.5)
                {
                    EnsureReadbackCallables();
                    _lastPreviewReadbackTicks = now;
                    _previewReadPending = true;
                    _pendingPreviewSize = _hizSize;
                    _rd.TextureGetDataAsync(_hizTex, 0u, _previewReadbackCallable);
                }
            }
        }

        // 2. Dispatch batched AABB queries into ring readback SSBO and request async readback (skip while frozen since PublishGpuReadback ignores it).
        if (!freezeActive)
        {
            int queryCount = Engine_VisibilityOracle.CopyQueryBufferDelta(
                _stagingBounds,
                ref _seenBoundsGen,
                ref _seenBoundsClearGen,
                ref _lastQueryHighWater,
                out int dirtyMin,
                out int dirtyMax);
            if (queryCount > 0)
            {
                DispatchQueryBatch(
                    queryCount,
                    dirtyMin,
                    dirtyMax,
                    _stagingBounds,
                    _stagingBoundsBytes,
                    _queryBoundsBuffer,
                    _queryParamsBuffer,
                    _readbackBuffers,
                    _querySets,
                    ReadbackBytes,
                    ref _ringCursor,
                    in viewProj,
                    isAudit: false);
            }
        }

        // 3. Opt-in Deep Audit slice for Dev Menu Behind-Wall Leak Detector (0 cost when OFF).
        if (View == 0 && Engine_VisibilityOracle.DeepAuditEnabled && Engine_VisibilityOracle.AuditQueryCount > 0)
        {
            DispatchAuditQueries(in viewProj);
        }
    }

    private void DispatchQueryBatch(
        int queryCount,
        int dirtyMin,
        int dirtyMax,
        Engine_VisibilityOracle.GpuQueryBounds[] boundsArray,
        byte[] stagingBytes,
        Rid boundsBuffer,
        Rid paramsBuffer,
        Rid[] readbackRing,
        Engine_UniformSetKey[] setKeys,
        uint readbackByteCount,
        ref int ringCursor,
        in Projection viewProj,
        bool isAudit)
    {
        if (_rd is null)
        {
            return;
        }

        if (dirtyMax >= dirtyMin)
        {
            int stride = Marshal.SizeOf<Engine_VisibilityOracle.GpuQueryBounds>();
            int clampedMin = Math.Max(0, dirtyMin);
            int clampedMax = Math.Min(boundsArray.Length - 1, dirtyMax);
            if (clampedMax >= clampedMin)
            {
                int dirtyCount = clampedMax - clampedMin + 1;
                int offset = clampedMin * stride;
                int dirtyBytes = dirtyCount * stride;
                MemoryMarshal.AsBytes(boundsArray.AsSpan(clampedMin, dirtyCount)).CopyTo(stagingBytes.AsSpan(offset, dirtyBytes));
                _rd.BufferUpdate(boundsBuffer, (uint)offset, (uint)dirtyBytes, stagingBytes.AsSpan(offset, dirtyBytes));
            }
        }

        int pAt = 0;
        WriteProjection(_queryParamsFloats, ref pAt, in viewProj);
        _queryParamsFloats[pAt++] = _hizSize.X;
        _queryParamsFloats[pAt++] = _hizSize.Y;
        _queryParamsFloats[pAt++] = Math.Max(0, _mipCount - 1);
        _queryParamsFloats[pAt++] = queryCount;
        Span<Vector3> nearCorners = stackalloc Vector3[4];
        Span<Vector3> rayDirs = stackalloc Vector3[4];
        ComputeFrustumCornersAndRays(in viewProj, nearCorners, rayDirs);
        for (int k = 0; k < 4; k++)
        {
            _queryParamsFloats[pAt++] = nearCorners[k].X;
            _queryParamsFloats[pAt++] = nearCorners[k].Y;
            _queryParamsFloats[pAt++] = nearCorners[k].Z;
            _queryParamsFloats[pAt++] = 0f;
        }
        for (int k = 0; k < 4; k++)
        {
            _queryParamsFloats[pAt++] = rayDirs[k].X;
            _queryParamsFloats[pAt++] = rayDirs[k].Y;
            _queryParamsFloats[pAt++] = rayDirs[k].Z;
            _queryParamsFloats[pAt++] = 0f;
        }

        int slotIdx = ringCursor;
        ringCursor = (ringCursor + 1) % ReadbackRingCount;

        if (isAudit)
        {
            System.Array.Clear(_queryParamsFloats, pAt, 12);
        }
        else
        {
            float activeSunDist = Engine_LightingFrame.CurrentInterior ? 0f : Engine_LevelLighting.ActiveSunShadowDistance;
            Vector3 lightTravel = Engine_LevelLighting.ActiveDirectionalLightTravelWorld;
            float reachScale = Engine_ShadowReach.ReadShadowReachScale();
            bool hasPose = Engine_VisibilityOracle.TryGetViewPose(View, out Vector3 eye, out Vector3 fwd, out float frustumMinY);
            (float worldPad, float uvPadX, float uvPadY) = Engine_VisibilityOracle.GetCurrentMotionHiZPadding(View);

            _queryParamsFloats[pAt++] = lightTravel.X;
            _queryParamsFloats[pAt++] = lightTravel.Y;
            _queryParamsFloats[pAt++] = lightTravel.Z;
            _queryParamsFloats[pAt++] = activeSunDist;

            _queryParamsFloats[pAt++] = reachScale;
            _queryParamsFloats[pAt++] = frustumMinY;
            _queryParamsFloats[pAt++] = Engine_VisibilityOracle.ShadowBitWordOffset;
            _queryParamsFloats[pAt++] = 0f;

            _queryParamsFloats[pAt++] = worldPad;
            _queryParamsFloats[pAt++] = uvPadX;
            _queryParamsFloats[pAt++] = uvPadY;
            _queryParamsFloats[pAt++] = 0f;

            _ringDispatchFrame[slotIdx] = Engine_VisibilityOracle.CurrentFrame;
            _ringDispatchEye[slotIdx] = eye;
            _ringDispatchForward[slotIdx] = fwd;
            _ringHasPose[slotIdx] = hasPose;
        }

        Buffer.BlockCopy(_queryParamsFloats, 0, _queryParamsBytes, 0, QueryParamsBytes);
        _rd.BufferUpdate(paramsBuffer, 0u, QueryParamsBytes, _queryParamsBytes);

        Rid readbackRid = readbackRing[slotIdx];
        _rd.BufferClear(readbackRid, 0u, readbackByteCount);

        Rid querySet = setKeys[slotIdx].For(_rd, stackalloc Rid[] { boundsBuffer, readbackRid, _nearestSampler, _hizTex, paramsBuffer });
        if (!querySet.IsValid)
        {
            var uniforms = new Array<RDUniform>();
            var uBounds = new RDUniform { UniformType = RenderingDevice.UniformType.StorageBuffer, Binding = 0 };
            uBounds.AddId(boundsBuffer);
            uniforms.Add(uBounds);

            var uBits = new RDUniform { UniformType = RenderingDevice.UniformType.StorageBuffer, Binding = 1 };
            uBits.AddId(readbackRid);
            uniforms.Add(uBits);

            var uHiz = new RDUniform { UniformType = RenderingDevice.UniformType.SamplerWithTexture, Binding = 2 };
            uHiz.AddId(_nearestSampler);
            uHiz.AddId(_hizTex);
            uniforms.Add(uHiz);

            var uParams = new RDUniform { UniformType = RenderingDevice.UniformType.UniformBuffer, Binding = 3 };
            uParams.AddId(paramsBuffer);
            uniforms.Add(uParams);

            querySet = setKeys[slotIdx].Hold(UniformSetCacheRD.GetCache(_queryShader, 0, uniforms));
            GC.KeepAlive(uniforms);
        }

        if (!Engine_RdHealth.CheckRdValid(querySet, isAudit ? "Engine_HiZPyramidEffect.AuditQuerySet" : "Engine_HiZPyramidEffect.QuerySet"))
        {
            return;
        }

        long qcl = _rd.ComputeListBegin();
        _rd.ComputeListBindComputePipeline(qcl, _queryPipeline);
        _rd.ComputeListBindUniformSet(qcl, querySet, 0);
        _rd.ComputeListDispatch(qcl, (uint)((queryCount + 63) / 64), 1, 1);
        _rd.ComputeListEnd();

        EnsureReadbackCallables();
        if (isAudit)
        {
            _rd.BufferGetDataAsync(readbackRid, _auditReadbackCallable);
        }
        else
        {
            _rd.BufferGetDataAsync(readbackRid, _viewReadbackCallables[slotIdx]);
        }
    }

    private void DispatchAuditQueries(in Projection viewProj)
    {
        if (_rd is null)
        {
            return;
        }

        if (_auditStagingBounds is null || _auditStagingBoundsBytes is null || !_auditBoundsBuffer.IsValid)
        {
            int stride = Marshal.SizeOf<Engine_VisibilityOracle.GpuQueryBounds>();
            _auditStagingBounds = new Engine_VisibilityOracle.GpuQueryBounds[Engine_VisibilityOracle.MaxAuditSlots];
            _auditStagingBoundsBytes = new byte[Engine_VisibilityOracle.MaxAuditSlots * stride];
            _auditBoundsBuffer = _rd.StorageBufferCreate((uint)_auditStagingBoundsBytes.Length);
            _auditParamsBuffer = _rd.UniformBufferCreate(QueryParamsBytes, _queryParamsBytes);
            _auditReadbackBuffers = new Rid[ReadbackRingCount];
            _auditQuerySets = new Engine_UniformSetKey[ReadbackRingCount];
            for (int i = 0; i < ReadbackRingCount; i++)
            {
                _auditReadbackBuffers[i] = _rd.StorageBufferCreate(AuditReadbackBytes);
                _auditQuerySets[i] = new Engine_UniformSetKey(5);
            }
        }

        if (!_auditBoundsBuffer.IsValid || !_auditParamsBuffer.IsValid || _auditReadbackBuffers is null || _auditQuerySets is null)
        {
            return;
        }

        int auditCount = Engine_VisibilityOracle.CopyAuditQueryBuffer(_auditStagingBounds);
        if (auditCount <= 0)
        {
            return;
        }

        DispatchQueryBatch(
            auditCount,
            0,
            auditCount - 1,
            _auditStagingBounds,
            _auditStagingBoundsBytes,
            _auditBoundsBuffer,
            _auditParamsBuffer,
            _auditReadbackBuffers,
            _auditQuerySets,
            AuditReadbackBytes,
            ref _auditRingCursor,
            in viewProj,
            isAudit: true);
    }

    private void OnAuditAsyncReadback(byte[] data)
    {
        if (_released || data is null || data.Length == 0)
        {
            return;
        }

        Engine_VisibilityOracle.SubmitAuditReadback(data);
    }

    private void OnPreviewTextureReadback(Vector2I size, byte[] raw)
    {
        _previewReadPending = false;
        if (_released || !Engine_VisibilityOracle.HiZPreviewEnabled || raw is null || size.X <= 0 || size.Y <= 0)
        {
            return;
        }

        int pixelCount = size.X * size.Y;
        if (raw.Length < pixelCount * sizeof(float))
        {
            return;
        }

        var rgb = new byte[pixelCount * 3];
        ReadOnlySpan<float> depths = MemoryMarshal.Cast<byte, float>(raw.AsSpan(0, pixelCount * sizeof(float)));
        for (int i = 0; i < pixelCount; i++)
        {
            // Log-boost Reversed-Z [0=far..1=near] so mid-range walls/streets read clearly in PiP.
            float d = Math.Clamp(depths[i], 0f, 1f);
            float vis = MathF.Pow(d, 0.25f);
            byte c = (byte)Math.Clamp((int)(vis * 255f), 0, 255);
            int p = i * 3;
            rgb[p] = c;
            rgb[p + 1] = (byte)(c * 4 / 5);
            rgb[p + 2] = (byte)Math.Min(255, c / 2 + 24);
        }

        var img = Image.CreateFromData(size.X, size.Y, false, Image.Format.Rgb8, rgb);
        if (img is null || img.IsEmpty())
        {
            return;
        }
        lock (PreviewSync)
        {
            _latestPreviewImage = img;
        }
    }

    private void EnsureReadbackCallables()
    {
        if (_hasReadbackCallables)
        {
            return;
        }

        _auditReadbackCallable = Callable.From<byte[]>(OnAuditAsyncReadback);
        _viewReadbackCallables[0] = Callable.From<byte[]>(OnViewAsyncReadback0);
        _viewReadbackCallables[1] = Callable.From<byte[]>(OnViewAsyncReadback1);
        _viewReadbackCallables[2] = Callable.From<byte[]>(OnViewAsyncReadback2);
        _previewReadbackCallable = Callable.From<byte[]>(OnCachedPreviewTextureReadback);
        _hasReadbackCallables = true;
    }

    private void OnViewAsyncReadback0(byte[] data) => OnAsyncReadback(View, 0, data);

    private void OnViewAsyncReadback1(byte[] data) => OnAsyncReadback(View, 1, data);

    private void OnViewAsyncReadback2(byte[] data) => OnAsyncReadback(View, 2, data);

    private void OnCachedPreviewTextureReadback(byte[] data) => OnPreviewTextureReadback(_pendingPreviewSize, data);

    private void OnAsyncReadback(int viewIdx, int slotIdx, byte[] data)
    {
        if (_released || data is null || data.Length < ReadbackBytes ||
            !Engine_Views.MayClaimViewSlot(SplitCamera, Engine_Views.SplitDrawn))
        {
            return;
        }

        Buffer.BlockCopy(data, 0, _readbackWords, 0, ReadbackBytes);
        Engine_VisibilityOracle.PublishGpuReadback(
            viewIdx,
            _readbackWords.AsSpan(0, Engine_VisibilityOracle.BitWordCount),
            _readbackWords.AsSpan(Engine_VisibilityOracle.ShadowBitWordOffset, Engine_VisibilityOracle.BitWordCount),
            Engine_VisibilityOracle.ViewCount,
            _ringDispatchFrame[slotIdx],
            _ringDispatchEye[slotIdx],
            _ringDispatchForward[slotIdx],
            _ringHasPose[slotIdx]);
    }

    /// <summary>
    /// Computes the 4 world-space reversed-Z near-plane corners and corresponding unit corner rays
    /// from <paramref name="viewProj"/> (<c>(-1,-1), (+1,-1), (+1,+1), (-1,+1)</c>). Pure.
    /// </summary>
    public static void ComputeFrustumCornersAndRays(
        in Projection viewProj,
        Span<Vector3> nearCorners,
        Span<Vector3> rayDirs)
    {
        Projection invVp = viewProj.Inverse();
        for (int k = 0; k < 4; k++)
        {
            float sx = (k == 1 || k == 2) ? 1f : -1f;
            float sy = (k == 2 || k == 3) ? 1f : -1f;
            Vector3 nearPt = UnprojectNdc(in invVp, sx, sy, 1.0f);
            Vector3 midPt = UnprojectNdc(in invVp, sx, sy, 0.01f);
            nearCorners[k] = nearPt;
            Vector3 delta = midPt - nearPt;
            rayDirs[k] = delta.LengthSquared() > 1e-12f ? delta.Normalized() : Vector3.Forward;
        }
    }

    /// <summary>
    /// Exact pure-managed CPU mirror of <c>fable_hiz_query.glsl</c> frustum/near-plane AABB clipping
    /// used for deterministic unit testing of straddling and near-plane occlusion edge cases.
    /// </summary>
    public static bool TryProjectClippedAabb(
        in Projection viewProj,
        Vector3 center,
        Vector3 halfExtents,
        out Vector2 ndcMin,
        out Vector2 ndcMax,
        out float zNearest,
        out bool hitsNearPlane)
    {
        Vector3 he = halfExtents.Max(new Vector3(0.05f, 0.05f, 0.05f));
        Vector3 bmin = center - he;
        Vector3 bmax = center + he;

        Span<Vector4> corners = stackalloc Vector4[8];
        Span<uint> masks = stackalloc uint[8];
        uint allOut = 0x3Fu;
        uint anyOut = 0u;
        for (int i = 0; i < 8; i++)
        {
            float wx = (i & 1) != 0 ? bmax.X : bmin.X;
            float wy = (i & 2) != 0 ? bmax.Y : bmin.Y;
            float wz = (i & 4) != 0 ? bmax.Z : bmin.Z;
            Vector4 clip = TransformClip(in viewProj, wx, wy, wz);
            corners[i] = clip;
            uint m = ClipOutcode(clip);
            masks[i] = m;
            allOut &= m;
            anyOut |= m;
        }

        if (allOut != 0u)
        {
            ndcMin = Vector2.Zero;
            ndcMax = Vector2.Zero;
            zNearest = -1f;
            hitsNearPlane = false;
            return false;
        }

        float minX = 1e9f;
        float maxX = -1e9f;
        float minY = 1e9f;
        float maxY = -1e9f;
        zNearest = -1e9f;
        bool hasPt = false;
        hitsNearPlane = false;

        if (anyOut == 0u)
        {
            for (int i = 0; i < 8; i++)
            {
                AccumClip(corners[i], ref minX, ref maxX, ref minY, ref maxY, ref zNearest, ref hasPt);
            }
        }
        else
        {
            for (int i = 0; i < 8; i++)
            {
                if (masks[i] == 0u)
                {
                    AccumClip(corners[i], ref minX, ref maxX, ref minY, ref maxY, ref zNearest, ref hasPt);
                }
            }

            ReadOnlySpan<int> edges = stackalloc int[24]
            {
                0, 1, 2, 3, 4, 5, 6, 7,
                0, 2, 1, 3, 4, 6, 5, 7,
                0, 4, 1, 5, 2, 6, 3, 7
            };
            for (int e = 0; e < 24; e += 2)
            {
                AccumClippedEdge(corners[edges[e]], corners[edges[e + 1]],
                    ref minX, ref maxX, ref minY, ref maxY, ref zNearest, ref hasPt);
            }

            Span<Vector3> nearC = stackalloc Vector3[4];
            Span<Vector3> rayD = stackalloc Vector3[4];
            ComputeFrustumCornersAndRays(in viewProj, nearC, rayD);

            for (int k = 0; k < 4; k++)
            {
                if (TestNearSegment(nearC[k], nearC[(k + 1) & 3], bmin, bmax))
                {
                    ndcMin = new Vector2(-1f, -1f);
                    ndcMax = new Vector2(1f, 1f);
                    zNearest = 1f;
                    hitsNearPlane = true;
                    return true;
                }
            }

            for (int k = 0; k < 4; k++)
            {
                if (AabbSlabHit(nearC[k], rayD[k], bmin, bmax, out float tEnter, out float tExit) && tExit >= 0f)
                {
                    if (tEnter <= 0f)
                    {
                        ndcMin = new Vector2(-1f, -1f);
                        ndcMax = new Vector2(1f, 1f);
                        zNearest = 1f;
                        hitsNearPlane = true;
                        return true;
                    }

                    Vector3 ep = nearC[k] + rayD[k] * tEnter;
                    Vector4 enterClip = TransformClip(in viewProj, ep.X, ep.Y, ep.Z);
                    if (enterClip.W > 1e-4f && enterClip.Z >= -1e-4f && enterClip.Z <= enterClip.W + 1e-4f)
                    {
                        AccumClip(enterClip, ref minX, ref maxX, ref minY, ref maxY, ref zNearest, ref hasPt);
                    }
                    Vector3 xp = nearC[k] + rayD[k] * tExit;
                    Vector4 exitClip = TransformClip(in viewProj, xp.X, xp.Y, xp.Z);
                    if (exitClip.W > 1e-4f && exitClip.Z >= -1e-4f && exitClip.Z <= exitClip.W + 1e-4f)
                    {
                        AccumClip(exitClip, ref minX, ref maxX, ref minY, ref maxY, ref zNearest, ref hasPt);
                    }
                }
            }
        }

        if (!hasPt || maxX < -1f || minX > 1f || maxY < -1f || minY > 1f || zNearest < 0f)
        {
            ndcMin = Vector2.Zero;
            ndcMax = Vector2.Zero;
            return false;
        }

        ndcMin = new Vector2(Math.Clamp(minX, -1f, 1f), Math.Clamp(minY, -1f, 1f));
        ndcMax = new Vector2(Math.Clamp(maxX, -1f, 1f), Math.Clamp(maxY, -1f, 1f));
        return true;
    }

    private static Vector4 TransformClip(in Projection p, float x, float y, float z) =>
        p.X * x + p.Y * y + p.Z * z + p.W;

    private static Vector3 UnprojectNdc(in Projection invVp, float x, float y, float z)
    {
        Vector4 h = invVp.X * x + invVp.Y * y + invVp.Z * z + invVp.W;
        float invW = MathF.Abs(h.W) > 1e-7f ? 1f / h.W : 1e7f;
        return new Vector3(h.X * invW, h.Y * invW, h.Z * invW);
    }

    private static uint ClipOutcode(Vector4 p)
    {
        uint m = 0u;
        if (p.W + p.X < 0f) m |= 1u;
        if (p.W - p.X < 0f) m |= 2u;
        if (p.W + p.Y < 0f) m |= 4u;
        if (p.W - p.Y < 0f) m |= 8u;
        if (p.Z < 0f)       m |= 16u;
        if (p.W - p.Z < 0f) m |= 32u;
        return m;
    }

    private static void AccumClip(
        Vector4 p,
        ref float minX,
        ref float maxX,
        ref float minY,
        ref float maxY,
        ref float zNearest,
        ref bool hasPt)
    {
        float invW = 1f / MathF.Max(p.W, 1e-4f);
        float nx = p.X * invW;
        float ny = p.Y * invW;
        float nz = p.Z * invW;
        minX = MathF.Min(minX, nx);
        maxX = MathF.Max(maxX, nx);
        minY = MathF.Min(minY, ny);
        maxY = MathF.Max(maxY, ny);
        zNearest = MathF.Max(zNearest, nz);
        hasPt = true;
    }

    private static bool ClipPlaneSeg(float da, float db, ref float t0, ref float t1)
    {
        if (da < 0f && db < 0f) return false;
        if (da < 0f)
        {
            float denom = da - db;
            if (MathF.Abs(denom) > 1e-7f) t0 = MathF.Max(t0, da / denom);
        }
        else if (db < 0f)
        {
            float denom = da - db;
            if (MathF.Abs(denom) > 1e-7f) t1 = MathF.Min(t1, da / denom);
        }
        return t0 <= t1;
    }

    private static void AccumClippedEdge(
        Vector4 a,
        Vector4 b,
        ref float minX,
        ref float maxX,
        ref float minY,
        ref float maxY,
        ref float zNearest,
        ref bool hasPt)
    {
        float t0 = 0f;
        float t1 = 1f;
        if (!ClipPlaneSeg(a.W + a.X, b.W + b.X, ref t0, ref t1)) return;
        if (!ClipPlaneSeg(a.W - a.X, b.W - b.X, ref t0, ref t1)) return;
        if (!ClipPlaneSeg(a.W + a.Y, b.W + b.Y, ref t0, ref t1)) return;
        if (!ClipPlaneSeg(a.W - a.Y, b.W - b.Y, ref t0, ref t1)) return;
        if (!ClipPlaneSeg(a.Z,       b.Z,       ref t0, ref t1)) return;
        if (!ClipPlaneSeg(a.W - a.Z, b.W - b.Z, ref t0, ref t1)) return;

        Vector4 p0 = a + (b - a) * t0;
        Vector4 p1 = a + (b - a) * t1;
        if (p0.W > 1e-4f) AccumClip(p0, ref minX, ref maxX, ref minY, ref maxY, ref zNearest, ref hasPt);
        if (p1.W > 1e-4f) AccumClip(p1, ref minX, ref maxX, ref minY, ref maxY, ref zNearest, ref hasPt);
    }

    private static bool SlabAxis(float origin, float dir, float bmin, float bmax, ref float tEnter, ref float tExit)
    {
        if (MathF.Abs(dir) < 1e-6f) return origin >= bmin && origin <= bmax;
        float inv = 1f / dir;
        float ta = (bmin - origin) * inv;
        float tb = (bmax - origin) * inv;
        tEnter = MathF.Max(tEnter, MathF.Min(ta, tb));
        tExit = MathF.Min(tExit, MathF.Max(ta, tb));
        return tEnter <= tExit;
    }

    private static bool AabbSlabHit(Vector3 origin, Vector3 dir, Vector3 bmin, Vector3 bmax, out float tEnter, out float tExit)
    {
        tEnter = -1e20f;
        tExit = 1e20f;
        if (!SlabAxis(origin.X, dir.X, bmin.X, bmax.X, ref tEnter, ref tExit)) return false;
        if (!SlabAxis(origin.Y, dir.Y, bmin.Y, bmax.Y, ref tEnter, ref tExit)) return false;
        if (!SlabAxis(origin.Z, dir.Z, bmin.Z, bmax.Z, ref tEnter, ref tExit)) return false;
        return true;
    }

    private static bool TestNearSegment(Vector3 a, Vector3 b, Vector3 bmin, Vector3 bmax) =>
        AabbSlabHit(a, b - a, bmin, bmax, out float tEnter, out float tExit) && tExit >= 0f && tEnter <= 1f;

    private static void WriteProjection(float[] dst, ref int at, in Projection p)
    {
        dst[at++] = p.X.X; dst[at++] = p.X.Y; dst[at++] = p.X.Z; dst[at++] = p.X.W;
        dst[at++] = p.Y.X; dst[at++] = p.Y.Y; dst[at++] = p.Y.Z; dst[at++] = p.Y.W;
        dst[at++] = p.Z.X; dst[at++] = p.Z.Y; dst[at++] = p.Z.Z; dst[at++] = p.Z.W;
        dst[at++] = p.W.X; dst[at++] = p.W.Y; dst[at++] = p.W.Z; dst[at++] = p.W.W;
    }

    public override void _Notification(int what)
    {
        if (what == NotificationPredelete)
        {
            ReleaseNow(false);
        }
    }

    public void ReleaseNow(bool releaseStaticFallbacks = false)
    {
        if (_released)
        {
            return;
        }

        _released = true;
        Engine_HiZPyramidEffect self = this;
        Engine_RdRetire.OnRenderThread(() => self.ReleaseDeviceObjects());
    }

    private void ReleaseDeviceObjects()
    {
        _ready = false;
        RenderingDevice? rd = RenderingServer.GetRenderingDevice();
        if (_rd is null || rd is null)
        {
            _rd = null;
            return;
        }

        RetirePyramidTargets();
        for (int i = 0; i < ReadbackRingCount; i++)
        {
            if (_readbackBuffers[i].IsValid)
            {
                Engine_RdRetire.RetireBuffer(_readbackBuffers[i]);
                _readbackBuffers[i] = default;
            }
        }

        if (_auditReadbackBuffers is not null)
        {
            for (int i = 0; i < _auditReadbackBuffers.Length; i++)
            {
                if (_auditReadbackBuffers[i].IsValid)
                {
                    Engine_RdRetire.RetireBuffer(_auditReadbackBuffers[i]);
                }
            }
            _auditReadbackBuffers = null;
        }

        if (_auditBoundsBuffer.IsValid) Engine_RdRetire.RetireBuffer(_auditBoundsBuffer);
        if (_auditParamsBuffer.IsValid) Engine_RdRetire.RetireBuffer(_auditParamsBuffer);
        _auditBoundsBuffer = default;
        _auditParamsBuffer = default;
        _auditQuerySets = null;

        if (_queryBoundsBuffer.IsValid) Engine_RdRetire.RetireBuffer(_queryBoundsBuffer);
        if (_queryParamsBuffer.IsValid) Engine_RdRetire.RetireBuffer(_queryParamsBuffer);
        if (_nearestSampler.IsValid) Engine_RdRetire.RetireBuffer(_nearestSampler);
        if (_downsamplePipeline.IsValid) Engine_RdRetire.RetireBuffer(_downsamplePipeline);
        if (_downsampleShader.IsValid) Engine_RdRetire.RetireBuffer(_downsampleShader);
        if (_queryPipeline.IsValid) Engine_RdRetire.RetireBuffer(_queryPipeline);
        if (_queryShader.IsValid) Engine_RdRetire.RetireBuffer(_queryShader);
        _queryBoundsBuffer = default;
        _queryParamsBuffer = default;
        _nearestSampler = default;
        _downsamplePipeline = default;
        _downsampleShader = default;
        _queryPipeline = default;
        _queryShader = default;
        _rd = null;
    }
}
