using System;
using Godot;
using Godot.Collections;
using Refii.Core;

namespace Refii.Fx;

[Tool]
[GlobalClass]
public partial class Engine_FxDepthCaptureEffect : CompositorEffect
{
    public const string ShaderPath = "res://src/Engine/fx/fx_depth_capture.glsl";
    public const string GlobalTextureName = "fx_scene_depth";
    public const string GlobalValidName = "fx_scene_depth_valid";
    public const string GlobalPrevViewName = "fx_scene_depth_prev_view";
    public const string GlobalPrevViewSecondName = "fx_scene_depth_prev_view_second";
    public const string GlobalPrevFovScaleName = "fx_scene_depth_prev_fov_scale";
    public const int RequiredSettleFrames = 3;

    /// <summary>
    /// Player two's view's depth on split screen. A global is one value for every view, so each
    /// view's capture publishes its own and the readers pick by the second view's layer
    /// (<see cref="Refii.Models.Engine_ClassicViews.SecondViewLayer"/>).
    /// </summary>
    public const string GlobalTextureSecondName = "fx_scene_depth_second";

    private static bool _globalsRegistered;
    private static readonly Texture2Drd?[] _textures = new Texture2Drd?[2];
    private static ImageTexture? _fallbackDepthTexture;

    // D3D12 / Intel Arc DXIL warning: never bind an uninitialized `new Texture2Drd()` (`TextureRdRid == default`)
    // to a global shader parameter. Shaders sample `fx_scene_depth` even while DepthCapture is disabled;
    // an unbound/null RD RID creates an invalid SRV descriptor that can hang or reset D3D12 devices.
    private static ImageTexture GetOrCreateFallbackDepthTexture()
    {
        if (_fallbackDepthTexture is null || !GodotObject.IsInstanceValid(_fallbackDepthTexture))
        {
            Image image = Image.CreateEmpty(1, 1, false, Image.Format.Rgba8);
            image.Fill(Colors.Black);
            _fallbackDepthTexture = Refii.Textures.Engine_TextureUpload.CreateFromImageSafe(image);
        }

        return _fallbackDepthTexture;
    }

    /// <summary>Which view this capture runs in: 0 the window's (player one's on split screen), 1 player two's.</summary>
    public int View { get; set; }

    private static string TextureGlobal(int view) => view == 0 ? GlobalTextureName : GlobalTextureSecondName;

    /// <summary>
    /// The capture whose depth each view's global holds now. Two cameras capture for view 0 — the
    /// window's, and player one's split view (Refii.Game.GameSplitView) — and only the one drawing
    /// runs, so the one that runs claims the global and only the holder clears it on release.
    /// </summary>
    private static readonly Engine_FxDepthCaptureEffect?[] _publishers = new Engine_FxDepthCaptureEffect?[2];
    private static readonly Transform3D[] _prevFrameCamTransform = new Transform3D[2];
    private static readonly float[] _prevFrameCamFov = new float[2];
    private static readonly bool[] _hasPrevFrameCam = new bool[2];
    private static readonly ulong[] _lastPrevViewFrame = { ulong.MaxValue, ulong.MaxValue };
    private static readonly Projection[] _sentPrevView = { Projection.Identity, Projection.Identity };
    private static readonly bool[] _hasSentPrevView = new bool[2];
    private static Vector2 _sentPrevFovScale = Vector2.One;
    private static bool _hasSentPrevFovScale;

