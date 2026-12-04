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
    private const int ReadbackBytes = Engine_VisibilityOracle.BitWordCount * sizeof(uint); // 256 bytes
    private const int QueryParamsBytes = 16 * 4 + 16; // mat4 + vec4 = 80 bytes
    private const int DownsamplePushBytes = 32;       // ivec2 + ivec2 + 4 uints = 32 bytes

    /// <summary>
    /// Callback invoked on the render thread after the Hi-Z pyramid is built for view 0, allowing
    /// GPU-driven subsystems (e.g. Phase R4 indirect foliage) to consume the latest depth pyramid.
    /// </summary>
    public static Action<RenderingDevice, Rid, Vector2I, int, Projection>? OnHiZPyramidReady;

    /// <summary>View index: 0 for primary camera, 1 for split-screen second camera.</summary>
    public int View { get; set; }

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
    private readonly float[] _queryParamsFloats = new float[QueryParamsBytes / 4];
    private readonly byte[] _queryParamsBytes = new byte[QueryParamsBytes];
    private readonly byte[] _pushBytes = new byte[DownsamplePushBytes];
    private readonly uint[] _readbackWords = new uint[Engine_VisibilityOracle.BitWordCount];

    private readonly Engine_UniformSetKey[] _downsampleSets = new Engine_UniformSetKey[10];
    private readonly Engine_UniformSetKey[] _querySets =
    {
        new(5),
        new(5),
        new(5),
    };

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

    /// <summary>Computes power-of-two Hi-Z top mip size <= fullSize / 2, clamped to 128 x 64.</summary>
    public static (Vector2I Size, int MipCount) ResolvePyramidDimensions(Vector2I fullSize)
    {
        int w = LargestPow2AtMost(Math.Clamp(fullSize.X / 2, 1, 128));
        int h = LargestPow2AtMost(Math.Clamp(fullSize.Y / 2, 1, 64));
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
                        RenderingDevice.TextureUsageBits.StorageBit,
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
    }

    public override void _RenderCallback(int effectCallbackType, RenderData renderData)
    {
        if (_rd is not null)
        {
            Engine_RdRetire.Pump(_rd);
        }

        if (_released || Engine_RdHealth.IsDeviceLost || !_ready || _rd is null ||
            !Engine_VisibilityOracle.Enabled)
        {
            return;
        }

        if (Engine_VisibilityOracle.ActiveCount == 0 &&
            Refii.Level.Engine_GpuIndirectFoliage.ActiveBatchCount == 0)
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

        if (renderData.GetRenderSceneBuffers() is not RenderSceneBuffersRD buffers ||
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

        // 1. Build Reversed-Z conservative min-depth mip pyramid.
        Vector2I srcSize = fullSize;
        Span<Rid> dsKeyRids = stackalloc Rid[3];
        for (int m = 0; m < _mipCount; m++)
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

            BitConverter.TryWriteBytes(_pushBytes.AsSpan(0, 4), srcSize.X);
            BitConverter.TryWriteBytes(_pushBytes.AsSpan(4, 4), srcSize.Y);
            BitConverter.TryWriteBytes(_pushBytes.AsSpan(8, 4), dstSize.X);
            BitConverter.TryWriteBytes(_pushBytes.AsSpan(12, 4), dstSize.Y);
            BitConverter.TryWriteBytes(_pushBytes.AsSpan(16, 4), m == 0 ? 1u : 0u);

            long cl = _rd.ComputeListBegin();
            _rd.ComputeListBindComputePipeline(cl, _downsamplePipeline);
            _rd.ComputeListBindUniformSet(cl, dsSet, 0);
            _rd.ComputeListSetPushConstant(cl, _pushBytes, DownsamplePushBytes);
            _rd.ComputeListDispatch(cl, (uint)((dstSize.X + 7) / 8), (uint)((dstSize.Y + 7) / 8), 1);
            _rd.ComputeListEnd();

            srcSize = dstSize;
        }

        // Build world -> clip Projection matrix (no Y-flip, matching fable_ssao_trace & fable_hiz_query).
        Projection proj = Engine_ScreenSpaceAoEffect.EnsureReversedZeroToOne(scene.GetCamProjection());
        Projection viewProj = proj * new Projection(scene.GetCamTransform().AffineInverse());

        // Notify R4 GPU indirect foliage subscriber for primary view.
        if (View == 0)
        {
            OnHiZPyramidReady?.Invoke(_rd, _hizTex, _hizSize, _mipCount, viewProj);
        }

        // 2. Dispatch batched AABB queries into ring readback SSBO and request async readback.
        int queryCount = Engine_VisibilityOracle.CopyQueryBuffer(_stagingBounds);
        if (queryCount <= 0)
        {
            return;
        }

        int boundsByteLen = queryCount * Marshal.SizeOf<Engine_VisibilityOracle.GpuQueryBounds>();
        MemoryMarshal.AsBytes(_stagingBounds.AsSpan(0, queryCount)).CopyTo(_stagingBoundsBytes);
        _rd.BufferUpdate(_queryBoundsBuffer, 0u, (uint)boundsByteLen, _stagingBoundsBytes.AsSpan(0, boundsByteLen));

        int pAt = 0;
        WriteProjection(_queryParamsFloats, ref pAt, in viewProj);
        _queryParamsFloats[pAt++] = _hizSize.X;
        _queryParamsFloats[pAt++] = _hizSize.Y;
        _queryParamsFloats[pAt++] = Math.Max(0, _mipCount - 1);
        _queryParamsFloats[pAt++] = queryCount;
        Buffer.BlockCopy(_queryParamsFloats, 0, _queryParamsBytes, 0, QueryParamsBytes);
        _rd.BufferUpdate(_queryParamsBuffer, 0u, QueryParamsBytes, _queryParamsBytes);

        int slotIdx = _ringCursor;
        _ringCursor = (_ringCursor + 1) % ReadbackRingCount;
        Rid readbackRid = _readbackBuffers[slotIdx];
        _rd.BufferClear(readbackRid, 0u, ReadbackBytes);

        Rid querySet = _querySets[slotIdx].For(_rd, stackalloc Rid[] { _queryBoundsBuffer, readbackRid, _nearestSampler, _hizTex, _queryParamsBuffer });
        if (!querySet.IsValid)
        {
            var uniforms = new Array<RDUniform>();
            var uBounds = new RDUniform { UniformType = RenderingDevice.UniformType.StorageBuffer, Binding = 0 };
            uBounds.AddId(_queryBoundsBuffer);
            uniforms.Add(uBounds);

            var uBits = new RDUniform { UniformType = RenderingDevice.UniformType.StorageBuffer, Binding = 1 };
            uBits.AddId(readbackRid);
            uniforms.Add(uBits);

            var uHiz = new RDUniform { UniformType = RenderingDevice.UniformType.SamplerWithTexture, Binding = 2 };
            uHiz.AddId(_nearestSampler);
            uHiz.AddId(_hizTex);
            uniforms.Add(uHiz);

            var uParams = new RDUniform { UniformType = RenderingDevice.UniformType.UniformBuffer, Binding = 3 };
            uParams.AddId(_queryParamsBuffer);
            uniforms.Add(uParams);

            querySet = _querySets[slotIdx].Hold(UniformSetCacheRD.GetCache(_queryShader, 0, uniforms));
            GC.KeepAlive(uniforms);
        }

        if (!Engine_RdHealth.CheckRdValid(querySet, "Engine_HiZPyramidEffect.QuerySet"))
        {
            return;
        }

        long qcl = _rd.ComputeListBegin();
        _rd.ComputeListBindComputePipeline(qcl, _queryPipeline);
        _rd.ComputeListBindUniformSet(qcl, querySet, 0);
        _rd.ComputeListDispatch(qcl, (uint)((queryCount + 63) / 64), 1, 1);
        _rd.ComputeListEnd();

        int viewIdx = View;
        _rd.BufferGetDataAsync(readbackRid, Callable.From<byte[]>(data => OnAsyncReadback(viewIdx, data)));
    }

    private void OnAsyncReadback(int viewIdx, byte[] data)
    {
        if (_released || data is null || data.Length < ReadbackBytes)
        {
            return;
        }

        Buffer.BlockCopy(data, 0, _readbackWords, 0, ReadbackBytes);
        Engine_VisibilityOracle.PublishGpuReadback(viewIdx, _readbackWords, Engine_VisibilityOracle.ViewCount);
    }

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
                Engine_RdRetire.Retire(_readbackBuffers[i]);
                _readbackBuffers[i] = default;
            }
        }

        if (_queryBoundsBuffer.IsValid) Engine_RdRetire.Retire(_queryBoundsBuffer);
        if (_queryParamsBuffer.IsValid) Engine_RdRetire.Retire(_queryParamsBuffer);
        if (_nearestSampler.IsValid) Engine_RdRetire.Retire(_nearestSampler);
        if (_downsamplePipeline.IsValid) Engine_RdRetire.Retire(_downsamplePipeline);
        if (_downsampleShader.IsValid) Engine_RdRetire.Retire(_downsampleShader);
        if (_queryPipeline.IsValid) Engine_RdRetire.Retire(_queryPipeline);
        if (_queryShader.IsValid) Engine_RdRetire.Retire(_queryShader);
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