    /// <summary>
    /// Publishes Frame N-1's view matrix and FOV scale so SubViewport FX passes (which execute before
    /// Frame N's main viewport depth capture) reproject into Frame N-1's <c>fx_scene_depth</c>
    /// without camera-jitter parallax clipping. Deduplicated once per (view, process frame).
    /// </summary>
    public static void PublishPrevViewForDepth(
        int view,
        in Transform3D currentCamTransform,
        float currentFovDeg,
        ulong frame)
    {
        if (!_globalsRegistered || (uint)view >= 2u || _lastPrevViewFrame[view] == frame)
        {
            return;
        }

        _lastPrevViewFrame[view] = frame;
        bool validPrev = _hasPrevFrameCam[view] &&
            _prevFrameCamTransform[view].Origin.DistanceSquaredTo(currentCamTransform.Origin) < 4.0f;

        Projection prevView = validPrev
            ? new Projection(_prevFrameCamTransform[view].AffineInverse())
            : new Projection(currentCamTransform.AffineInverse());

        float fovScale = 1.0f;
        if (validPrev &&
            float.IsFinite(currentFovDeg) && currentFovDeg is > 1f and < 179f &&
            float.IsFinite(_prevFrameCamFov[view]) && _prevFrameCamFov[view] is > 1f and < 179f &&
            MathF.Abs(currentFovDeg - _prevFrameCamFov[view]) > 1e-3f)
        {
            float halfCur = MathF.Tan(Mathf.DegToRad(currentFovDeg) * 0.5f);
            float halfPrev = MathF.Tan(Mathf.DegToRad(_prevFrameCamFov[view]) * 0.5f);
            if (halfPrev > 1e-5f)
            {
                fovScale = Math.Clamp(halfCur / halfPrev, 0.5f, 2.0f);
            }
        }

        if (!_hasSentPrevView[view] || _sentPrevView[view] != prevView)
        {
            _sentPrevView[view] = prevView;
            _hasSentPrevView[view] = true;
            RenderingServer.GlobalShaderParameterSet(
                view == 0 ? GlobalPrevViewName : GlobalPrevViewSecondName,
                prevView);
        }

        if (view == 0)
        {
            var scaleVec = new Vector2(fovScale, fovScale);
            if (!_hasSentPrevFovScale || !_sentPrevFovScale.IsEqualApprox(scaleVec))
            {
                _sentPrevFovScale = scaleVec;
                _hasSentPrevFovScale = true;
                RenderingServer.GlobalShaderParameterSet(GlobalPrevFovScaleName, scaleVec);
            }
        }

        _prevFrameCamTransform[view] = currentCamTransform;
        _prevFrameCamFov[view] = currentFovDeg;
        _hasPrevFrameCam[view] = true;
    }

    /// <summary>Built for a split camera (GameSplitView); the window camera's effect claims no slot while split.</summary>
    public bool SplitCamera { get; set; }

    /// <summary>Whether this effect holds its view's slot (<c>fx_scene_depth</c> / <c>_second</c>) now: the debug channel's per-view owner read.</summary>
    public bool HoldsViewSlot => View is >= 0 and < 2 && ReferenceEquals(System.Threading.Volatile.Read(ref _publishers[View]), this);

    /// <summary>1 while a publish is queued for the main thread.</summary>
    private int _publishQueued;

    private RenderingDevice? _rd;
    private Rid _shader;
    private Rid _pipeline;
    private Rid _sampler;
    private Rid _target;
    private Vector2I _targetSize;
    private bool _ready;
    private readonly Refii.Core.Engine_UniformSetKey _set = new(3);
    private readonly byte[] _push = new byte[16];

    /// <summary>
    /// Publishes the depth capture's two globals.
    /// </summary>
    /// <remarks>
    /// THE NAMES ARE DECLARED IN project.godot's [shader_globals], and must be. Setting a global
    /// that was never declared does not create it — it fails, and every shader referencing the
    /// name then reports "was removed at some point. Material will not display correctly". That
    /// was happening 259 times a run, on both displacement shaders, in the editor and the game.
    ///
    /// NOT PROBED FIRST. Every reader — GlobalShaderParameterGetList, ...Get and ...GetType —
    /// is EDITOR-ONLY: outside the editor each one ERR_FAILs with "This function should never
    /// be used outside the editor, it can severely damage performance" and returns empty. A
    /// probe therefore reports "not declared" in every game build, however well the globals
    /// are working, and returning on it skipped the Sets below. Measured: the run warned here
    /// and logged that ERR once, while the 259 "was removed at some point" material warnings
    /// the declaration was added to fix stayed at zero — the globals were fine, the check was
    /// not. If a name really is missing, Godot says so accurately on the Set, as
    /// `Condition "!global_shader_uniforms.variables.has(p_name)" is true`.
    /// </remarks>
    public static void RegisterGlobals()
    {
        if (_globalsRegistered) return;
        _globalsRegistered = true;

        ImageTexture fallback = GetOrCreateFallbackDepthTexture();
        for (int view = 0; view < _textures.Length; ++view)
        {
            RenderingServer.GlobalShaderParameterSet(TextureGlobal(view), fallback);
        }

        RenderingServer.GlobalShaderParameterSet(GlobalValidName, 0.0f);
        RenderingServer.GlobalShaderParameterSet(GlobalPrevViewName, Projection.Identity);
        RenderingServer.GlobalShaderParameterSet(GlobalPrevViewSecondName, Projection.Identity);
        RenderingServer.GlobalShaderParameterSet(GlobalPrevFovScaleName, Vector2.One);
        _sentPrevView[0] = Projection.Identity;
        _sentPrevView[1] = Projection.Identity;
        _hasSentPrevView[0] = true;
        _hasSentPrevView[1] = true;
        _sentPrevFovScale = Vector2.One;
        _hasSentPrevFovScale = true;
    }

    /// <summary>
    /// The callback type for a renderer (<c>RenderingServer.GetCurrentRenderingMethod()</c>).
    /// Mobile uses <see cref="CompositorEffect.EffectCallbackTypeEnum.PreTransparent"/> because
    /// post-opaque compositor effects are not supported there; Forward+ keeps post-opaque.
    /// </summary>
    public static CompositorEffect.EffectCallbackTypeEnum CallbackType(string renderingMethod) =>
        renderingMethod == "mobile"
            ? CompositorEffect.EffectCallbackTypeEnum.PreTransparent
            : CompositorEffect.EffectCallbackTypeEnum.PostOpaque;

    /// <remarks>
    /// THE DEPTH IS ASKED FOR RESOLVED. `GetDepthLayer(0)` is the single-sample depth; under MSAA
    /// Godot fills it only for an effect that sets <see cref="CompositorEffect.AccessResolvedDepth"/>
    /// (or an unrelated feature that happens to need it), so with the launcher's `msaa` on and none
    /// of those, every reader of `fx_scene_depth` — world markers, highlight, soft particles,
    /// displacement — tested against a buffer the frame never wrote. No cost with MSAA off.
    /// </remarks>
    public Engine_FxDepthCaptureEffect()
    {
        EffectCallbackType = CallbackType(RenderingServer.GetCurrentRenderingMethod());
        AccessResolvedDepth = true;
        RegisterGlobals();
        RenderingServer.CallOnRenderThread(Callable.From(Initialise));
    }

    private void Initialise()
    {
        _rd = RenderingServer.GetRenderingDevice();
        if (_rd is null) return;
        var file = GD.Load<RDShaderFile>(ShaderPath);
        if (file is null) return;
        RDShaderSpirV spirv = file.GetSpirV();
        _shader = _rd.Shader(spirv);
        if (!_shader.IsValid) return;
        _pipeline = _rd.ComputePipeline(_shader);
        var samplerState = new RDSamplerState { MinFilter = RenderingDevice.SamplerFilter.Nearest, MagFilter = RenderingDevice.SamplerFilter.Nearest, RepeatU = RenderingDevice.SamplerRepeatMode.ClampToEdge, RepeatV = RenderingDevice.SamplerRepeatMode.ClampToEdge };
        _sampler = _rd.Sampler(samplerState);
        _ready = _pipeline.IsValid && _sampler.IsValid;
    }

    private void EnsureTarget(Vector2I size)
    {
        if (Refii.Core.Engine_RdHealth.IsDeviceLost || _rd is null)
        {
            return;
        }

        if (_target.IsValid && size == _targetSize) return;
        // The FX materials sample the old depth until the deferred re-point below lands.
        Refii.Core.Engine_RdRetire.Retire(_target);
        var format = new RDTextureFormat
        {
            Width = (uint)size.X,
            Height = (uint)size.Y,
            Format = RenderingDevice.DataFormat.R32Sfloat,
            TextureType = RenderingDevice.TextureType.Type2D,
            UsageBits = RenderingDevice.TextureUsageBits.SamplingBit |
                RenderingDevice.TextureUsageBits.StorageBit |
                RenderingDevice.TextureUsageBits.CanUpdateBit |
                RenderingDevice.TextureUsageBits.CanCopyToBit,
        };
        _target = _rd.Texture(format, new RDTextureView());
        if (!Refii.Core.Engine_RdHealth.CheckRdValid(_target, "Engine_FxDepthCaptureEffect.EnsureTarget"))
        {
            _targetSize = default;
            return;
        }

        _rd.TextureClear(_target, new Color(0.0f, 0.0f, 0.0f, 0.0f), 0, 1, 0, 1);
        _targetSize = size;
        Publish();
    }

    /// <summary>
    /// Points this view's global at this capture's target, on the main thread: when the target is
    /// made, and whenever this capture runs while another holds the global (the split view's player
    /// one drew last, or released it).
    /// </summary>
    private void Publish()
    {
        if (System.Threading.Interlocked.Exchange(ref _publishQueued, 1) == 1)
        {
            return;
        }

        int view = View;
        Callable.From(() =>
        {
            System.Threading.Volatile.Write(ref _publishQueued, 0);
            Rid rid = _target;
            if (_released || !rid.IsValid || view is < 0 or >= 2 || !Refii.Core.Engine_Views.MayClaim(SplitCamera))
            {
                return;
            }

            Texture2Drd texture = _textures[view] ??= new Texture2Drd();
            texture.TextureRdRid = rid;
            RenderingServer.GlobalShaderParameterSet(TextureGlobal(view), texture);
            if (view == 0)
            {
                RenderingServer.GlobalShaderParameterSet(GlobalValidName, 1.0f);
            }

            System.Threading.Volatile.Write(ref _publishers[view], this);
        }).CallDeferred();
    }

    /// <summary>
    /// Releases the rendering-device objects this effect owns, before the device goes.
    /// </summary>
    /// <remarks>
    /// NOTHING FREED THESE. The shader, pipeline, sampler and target were created once and left
    /// to the process, and the static <c>Texture2Drd</c> holding the target's RID outlives every
    /// node — it is published as a global shader parameter, so the rendering server keeps a
    /// reference to it too. At exit the device is torn down first and those references are
    /// dangling, which is the shape of the shutdown fault: `viewport_remove_canvas` reporting a
    /// null viewport and `_disconnect` reporting a connection that is already gone, then a
    /// segfault inside Godot's own teardown on the main thread with the tree already emptied.
    ///
    /// `NotificationPredelete` rather than `_ExitTree` because a CompositorEffect is a Resource
    /// and never enters the tree. The global parameter is cleared FIRST: dropping the texture
    /// while the server still points at it is the same bug one step later.
    /// </remarks>
    private bool _released;

    public override void _Notification(int what)
    {
        if (what != NotificationPredelete)
        {
            return;
        }

        ReleaseNow(releaseStaticFallbacks: false);
    }

    /// <summary>
    /// Restores or clears depth globals and schedules RD resource release while the render thread is alive.
    /// </summary>
    public void ReleaseNow(bool releaseStaticFallbacks = false)
    {
        if (_released && !releaseStaticFallbacks)
        {
            return;
        }
        _released = true;

        // Only the capture holding the global gives it up: player one's split view, freed when local
        // co-op ends, is not what the window draws through after it, and clearing the window's
        // depth left every FX layer, highlight and world marker untested against the scene.
        bool holds = View is >= 0 and < 2 && ReferenceEquals(_publishers[View], this);
        if (holds)
        {
            _publishers[View] = null;
        }

        if (_globalsRegistered && (holds || releaseStaticFallbacks))
        {
            if (View == 0)
            {
                RenderingServer.GlobalShaderParameterSet(GlobalValidName, 0.0f);
            }

            RenderingServer.GlobalShaderParameterSet(
                TextureGlobal(View),
                !releaseStaticFallbacks && _fallbackDepthTexture is not null && GodotObject.IsInstanceValid(_fallbackDepthTexture)
                    ? _fallbackDepthTexture
                    : default(Variant));
        }

        if (releaseStaticFallbacks)
        {
            if (View == 0)
            {
                RenderingServer.GlobalShaderParameterSet(GlobalValidName, 0.0f);
                RenderingServer.GlobalShaderParameterSet(GlobalTextureName, default(Variant));
                RenderingServer.GlobalShaderParameterSet(GlobalTextureSecondName, default(Variant));
                RenderingServer.GlobalShaderParameterSet(GlobalPrevViewName, Projection.Identity);
                RenderingServer.GlobalShaderParameterSet(GlobalPrevViewSecondName, Projection.Identity);
                RenderingServer.GlobalShaderParameterSet(GlobalPrevFovScaleName, Vector2.One);
            }
            System.Array.Clear(_hasPrevFrameCam);
            System.Array.Fill(_lastPrevViewFrame, ulong.MaxValue);
            System.Array.Clear(_hasSentPrevView);
            _hasSentPrevFovScale = false;
            if (_fallbackDepthTexture is not null && GodotObject.IsInstanceValid(_fallbackDepthTexture))
            {
                _fallbackDepthTexture.Dispose();
            }
            _fallbackDepthTexture = null;
            _globalsRegistered = false;
        }

        if ((holds || releaseStaticFallbacks) && View is >= 0 and < 2 && _textures[View] is { } texture)
        {
            texture.TextureRdRid = default;
            _textures[View] = null;
        }

        Engine_FxDepthCaptureEffect self = this;
        Refii.Core.Engine_RdRetire.OnRenderThread(() => self.ReleaseDeviceObjects());
    }

    /// <summary>Frees the device objects. Render thread (<see cref="Refii.Core.Engine_RdRetire.OnRenderThread"/>).</summary>
    private void ReleaseDeviceObjects()
    {
        _ready = false;
        RenderingDevice? rd = RenderingServer.GetRenderingDevice();
        if (_rd is null || rd is null)
        {
            _rd = null;
            return;
        }

        // Freed in creation order's reverse, and each guarded: a device that has already gone
        // leaves every RID invalid, and freeing an invalid one is its own error.
        if (_target.IsValid) rd.FreeRid(_target);
        if (_sampler.IsValid) rd.FreeRid(_sampler);
        if (_pipeline.IsValid) rd.FreeRid(_pipeline);
        if (_shader.IsValid) rd.FreeRid(_shader);

        _target = default;
        _sampler = default;
        _pipeline = default;
        _shader = default;
        _rd = null;
    }

    /// <summary>
    /// Whether any active effect or HUD marker in <paramref name="view"/> reads <c>fx_scene_depth</c> this frame.
    /// </summary>
    private static bool HasActiveDepthConsumer(int view) =>
        Engine_FxAdditiveLayer.IsViewRenderingThisFrame(view) ||
        Engine_FxDisplacement.IsViewActive(view) ||
        Refii.Entities.Engine_EntityHighlightLayer.IsViewActive(view) ||
        Refii.Ui.Engine_HudWorldSprites.HasActiveSprites(view);

    /// <summary>Computes half-resolution capture dimensions matching half-res FX/highlight viewports. Pure.</summary>
    public static Vector2I ComputeHalfResTargetSize(Vector2I internalSize) =>
        new(Math.Max(1, (internalSize.X + 1) / 2), Math.Max(1, (internalSize.Y + 1) / 2));

    public override void _RenderCallback(int effectCallbackType, RenderData renderData)
    {
        if (_rd is not null) Refii.Core.Engine_RdRetire.Pump(_rd);
        if (Refii.Core.Engine_RdHealth.IsDeviceLost || !_ready || _rd is null ||
            !Refii.Game.GameWorld.ShouldRunRenderEffects(
                Refii.Game.GameWorld.HasActiveWorld,
                Refii.Game.GameWorld.CoverHeld,
                Refii.Game.GameWorld.ReadyForWarmupAndSettle,
                Refii.Game.GameWorld.SettleFrames,
                requiredSettleFrames: RequiredSettleFrames))
        {
            return;
        }
        // Released here, on the render thread: a wrapper left to the GC holds a freed viewport's buffers
        // until the finalizer thread destroys them, where RenderingDevice.free_rid is refused.
        using RenderSceneBuffers? sceneBuffers = renderData.GetRenderSceneBuffers();
        if (sceneBuffers is not RenderSceneBuffersRD buffers) return;
        Vector2I srcSize = buffers.GetInternalSize();
        if (srcSize.X <= 0 || srcSize.Y <= 0) return;
        if (!HasActiveDepthConsumer(View)) return;
        Vector2I dstSize = ComputeHalfResTargetSize(srcSize);
        EnsureTarget(dstSize);
        Rid depth = buffers.GetDepthLayer(0, false);
        if (Refii.Core.Engine_RdHealth.IsDeviceLost || !_target.IsValid || !depth.IsValid) return;
        if (!ReferenceEquals(System.Threading.Volatile.Read(ref _publishers[View]), this))
        {
            Publish();
        }
        // The set is held by the resources it binds: the RDUniforms and their Array were three
        // finalizable wrappers per frame for a set the cache already had.
        Rid set = _set.For(_rd, stackalloc Rid[] { _sampler, depth, _target });
        if (!set.IsValid)
        {
            var depthUniform = new RDUniform { UniformType = RenderingDevice.UniformType.SamplerWithTexture, Binding = 0 };
            depthUniform.AddId(_sampler);
            depthUniform.AddId(depth);
            var outUniform = new RDUniform { UniformType = RenderingDevice.UniformType.Image, Binding = 1 };
            outUniform.AddId(_target);
            set = _set.Hold(Engine_RdCalls.CachedUniformSet(_shader, 0, depthUniform, outUniform));
        }
        if (!set.IsValid || !_pipeline.IsValid) return;
        BitConverter.TryWriteBytes(_push.AsSpan(0), dstSize.X);
        BitConverter.TryWriteBytes(_push.AsSpan(4), dstSize.Y);
        BitConverter.TryWriteBytes(_push.AsSpan(8), srcSize.X);
        BitConverter.TryWriteBytes(_push.AsSpan(12), srcSize.Y);
        long list = _rd.ComputeListBegin();
        _rd.ComputeListBindComputePipeline(list, _pipeline);
        _rd.ComputeListBindUniformSet(list, set, 0);
        _rd.ComputeListSetPushConstant(list, (ReadOnlySpan<byte>)_push, (uint)_push.Length);
        _rd.ComputeListDispatch(list, (uint)((dstSize.X + 7) / 8), (uint)((dstSize.Y + 7) / 8), 1);
        _rd.ComputeListEnd();
    }
}
