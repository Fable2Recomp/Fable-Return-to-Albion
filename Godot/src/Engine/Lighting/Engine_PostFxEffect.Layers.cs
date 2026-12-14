using System;
using System.Collections.Generic;
using Godot;
using Godot.Collections;
using Refii.Core;

namespace Refii.Lighting;

public partial class Engine_PostFxEffect
{

    /// <summary>
    /// Which view this chain draws: 0 the window's (player one's on split screen), 1 player two's.
    /// The per-view layers (Engine_FxAdditiveLayer, Engine_EntityHighlightLayer) publish a
    /// snapshot per view, and this is how the render callback — which cannot tell two
    /// same-sized views apart — picks its own.
    /// </summary>
    public int View { get; set; }

    public const string SunLayerShaderPath = "res://src/Engine/Lighting/fable_postfx_sunlayer.glsl";

    public const string AddLayerShaderPath = "res://src/Engine/Lighting/fable_postfx_addlayer.glsl";

    public const string HighlightBlurShaderPath = "res://src/Engine/Lighting/fable_postfx_highlightblur.glsl";

    public const string HighlightPrepShaderPath = "res://src/Engine/Lighting/fable_postfx_highlightprep.glsl";

    public const string HighlightCompositeShaderPath = "res://src/Engine/Lighting/fable_postfx_highlightcomposite.glsl";

    public const string HaloLayerShaderPath = "res://src/Engine/Lighting/fable_postfx_halolayer.glsl";

    public const string VolumetricShaftsShaderPath = "res://src/Engine/Lighting/fable_postfx_volumetric_shafts.glsl";

    public const string VolumetricFarShaderPath = "res://src/Engine/Lighting/fable_postfx_volumetric_far.glsl";

    /// <summary>Three vec4s per highlight slot: colour, screen rect, nearest depth.</summary>
    public const int HighlightFloats = 12;

    public const int HighlightBufferBytes =
        Refii.Entities.Engine_EntityHighlightLayer.Slots * HighlightFloats * sizeof(float);

    private readonly float[] _highlightScratch = new float[Refii.Entities.Engine_EntityHighlightLayer.Slots * HighlightFloats];

    private readonly byte[] _highlightBytes = new byte[HighlightBufferBytes];

    private readonly Refii.Entities.Engine_EntityHighlightLayer.Target[] _highlightTargets =
        new Refii.Entities.Engine_EntityHighlightLayer.Target[Refii.Entities.Engine_EntityHighlightLayer.Slots];

    private readonly ColourLayerContract _colourContract = new();

    private void Initialise()
    {
        if (_disposed || Refii.Core.Engine_RdHealth.IsDeviceLost)
        {
            return;
        }

        _rd = RenderingServer.GetRenderingDevice();
        if (_rd is null)
        {
            return;
        }

        if (!TryBuild(ReduceShaderPath, out _reduceShader, out _reducePipeline) ||
            !TryBuild(HistogramShaderPath, out _histogramShader, out _histogramPipeline) ||
            !TryBuild(Downscale4ShaderPath, out _downscale4Shader, out _downscale4Pipeline) ||
            !TryBuild(DofDownscaleShaderPath, out _dofDownscaleShader, out _dofDownscalePipeline) ||
            !TryBuild(RadialShaderPath, out _radialShader, out _radialPipeline) ||
            !TryBuild(SunLayerShaderPath, out _sunlayerShader, out _sunlayerPipeline) ||
            !TryBuild(AddLayerShaderPath, out _addlayerShader, out _addlayerPipeline) ||
            !TryBuild(HaloLayerShaderPath, out _halolayerShader, out _halolayerPipeline) ||
            !TryBuild(BrightcutShaderPath, out _brightcutShader, out _brightcutPipeline) ||
            !TryBuild(GaussShaderPath, out _gaussShader, out _gaussPipeline) ||
            !TryBuild(CompositeShaderPath, out _compositeShader, out _compositePipeline))
        {
            return;
        }

        // Optional overlay shaders: a failure here must never disable core tonemapping, bloom, or HDR output.
        _ = TryBuild(HighlightBlurShaderPath, out _highlightShader, out _highlightPipeline);
        _ = TryBuild(HighlightPrepShaderPath, out _highlightPrepShader, out _highlightPrepPipeline);
        _ = TryBuild(HighlightCompositeShaderPath, out _highlightCompositeShader, out _highlightCompositePipeline);

        _ = TryBuild(VolumetricShaftsShaderPath, out _volShaftsShader, out _volShaftsPipeline);
        _ = TryBuild(VolumetricFarShaderPath, out _volFarShader, out _volFarPipeline);
        _ = TryBuild(VolumetricUpsampleShaderPath, out _volUpsampleShader, out _volUpsamplePipeline);

        _histogramBuffer = _rd.StorageBufferCreate(HistogramBytes, new byte[HistogramBytes]);
        _stateBuffer = _rd.StorageBufferCreate(StateBytes, Engine_PostFxState.SeedBytes());
        _paramsBuffer = _rd.UniformBufferCreate(ParamsBytes, new byte[ParamsBytes]);
        _haloBuffer = _rd.StorageBufferCreate(HaloBufferBytes, new byte[HaloBufferBytes]);
        _highlightBuffer = _rd.StorageBufferCreate(HighlightBufferBytes, new byte[HighlightBufferBytes]);
        _shaftBuffer = _rd.StorageBufferCreate(ShaftBufferBytes, new byte[ShaftBufferBytes]);
        _midBuffer = _rd.StorageBufferCreate(MidBufferBytes, new byte[MidBufferBytes]);
        _farBuffer = _rd.StorageBufferCreate(FarBufferBytes, new byte[FarBufferBytes]);

        _farFallbackTex = CreateTexture(1, 1, RenderingDevice.DataFormat.R16G16B16A16Sfloat);
        _farFallbackDepthTex = CreateTexture(1, 1, RenderingDevice.DataFormat.R16Sfloat);
        if (_farFallbackTex.IsValid)
        {
            _rd.TextureClear(_farFallbackTex, new Color(0.0f, 0.0f, 0.0f, 1.0f), 0, 1, 0, 1);
        }

        _mistNoiseTex = CreateTexture(
            256,
            256,
            RenderingDevice.DataFormat.R8Unorm,
            Engine_VolumetricLightShafts.BuildMistNoiseLut256());

        byte[] shadowFallbackBytes = new byte[32];
        for (int i = 0; i < 16; i++)
        {
            shadowFallbackBytes[2 * i] = 0x00;
            shadowFallbackBytes[(2 * i) + 1] = 0x78; // 0x7800 = 32768.0f in IEEE-754 binary16
        }

        _shadowFallbackArray = _rd.TextureCreate(
            new RDTextureFormat
            {
                Width = 4,
                Height = 4,
                ArrayLayers = 1,
                Format = RenderingDevice.DataFormat.R16Sfloat,
                TextureType = RenderingDevice.TextureType.Type2DArray,
                UsageBits = RenderingDevice.TextureUsageBits.SamplingBit |
                    RenderingDevice.TextureUsageBits.CanUpdateBit,
            },
            new RDTextureView(),
            new Array<byte[]> { shadowFallbackBytes });

        // The sprite-array binding must always hold something valid; before the halo feed has
        // resolved any authored sprite it binds this single white texel (every published layer
        // is -1 then, so the shader never actually samples it).
        _haloFallbackArray = _rd.Texture(
            new RDTextureFormat
            {
                Width = 1,
                Height = 1,
                ArrayLayers = 1,
                Format = RenderingDevice.DataFormat.R8G8B8A8Unorm,
                TextureType = RenderingDevice.TextureType.Type2DArray,
                UsageBits = RenderingDevice.TextureUsageBits.SamplingBit |
                    RenderingDevice.TextureUsageBits.CanUpdateBit,
            },
            new RDTextureView(),
            new byte[] { 255, 255, 255, 255 });

        _linearSampler = _rd.Sampler(new RDSamplerState
        {
            MinFilter = RenderingDevice.SamplerFilter.Linear,
            MagFilter = RenderingDevice.SamplerFilter.Linear,
            MipFilter = RenderingDevice.SamplerFilter.Linear,
            RepeatU = RenderingDevice.SamplerRepeatMode.ClampToEdge,
            RepeatV = RenderingDevice.SamplerRepeatMode.ClampToEdge,
        });
        _linearRepeatSampler = _rd.Sampler(new RDSamplerState
        {
            MinFilter = RenderingDevice.SamplerFilter.Linear,
            MagFilter = RenderingDevice.SamplerFilter.Linear,
            MipFilter = RenderingDevice.SamplerFilter.Nearest,
            RepeatU = RenderingDevice.SamplerRepeatMode.Repeat,
            RepeatV = RenderingDevice.SamplerRepeatMode.Repeat,
        });
        _nearestSampler = _rd.Sampler(new RDSamplerState
        {
            MinFilter = RenderingDevice.SamplerFilter.Nearest,
            MagFilter = RenderingDevice.SamplerFilter.Nearest,
            MipFilter = RenderingDevice.SamplerFilter.Nearest,
            RepeatU = RenderingDevice.SamplerRepeatMode.ClampToEdge,
            RepeatV = RenderingDevice.SamplerRepeatMode.ClampToEdge,
        });

        _exposureRd = CreateTexture(
            1, 1, RenderingDevice.DataFormat.R32Sfloat,
            BitConverter.GetBytes(DisabledMaterialExposure));

        if (_trapRatio > 0f)
        {
            // A state buffer whose applied exposure is exactly 1, so the ring's downscale
            // records the composited frame as it is rather than re-exposing it.
            var unit = new byte[Engine_PostFxState.Header * sizeof(float)];
            BitConverter.TryWriteBytes(unit.AsSpan(Engine_PostFxState.AppliedFrame * sizeof(float)), 1.0f);
            _trapUnitState = _rd.StorageBufferCreate((uint)unit.Length, unit);
        }

        // The saturation mask is the one pass the chain runs without: unbuilt, masked entities
        // take the plain saturation.
        _satMask = new Engine_PostFxSaturationMask(_rd);
        if (!_satMask.Initialise())
        {
            _satMask = null;
        }

        bool ready = _histogramBuffer.IsValid && _stateBuffer.IsValid && _paramsBuffer.IsValid &&
            _haloBuffer.IsValid && _highlightBuffer.IsValid && _haloFallbackArray.IsValid &&
            _shaftBuffer.IsValid && _midBuffer.IsValid && _farBuffer.IsValid && _farFallbackTex.IsValid &&
            _farFallbackDepthTex.IsValid && _shadowFallbackArray.IsValid && _mistNoiseTex.IsValid &&
            _linearSampler.IsValid && _linearRepeatSampler.IsValid &&
            _nearestSampler.IsValid && _exposureRd.IsValid;
        if (!ready)
        {
            _ = Refii.Core.Engine_RdHealth.TripDeviceLost("Engine_PostFxEffect.Initialise", "buffer, sampler or exposure texture creation failed");
            GD.PrintErr("[postfx] buffer, sampler or exposure texture creation failed; chain disabled");
            return;
        }

        _reduceSet = _rd.UniformSet(new RDUniform[]
        {
            Buffer(_histogramBuffer, 0),
            Buffer(_stateBuffer, 1),
            UniformBlock(_paramsBuffer, 2),
            Image(_exposureRd, 3),
        }, _reduceShader, 0);
        if (!Refii.Core.Engine_RdHealth.CheckRdValid(_reduceSet, "Engine_PostFxEffect.Initialise.ReduceSet"))
        {
            GD.PrintErr("[postfx] reduce uniform set creation failed; chain disabled");
            return;
        }

        _ready = true;
        ClaimExposure();
    }

    /// <summary>1 while a claim is queued for the main thread.</summary>
    private int _claimQueued;

    /// <summary>
    /// Points this view's exposure global at this chain's exposure, on the main thread: once it is
    /// built, and whenever it runs while another chain holds the global. Two cameras run a chain for
    /// view 0 — the window's and player one's split view (Refii.Game.GameSplitView) — and only the
    /// one drawing runs, so the one that runs holds the global; the split view's, released when local
    /// co-op ends, put the placeholder in and left it there.
    /// </summary>
    private void ClaimExposure()
    {
        if (System.Threading.Interlocked.Exchange(ref _claimQueued, 1) == 1)
        {
            return;
        }

        Rid exposureRid = _exposureRd;
        Callable.From(() =>
        {
            System.Threading.Volatile.Write(ref _claimQueued, 0);
            if (_disposed || !_ready || _exposureRd != exposureRid || !exposureRid.IsValid ||
                !Refii.Core.Engine_Views.MayClaim(SplitCamera))
            {
                return;
            }

            _exposureTexture ??= new Texture2Drd();
            _exposureTexture.TextureRdRid = exposureRid;
            System.Threading.Volatile.Write(ref _publishers[View], this);
            RenderingServer.GlobalShaderParameterSet(ExposureGlobal, _exposureTexture);
            if (View == 0)
            {
                RenderingServer.GlobalShaderParameterSet(GlobalExposureValidName, 1.0f);
            }
        }).CallDeferred();
    }

    /// <summary>Captures actual buffer extents and runs compatible post effects on the render thread.</summary>
    /// <param name="effectCallbackType">Godot's compositor stage.</param>
    /// <param name="renderData">Ephemeral native data, never retained outside this callback.</param>
    public override void _RenderCallback(int effectCallbackType, RenderData renderData)
    {
        if (Refii.Core.Engine_RdHealth.IsDeviceLost || !_ready || _rd is null)
        {
            return;
        }

        // Released here, on the render thread: a wrapper left to the GC holds a freed viewport's buffers
        // until the finalizer thread destroys them, where RenderingDevice.free_rid is refused.
        using RenderSceneBuffers? sceneBuffers = renderData.GetRenderSceneBuffers();
        if (sceneBuffers is not RenderSceneBuffersRD buffers)
        {
            return;
        }

        Vector2I size = buffers.GetInternalSize();
        Vector2I target = buffers.GetTargetSize();
        _renderBuffers.Publish(size.X, size.Y, target.X, target.Y, buffers.GetViewCount(), DateTime.UtcNow);
        if (size.X <= 0 || size.Y <= 0)
        {
            return;
        }

        if (View is >= 0 and < 2 && !ReferenceEquals(System.Threading.Volatile.Read(ref _publishers[View]), this))
        {
            ClaimExposure();
        }

        if (!Engine_PostFxParams.Enabled ||
            !Refii.Game.GameWorld.ShouldRunRenderEffects(
                Refii.Game.GameWorld.HasActiveWorld,
                Refii.Game.GameWorld.CoverHeld,
                Refii.Game.GameWorld.ReadyForWarmupAndSettle,
                Refii.Game.GameWorld.SettleFrames,
                requiredSettleFrames: RequiredSettleFrames))
        {
            WriteDisabledMaterialExposure();
            return;
        }

        uint views = buffers.GetViewCount();
        if (views == 0 || !ColourLayerUsable(buffers))
        {
            WriteDisabledMaterialExposure();
            return;
        }

        _materialDisabledWritten = false;
        ++_frameIndex;
        float dt = Elapsed();
        Engine_PostFxParams.Snapshot(_derived, View);
        EnsureTargets(size);
        if (Refii.Core.Engine_RdHealth.IsDeviceLost || !_quarter.IsValid)
        {
            WriteDisabledMaterialExposure();
            return;
        }
        Engine_PostFxSunSources.Snapshot(out Engine_PostFxSunSources.Sources sun);

        bool ultraLowPost = Engine_PostFxParams.IsUltraLowPost;
        bool bloomOn = Engine_PostFxParams.Bloom && !ultraLowPost;
        bool raysOn = ShouldRunRaysPass(
            Engine_PostFxParams.Rays,
            ultraLowPost,
            ClassicPost,
            bloomOn,
            Engine_PostFxParams.SunShafts);
        bool dofOn = !ultraLowPost && Engine_PostFxParams.DofAllowed && (_derived.DofNearBlur > 0.0f || _derived.DofFarBlur > 0.0f);
        bool snap = _firstFrame || _historyResetSeen != _historyResetGeneration;
        bool meterThisFrame = ClassicPost || snap || (ultraLowPost ? (_frameIndex & 3) == 0 : (_frameIndex & 1) == 0);
        _meterDt = MathF.Min(_meterDt + dt, 0.5f);
        float reduceDt = meterThisFrame ? _meterDt : dt;
        if (meterThisFrame)
        {
            _meterDt = 0.0f;
        }

        RenderSceneData? sceneData = renderData.GetRenderSceneData();
        Basis camBasis = Basis.Identity;
        Vector3 camOrigin = Vector3.Zero;
        Projection camProjection = Projection.Identity;
        if (sceneData is not null)
        {
            Transform3D camTransform = sceneData.GetCamTransform();
            camBasis = camTransform.Basis;
            camOrigin = camTransform.Origin;
            camProjection = sceneData.GetCamProjection();
        }

        // `Render_LitMaterialSubmit` takes the SaturationMask variant only when the theme states a
        // masked pair (|SaturationMasked| or |BrightnessMasked| over 0.01, 0x821e5e60).
        _maskWanted = _satMask is not null && Refii.Entities.Engine_EntityAppearance.MaskedCount > 0 &&
            Engine_PostFxParams.RequiresSaturationMask(_derived.SaturationMasked, _derived.BrightnessMasked);
        Projection camInvProjection = UpdateParams(
            reduceDt, sun.SunDirection, camBasis, camProjection, bloomOn, raysOn, dofOn);
        _frameProjection = camProjection;
        _frameDof = dofOn;
        if (meterThisFrame)
        {
            Reduce();
            _rd.BufferClear(_histogramBuffer, 0, HistogramBytes);
        }

        bool staged = _colourRoute == Engine_PostFxModel.ColourRoute.Staged;
        if (staged && !_staging.IsValid)
        {
            _staging = CreateTexture(size.X, size.Y, RenderingDevice.DataFormat.R16G16B16A16Sfloat, readable: true);
            if (!_staging.IsValid)
            {
                WriteDisabledMaterialExposure();
                return;
            }
        }

        for (uint view = 0; view < views; view++)
        {
            bool foldRaysInComposite = false;
            Rid sceneColour = buffers.GetColorLayer(view, false);
            Rid colour = sceneColour;
            if (staged)
            {
                Rid msaaColour = buffers.GetColorLayer(view, true);
                if (!msaaColour.IsValid) continue;
                _rd.TextureResolveMultisample(msaaColour, _staging);
                colour = _staging;
            }

            Rid depth = buffers.GetDepthLayer(view, false);
            if (!colour.IsValid || !depth.IsValid) continue;
            Projection projection = sceneData is not null ? sceneData.GetViewProjection(view) : camProjection;
            Projection invProjection = view == 0 && projection == camProjection
                ? camInvProjection
                : projection.Inverse();
            bool sunOnScreen = TrySunScreenUv(
                sun.SunDirection, camBasis, projection, out Vector2 sunUv);

            // Upload volumetric shaft & halo SSBOs before opening any compute list so
            // BufferUpdate never breaks the Vulkan compute batch mid-frame.
            int shaftLightCount = 0;
            int shaftMistCount = 0;
            int shaftCapsuleCount = 0;
            Rid shaftShadowAtlas = default;
            float shaftPx = 0f;
            float shaftPy = 0f;
            Vector3 shaftForward = Vector3.Zero;
            Vector3 shaftRight = Vector3.Zero;
            Vector3 shaftUp = Vector3.Zero;
            bool runShafts = !ultraLowPost && !Refii.Core.Engine_RendererMode.ClassicActive &&
                PrepareVolumetricShafts(
                    depth,
                    camBasis,
                    camOrigin,
                    projection,
                    in invProjection,
                    out shaftLightCount,
                    out shaftMistCount,
                    out shaftCapsuleCount,
                    out shaftShadowAtlas,
                    out shaftPx,
                    out shaftPy,
                    out shaftForward,
                    out shaftRight,
                    out shaftUp);
            if (!runShafts)
            {
                _shaftHistoryValid = false;
            }

            int midLightCount = 0;
            int midCapsuleCount = 0;
            Rid midShadowAtlas = default;
            float midPx = 0f;
            float midPy = 0f;
            Vector3 midForward = Vector3.Zero;
            Vector3 midRight = Vector3.Zero;
            Vector3 midUp = Vector3.Zero;
            bool runMidShafts = !ultraLowPost && !Refii.Core.Engine_RendererMode.ClassicActive &&
                PrepareMidVolumetricShafts(
                    camBasis,
                    camOrigin,
                    projection,
                    in invProjection,
                    out midLightCount,
                    out midCapsuleCount,
                    out midShadowAtlas,
                    out midPx,
                    out midPy,
                    out midForward,
                    out midRight,
                    out midUp);
            if (!runMidShafts)
            {
                _midShaftHistoryValid = false;
            }

            int farLightCount = 0;
            int farMidLightCount = 0;
            int farMistCount = 0;
            Rid farShadowAtlas = default;
            float farPx = 0f;
            float farPy = 0f;
            Vector3 farForward = Vector3.Zero;
            Vector3 farRight = Vector3.Zero;
            Vector3 farUp = Vector3.Zero;
            bool runFarShafts = !ultraLowPost && !Refii.Core.Engine_RendererMode.ClassicActive &&
                PrepareFarVolumetricShafts(
                    camBasis,
                    camOrigin,
                    projection,
                    in invProjection,
                    out farLightCount,
                    out farMidLightCount,
                    out farMistCount,
                    out farShadowAtlas,
                    out farPx,
                    out farPy,
                    out farForward,
                    out farRight,
                    out farUp);
            if (!runFarShafts)
            {
                _farShaftHistoryValid = false;
            }

            Rid haloSpriteArray = default;
            int haloCount = 0;
            float haloPx = 0f;
            float haloPy = 0f;
            bool runHalo = bloomOn && PrepareHaloLayer(
                camBasis,
                camOrigin,
                projection,
                out haloSpriteArray,
                out haloCount,
                out haloPx,
                out haloPy);
            bool dofReady = dofOn && EnsureDofTargets();

            // The targeting highlight joins first. `sub_821B6B70` is slot 4 of the "Outline
            // Layer" (vtable 0x82001F74, installed by the main-scene pass `sub_82A860B8` at
            // 0x82a86af4), so it composites into the HDR scene target itself — ahead of bloom's
            // downscale and the tonemap, and ahead of the additive layer, which the guest only
            // adds in those two reads. Its blend is not an add, so that order shows. The
            // guest's own sequence is the silhouette into a half-res buffer, the two bleed passes
            // (0x82197c98, 0x82197cac), then the outline composite in `sub_821B6B70`. Nothing
            // runs when nothing is targeted or every target is off screen, which is the guest
            // bailing on an empty list or an empty rect union at 0x82197ba8 / 0x82197bb4.
            if (_highlightPipeline.IsValid &&
                _highlightPrepPipeline.IsValid &&
                _highlightCompositePipeline.IsValid &&
                Refii.Entities.Engine_EntityHighlightLayer.TrySnapshot(
                    View, _rd, out Rid layer, out float scale, _highlightTargets) &&
                HighlightLayerLive(layer) &&
                EnsureGlow(layer) &&
                HighlightTargets(camBasis, camOrigin, projection))
            {
                HighlightScissorRects scissor = ComputeHighlightScissorRects(
                    _highlightUnionU0,
                    _highlightUnionV0,
                    _highlightUnionU1,
                    _highlightUnionV1,
                    _glowSize,
                    size);
                if (scissor.CompSize.X > 0 && scissor.CompSize.Y > 0)
                {
                    BeginBatch();
                    HighlightPrep(layer, depth, invProjection, scissor.PrepOrigin, scissor.PrepSize);
                    HighlightBlur(_glowHSet, _glow[0], _glow[1], new Vector2I(1, 0), scale, scissor.BlurHOrigin, scissor.BlurHSize);
                    HighlightBlur(_glowVSet, _glow[1], _glow[0], new Vector2I(0, 1), scale, scissor.BlurVOrigin, scissor.BlurVSize);
                    HighlightComposite(colour, depth, layer, size, invProjection, scissor.CompOrigin, scissor.CompSize);
                }
            }

            // The additive effects layer joins here, before anything reads the colour: the
            // guest's bucket-5 surface (off_8331AA14) is added to the scene in the bloom
            // downscale (0162) and in the tonemap (0509) — one sum, consumed by both, which
            // adding it into the colour buffer once reproduces for the whole chain.
            if (Refii.Fx.Engine_FxAdditiveLayer.TrySnapshot(View, _rd, out Rid additive) &&
                AdditiveLayerLive(additive))
            {
                BeginBatch();
                AddLayer(colour, size, additive);
            }

            if (runShafts || runMidShafts || runFarShafts)
            {
                BeginBatch();
                int nearSlot = 0;
                int midSlot = 0;
                int farSlot = 0;
                if (runShafts)
                {
                    nearSlot = DispatchVolumetricShaftsPass(
                        depth,
                        size,
                        camOrigin,
                        shaftLightCount,
                        shaftMistCount,
                        shaftCapsuleCount,
                        shaftShadowAtlas,
                        shaftPx,
                        shaftPy,
                        shaftForward,
                        shaftRight,
                        shaftUp);
                }
                if (runMidShafts)
                {
                    midSlot = DispatchMidVolumetricShaftsPass(
                        depth,
                        size,
                        camOrigin,
                        midLightCount,
                        midCapsuleCount,
                        midShadowAtlas,
                        midPx,
                        midPy,
                        midForward,
                        midRight,
                        midUp);
                }
                if (runFarShafts)
                {
                    farSlot = DispatchFarVolumetricShaftsPass(
                        depth,
                        size,
                        camOrigin,
                        farLightCount,
                        farMidLightCount,
                        farMistCount,
                        farShadowAtlas,
                        farPx,
                        farPy,
                        farForward,
                        farRight,
                        farUp);
                }

                float usePx = runShafts ? shaftPx : (runMidShafts ? midPx : farPx);
                float usePy = runShafts ? shaftPy : (runMidShafts ? midPy : farPy);
                DispatchVolumetricUpsample(
                    colour,
                    depth,
                    size,
                    in invProjection,
                    usePx,
                    usePy,
                    runShafts,
                    nearSlot,
                    runMidShafts,
                    midSlot,
                    runFarShafts,
                    farSlot);
            }

            if (meterThisFrame || bloomOn || dofOn || raysOn)
            {
                BeginBatch();
                Downscale4(colour, size);
            }

            // THE RAYS ARE A RADIAL BLUR OF THE SUN LAYER — not of the scene, and not of a
            // synthesized beams billboard. Decoded from the frame segment (sub_821CB750): the
            // guest draws the depth-tested sun/moon discs into their own half-res [0,1] UNORM
            // layer (off_8331A9A8), DOWNSCALE2Xes it and runs RADIALBLUR on it TWICE, and that
            // buffer feeds the bright pass. SunLayer is the layer's content with the guest's
            // own per-pixel Z test, so a hill in front of the sun kills the rays exactly as
            // far as it covers.
            // Under classic the layer holds what the title draws there, the SUN BEAMS (PS 0121,
            // `sub_821CB750` 0x821CB958), and the glow layer takes the moon bloom and the sun disc
            // (Engine_ClassicSkyLayers).
            bool classicSky = Refii.Models.Engine_ClassicMaterial.Active && Engine_ClassicSkyLayers.Snapshot(_skyFrame);
            if (Refii.Models.Engine_ClassicMaterial.Active)
            {
                EndBatch();
                ClearRaysIfDirty();
                if (classicSky && raysOn && ClassicBeams(depth, camBasis, camOrigin, projection, out Vector2 beamsUv))
                {
                    _raysZeroCleared = false;
                    Radial(0, beamsUv);
                    Radial(1, beamsUv);
                }
            }
            else if (raysOn && sunOnScreen && SunLayerTexture(in sun) is var discRd && discRd.IsValid)
            {
                _raysZeroCleared = false;
                BeginBatch();
                SunLayer(depth, sunUv, sun, discRd, camBasis, camOrigin, projection);
                Radial(0, sunUv);
                Radial(1, sunUv);
                if (Engine_PostFxParams.SunShafts > 0.0f)
                {
                    if (ShouldFoldSunShaftsIntoComposite(ClassicPost, dofReady, Engine_PostFxParams.SunShafts))
                    {
                        foldRaysInComposite = true;
                    }
                    else
                    {
                        AddLayer(colour, size, _rays[0], _shaftAddSet, 1.0f, ShaftLayerSpace);
                    }
                }
            }
            else
            {
                ClearRaysIfDirty();
            }

            // The GLOW LAYER: every stated halo, rasterised with the scene depth in hand. Its
            // only consumer is the brightcut (the guest's off_8331A9CC feeds nothing else), so
            // with bloom off it need not exist at all.
            if (runHalo)
            {
                BeginBatch();
                DispatchHaloLayer(depth, camBasis, camOrigin, in invProjection, haloSpriteArray, haloCount, haloPx, haloPy);
            }
            else
            {
                ClearOcclIfDirty();
            }
            if (Refii.Models.Engine_ClassicMaterial.Active)
            {
                EndBatch();
                ClassicDecals(depth, camBasis, camOrigin, projection);
                _occlZeroCleared = false;
            }
            if (classicSky)
            {
                // Drawn even with bloom off: the sun disc's and moon bloom's pixels are the
                // glares' occlusion queries.
                EndBatch();
                ClassicGlow(depth, camBasis, camOrigin, projection);
                _occlZeroCleared = false;
            }

            if (bloomOn)
            {
                _bloomZeroCleared = false;
                BeginBatch();
                Brightcut();
                Gauss(_gaussBloomHSet, _bloom[0], _bloom[1], new Vector2I(1, 0), _bloomWeightsH);
                Gauss(_gaussBloomVSet, _bloom[1], _bloom[0], new Vector2I(0, 1), _bloomWeightsV);
            }
            else
            {
                ClearBloomIfDirty();
            }

            if (dofReady)
            {
                BeginBatch();
                if (!ClassicPost)
                {
                    DofDownscale(colour, depth, size, invProjection);
                }
                Gauss(_gaussDofHSet, _quarter, _dof[0], new Vector2I(1, 0), _dofWeightsH);
                Gauss(_gaussDofVSet, _dof[0], _dof[1], new Vector2I(0, 1), _dofWeightsV);
            }

            if (_maskWanted)
            {
                EndBatch();
                Rid stencilDepth = buffers.GetMsaa3D() != RenderingServer.ViewportMsaa.Disabled
                    ? buffers.GetDepthLayer(view, true)
                    : depth;
                if (!_satMask!.Build(stencilDepth))
                {
                    Clear(_satMask.Texture);
                }
            }

            BeginBatch();
            Composite(colour, depth, size, invProjection, foldRaysInComposite);
            if (meterThisFrame)
            {
                Histogram();
            }
            if (_trapRatio > 0f && view == 0)
            {
                TrapCapture(colour, size);
            }

            EndBatch();
            if (staged)
            {
                _rd.TextureCopy(
                    _staging, sceneColour, Vector3.Zero, Vector3.Zero,
                    new Vector3(size.X, size.Y, 1), 0, 0, 0, 0);
            }
        }

        _firstFrame = false;
        _historyResetSeen = _historyResetGeneration;
        if (meterThisFrame)
        {
            _histogramValid = true;
        }

        if (_trapRatio > 0f)
        {
            TrapPoll();
        }

        if (_dumpPeriod > 0 && _frameIndex % _dumpPeriod == 0)
        {
            Dump(size, dt);
        }
    }

    /// <summary>Caches actual image routes and bounds fallback logging across buffer replacements.</summary>
    /// <remarks>Both scene and MSAA RID identities participate in the cache. Mobile attachments
    /// without storage or a valid resolve/copy-back path keep neutral exposure. Missing images
    /// must never trigger native format queries or reuse a previously permitted route.</remarks>
    internal sealed class ColourLayerContract
    {
        private ulong _colourId;
        private ulong _msaaId;
        private bool _haveColour;
        private Engine_PostFxModel.ColourRoute _route = Engine_PostFxModel.ColourRoute.Unusable;
        private bool _reportedRefusal;

        /// <summary>Returns dispatch permission for a cached non-MSAA image.</summary>
        /// <param name="colourId">Renderer RID identity, or zero for no image.</param>
        /// <param name="usable">Whether the cached route allows dispatch.</param>
        /// <returns>True when inspection is unnecessary.</returns>
        internal bool TryGet(ulong colourId, out bool usable)
        {
            bool cached = TryGetRoute(colourId, 0, out var route);
            usable = route != Engine_PostFxModel.ColourRoute.Unusable;
            return cached;
        }

        /// <summary>Returns a cached route for both renderer images, explicitly refusing an absent scene image.</summary>
        /// <param name="colourId">Scene image identity, or zero when absent.</param>
        /// <param name="msaaId">Multisampled image identity, or zero when absent/disabled.</param>
        /// <param name="route">The cached route, or Unusable when absent or not cached.</param>
        /// <returns>True when no native inspection is needed.</returns>
        internal bool TryGetRoute(ulong colourId, ulong msaaId, out Engine_PostFxModel.ColourRoute route)
        {
            route = Engine_PostFxModel.ColourRoute.Unusable;
            if (colourId == 0) return true;
            if (!_haveColour || _colourId != colourId || _msaaId != msaaId) return false;
            route = _route;
            return true;
        }

        /// <summary>Records actual format/usage flags and requests at most one refusal diagnostic per lifetime.</summary>
        /// <param name="colourId">Scene image identity.</param>
        /// <param name="format">Actual scene image format.</param>
        /// <param name="usage">Actual scene image creation usage.</param>
        /// <param name="msaaUsage">Actual MSAA usage, or null without a valid source.</param>
        /// <param name="msaaId">MSAA source identity, or zero without a valid source.</param>
        /// <returns>The route and bounded diagnostic request.</returns>
        internal ColourLayerDecision Inspect(ulong colourId, RenderingDevice.DataFormat format,
            RenderingDevice.TextureUsageBits usage, RenderingDevice.TextureUsageBits? msaaUsage = null,
            ulong msaaId = 0)
        {
            if (colourId == 0) return new(Engine_PostFxModel.ColourRoute.Unusable, false);
            _colourId = colourId;
            _msaaId = msaaId;
            _haveColour = true;
            _route = Engine_PostFxModel.ChooseColourRoute(format, usage, msaaId != 0 ? msaaUsage : null);
            bool report = _route == Engine_PostFxModel.ColourRoute.Unusable && !_reportedRefusal;
            _reportedRefusal |= report;
            return new(_route, report);
        }
    }

    /// <summary>Checks direct/staged scene-color eligibility before allocating compute targets.</summary>
    /// <param name="buffers">Current scene and MSAA images.</param>
    /// <returns>Whether dispatch is permitted; otherwise the callback writes neutral exposure.</returns>
    private bool ColourLayerUsable(RenderSceneBuffersRD buffers)
    {
        Rid colour = buffers.GetColorLayer(0, false);
        Rid msaa = colour.IsValid && buffers.GetMsaa3D() != RenderingServer.ViewportMsaa.Disabled
            ? buffers.GetColorLayer(0, true) : default;
        if (_colourContract.TryGetRoute(colour.Id, msaa.Id, out var cached))
        {
            _colourRoute = cached;
            PublishRoute();
            return cached != Engine_PostFxModel.ColourRoute.Unusable;
        }

        RDTextureFormat image = _rd!.TextureGetFormat(colour);
        RenderingDevice.TextureUsageBits? msaaUsage = msaa.IsValid
            ? _rd.TextureGetFormat(msaa).UsageBits : null;
        ColourLayerDecision decision = _colourContract.Inspect(
            colour.Id, image.Format, image.UsageBits, msaaUsage, msaa.Id);
        _colourRoute = decision.Route;
        PublishRoute();
        // Buffer replacements can change dimensions; staging belongs only to those images.
        Free(ref _staging);
        if (decision.ReportRefusal)
            GD.Print($"[postfx] colour layer is {image.Format}, usage {image.UsageBits}; " +
                "no storage or MSAA resolve/copy-back route; using neutral exposure");
        return decision.Usable;
    }

    private bool PrepareVolumetricShafts(
        Rid depth,
        Basis camBasis,
        Vector3 camOrigin,
        Projection projection,
        in Projection inverse,
        out int lightCount,
        out int mistCount,
        out int capsuleCount,
        out Rid shadowAtlas,
        out float px,
        out float py,
        out Vector3 forward,
        out Vector3 right,
        out Vector3 up)
    {
        lightCount = 0;
        mistCount = 0;
        capsuleCount = 0;
        shadowAtlas = default;
        px = 0f;
        py = 0f;
        forward = Vector3.Zero;
        right = Vector3.Zero;
        up = Vector3.Zero;

        long frame = Engine.GetFramesDrawn();
        if (_shaftFrame < 0 || frame - _shaftFrame > 1)
        {
            _shaftHistoryValid = false;
        }

        _shaftFrame = frame;
        if (Engine_PostFxParams.VolumetricShaftScale <= 1e-4f ||
            !_volShaftsPipeline.IsValid || !_volUpsamplePipeline.IsValid ||
            !Engine_VolumetricLightShafts.TrySnapshot(
                _shaftLightScratch,
                out lightCount,
                _shaftMistScratch,
                out mistCount,
                _shaftCapsuleScratch,
                out capsuleCount,
                out Vector3 medScattering,
                out float medExtinction,
                out float medAnisotropy,
                out float fogStart) ||
            !EnsureShaftTargets())
        {
            return false;
        }

        px = MathF.Abs(projection.X.X);
        py = MathF.Abs(projection.Y.Y);
        if (px <= 1e-8f || py <= 1e-8f)
        {
            return false;
        }

        RenderingDevice rd = _rd!;
        shadowAtlas = Engine_LevelShadowMaps.ActiveAtlasRdRid;
        int atlasRes = Engine_LevelShadowMaps.ActiveAtlasSize;
        if (!shadowAtlas.IsValid || !rd.TextureIsValid(shadowAtlas))
        {
            shadowAtlas = _shadowFallbackArray;
            atlasRes = 4;
        }

        forward = (-camBasis.Z).Normalized();
        right = camBasis.X.Normalized();
        up = camBasis.Y.Normalized();
        float invAtlasSize = 1.0f / Math.Max(atlasRes, 1);

        float[] s = _shaftScratch;
        int activeBytes = WriteShaftBuffer(
            s,
            camOrigin,
            forward,
            right,
            up,
            px,
            py,
            fogStart,
            medExtinction,
            medScattering,
            medAnisotropy,
            _prevShaftCamOrigin,
            _shaftHistoryValid,
            _prevShaftForward,
            _prevShaftPx,
            _prevShaftRight,
            _prevShaftPy,
            _prevShaftUp,
            invAtlasSize,
            in inverse,
            _shaftLightScratch.AsSpan(0, lightCount),
            _shaftMistScratch.AsSpan(0, mistCount),
            _shaftCapsuleScratch.AsSpan(0, capsuleCount),
            ShaftBufferBytes);

        System.Buffer.BlockCopy(s, 0, _shaftBytes, 0, activeBytes);
        EndBatch();
        rd.BufferUpdate(_shaftBuffer, 0, (uint)activeBytes, _shaftBytes.AsSpan(0, activeBytes));
        return true;
    }

    private static int WriteShaftBuffer(
        float[] s,
        Vector3 camOrigin,
        Vector3 forward,
        Vector3 right,
        Vector3 up,
        float px,
        float py,
        float fogStart,
        float medExtinction,
        Vector3 medScattering,
        float medAnisotropy,
        Vector3 prevCamOrigin,
        bool historyValid,
        Vector3 prevForward,
        float prevPx,
        Vector3 prevRight,
        float prevPy,
        Vector3 prevUp,
        float invAtlasSize,
        in Projection inverse,
        ReadOnlySpan<Engine_VolumetricLightShafts.ShaftLightInput> lights,
        ReadOnlySpan<Engine_VolumetricLightShafts.MistVolumeSnapshot> mists,
        ReadOnlySpan<Engine_VolumetricLightShafts.VolumetricCapsule> capsules,
        int maxBufferBytes)
    {
        Set(s, 0, camOrigin.X, camOrigin.Y, camOrigin.Z, fogStart);
        Set(s, 1, forward.X, forward.Y, forward.Z, px);
        Set(s, 2, right.X, right.Y, right.Z, py);
        Set(s, 3, up.X, up.Y, up.Z, medExtinction);
        Set(s, 4, medScattering.X, medScattering.Y, medScattering.Z, medAnisotropy);
        Set(s, 5, prevCamOrigin.X, prevCamOrigin.Y, prevCamOrigin.Z, historyValid ? 1.0f : 0.0f);
        Set(s, 6, prevForward.X, prevForward.Y, prevForward.Z, prevPx);
        Set(s, 7, prevRight.X, prevRight.Y, prevRight.Z, prevPy);
        Set(s, 8, prevUp.X, prevUp.Y, prevUp.Z, invAtlasSize);
        Set(s, 9, inverse.Z.Z, inverse.W.Z, inverse.Z.W, inverse.W.W);

        const int baseLights = 10;
        for (int i = 0; i < lights.Length; i++)
        {
            ref readonly Engine_VolumetricLightShafts.ShaftLightInput l = ref lights[i];
            float fluxScale = l.Energy * l.FogEnergyScale;
            float nodeRange = MathF.Max(l.NodeRange, 0.01f);
            float statedRange = MathF.Max(l.StatedRange, 0.01f);
            float invStatedR2 = 1.0f / (statedRange * statedRange);
            int slot = baseLights + (i * 5);
            Set(s, slot + 0, l.Position.X, l.Position.Y, l.Position.Z, nodeRange);
            Set(s, slot + 1,
                l.LinearColor.X * fluxScale,
                l.LinearColor.Y * fluxScale,
                l.LinearColor.Z * fluxScale,
                l.SpotCosHalfAngle);
            Set(s, slot + 2, l.AtlasRect.X, l.AtlasRect.Y, l.AtlasRect.Z, l.AtlasRect.W);
            Set(s, slot + 3, l.SpotDir.X, l.SpotDir.Y, l.SpotDir.Z, MathF.Max(l.SoftCoreRadius, 0.0f));
            Set(s, slot + 4,
                l.IndoorFromOutside ? 1.0f : 0.0f,
                l.CasterMask & 0xFFFFu,
                l.CasterMask >> 16,
                invStatedR2);
        }

        const int baseMists = 330;
        for (int m = 0; m < mists.Length; m++)
        {
            ref readonly Engine_VolumetricLightShafts.MistVolumeSnapshot mv = ref mists[m];
            int slot = baseMists + (m * 4);
            Set(s, slot + 0, mv.Min.X, mv.Min.Y, mv.Min.Z, mv.Extinction);
            Set(s, slot + 1, mv.Max.X, mv.Max.Y, mv.Max.Z, mv.Flatten);
            Set(s, slot + 2, mv.LinearAlbedo.X, mv.LinearAlbedo.Y, mv.LinearAlbedo.Z, 0.0f);
            Set(s, slot + 3,
                mv.NoiseScaleOffset.X,
                mv.NoiseScaleOffset.Y,
                mv.NoiseScaleOffset.Z,
                mv.NoiseScaleOffset.W);
        }

        const int baseCapsules = 394;
        for (int c = 0; c < capsules.Length; c++)
        {
            ref readonly Engine_VolumetricLightShafts.VolumetricCapsule cap = ref capsules[c];
            int slot = baseCapsules + (c * 2);
            Set(s, slot + 0, cap.SegA.X, cap.SegA.Y, cap.SegA.Z, cap.Radius);
            Set(s, slot + 1, cap.SegB.X, cap.SegB.Y, cap.SegB.Z, cap.Feather);
        }

        int activeVec4s = capsules.Length > 0
            ? baseCapsules + (capsules.Length * 2)
            : (mists.Length > 0 ? baseMists + (mists.Length * 4) : baseLights + (lights.Length * 5));
        return Math.Clamp(activeVec4s * 16, 160, maxBufferBytes);
    }

    private int DispatchVolumetricShaftsPass(
        Rid depth,
        Vector2I size,
        Vector3 camOrigin,
        int lightCount,
        int mistCount,
        int capsuleCount,
        Rid shadowAtlas,
        float px,
        float py,
        Vector3 forward,
        Vector3 right,
        Vector3 up)
    {
        RenderingDevice rd = _rd!;

        int currIdx = _shaftPingPong & 1;
        int prevIdx = 1 - currIdx;
        _shaftPingPong ^= 1;

        KeyedSet shaftSet = _volShaftsSets[currIdx];
        if (!shaftSet.Matches(rd, depth, shadowAtlas, _mistNoiseTex))
        {
            shaftSet.Replace(rd, depth, shadowAtlas, _mistNoiseTex, _volShaftsShader, new[]
            {
                Sampler(_nearestSampler, depth, 0),
                Sampler(_nearestSampler, shadowAtlas, 1),
                Sampler(_linearSampler, _shaftHalf[prevIdx], 2),
                Sampler(_nearestSampler, _shaftDepthHalf[prevIdx], 3),
                Image(_shaftHalf[currIdx], 4),
                Image(_shaftDepthHalf[currIdx], 5),
                Buffer(_shaftBuffer, 6),
                Sampler(_linearRepeatSampler, _mistNoiseTex, 7),
            });
        }

        Vector3 mistAmbient = Engine_VolumetricLightShafts.MistAmbientColor;
        Span<byte> pushShaft = _pushShafts;
        BitConverter.TryWriteBytes(pushShaft.Slice(0, 4), _halfSize.X);
        BitConverter.TryWriteBytes(pushShaft.Slice(4, 4), _halfSize.Y);
        BitConverter.TryWriteBytes(pushShaft.Slice(8, 4), size.X);
        BitConverter.TryWriteBytes(pushShaft.Slice(12, 4), size.Y);
        BitConverter.TryWriteBytes(pushShaft.Slice(16, 4), lightCount);
        BitConverter.TryWriteBytes(pushShaft.Slice(20, 4), mistCount);
        BitConverter.TryWriteBytes(pushShaft.Slice(24, 4), capsuleCount);
        BitConverter.TryWriteBytes(pushShaft.Slice(28, 4), (int)(_frameIndex & 0x7FFFFFFF));
        BitConverter.TryWriteBytes(pushShaft.Slice(32, 4), Engine_PostFxParams.VolumetricShaftScale);
        BitConverter.TryWriteBytes(pushShaft.Slice(36, 4), _shaftQuality.NearRaySteps);
        BitConverter.TryWriteBytes(pushShaft.Slice(40, 4), _shaftQuality.StaticTemporalAlpha);
        BitConverter.TryWriteBytes(pushShaft.Slice(44, 4), _shaftQuality.DynamicTemporalAlpha);
        BitConverter.TryWriteBytes(pushShaft.Slice(48, 4), _shaftQuality.ShadowSoftness);
        BitConverter.TryWriteBytes(pushShaft.Slice(52, 4), mistAmbient.X);
        BitConverter.TryWriteBytes(pushShaft.Slice(56, 4), mistAmbient.Y);
        BitConverter.TryWriteBytes(pushShaft.Slice(60, 4), mistAmbient.Z);

        Dispatch(
            _volShaftsPipeline,
            shaftSet.Set,
            _pushShafts,
            (_halfSize.X + 7) / 8,
            (_halfSize.Y + 7) / 8);

        _prevShaftCamOrigin = camOrigin;
        _prevShaftForward = forward;
        _prevShaftRight = right;
        _prevShaftUp = up;
        _prevShaftPx = px;
        _prevShaftPy = py;
        _shaftHistoryValid = true;
        return currIdx;
    }

    private bool PrepareMidVolumetricShafts(
        Basis camBasis,
        Vector3 camOrigin,
        Projection projection,
        in Projection inverse,
        out int midLightCount,
        out int midCapsuleCount,
        out Rid shadowAtlas,
        out float px,
        out float py,
        out Vector3 forward,
        out Vector3 right,
        out Vector3 up)
    {
        midLightCount = 0;
        midCapsuleCount = 0;
        shadowAtlas = default;
        px = 0f;
        py = 0f;
        forward = Vector3.Zero;
        right = Vector3.Zero;
        up = Vector3.Zero;

        long frame = Engine.GetFramesDrawn();
        if (_midShaftFrame < 0 || frame - _midShaftFrame > 1)
        {
            _midShaftHistoryValid = false;
        }

        _midShaftFrame = frame;
        if (!_shaftQuality.UseHalfResMid ||
            Engine_PostFxParams.VolumetricShaftScale <= 1e-4f ||
            !_volShaftsPipeline.IsValid || !_volUpsamplePipeline.IsValid ||
            !Engine_VolumetricLightShafts.TrySnapshotMid(
                _midLightScratch,
                out midLightCount,
                _midCapsuleScratch,
                out midCapsuleCount,
                out float midMaxRange,
                out Vector3 medScattering,
                out float medExtinction,
                out float medAnisotropy,
                out float fogStart) ||
            !EnsureMidShaftTargets())
        {
            return false;
        }

        px = MathF.Abs(projection.X.X);
        py = MathF.Abs(projection.Y.Y);
        if (px <= 1e-8f || py <= 1e-8f)
        {
            return false;
        }

        _midMaxRangeCached = midMaxRange;
        RenderingDevice rd = _rd!;
        shadowAtlas = Engine_LevelShadowMaps.ActiveAtlasRdRid;
        int atlasRes = Engine_LevelShadowMaps.ActiveAtlasSize;
        if (!shadowAtlas.IsValid || !rd.TextureIsValid(shadowAtlas))
        {
            shadowAtlas = _shadowFallbackArray;
            atlasRes = 4;
        }

        forward = (-camBasis.Z).Normalized();
        right = camBasis.X.Normalized();
        up = camBasis.Y.Normalized();
        float invAtlasSize = 1.0f / Math.Max(atlasRes, 1);

        float[] s = _midScratch;
        int activeBytes = WriteShaftBuffer(
            s,
            camOrigin,
            forward,
            right,
            up,
            px,
            py,
            fogStart,
            medExtinction,
            medScattering,
            medAnisotropy,
            _prevMidCamOrigin,
            _midShaftHistoryValid,
            _prevMidForward,
            _prevMidPx,
            _prevMidRight,
            _prevMidPy,
            _prevMidUp,
            invAtlasSize,
            in inverse,
            _midLightScratch.AsSpan(0, midLightCount),
            ReadOnlySpan<Engine_VolumetricLightShafts.MistVolumeSnapshot>.Empty,
            _midCapsuleScratch.AsSpan(0, midCapsuleCount),
            MidBufferBytes);

        System.Buffer.BlockCopy(s, 0, _midBytes, 0, activeBytes);
        EndBatch();
        rd.BufferUpdate(_midBuffer, 0, (uint)activeBytes, _midBytes.AsSpan(0, activeBytes));
        return true;
    }

    private int DispatchMidVolumetricShaftsPass(
        Rid depth,
        Vector2I size,
        Vector3 camOrigin,
        int midLightCount,
        int midCapsuleCount,
        Rid shadowAtlas,
        float px,
        float py,
        Vector3 forward,
        Vector3 right,
        Vector3 up)
    {
        RenderingDevice rd = _rd!;

        int currIdx = _midShaftPingPong & 1;
        int prevIdx = 1 - currIdx;
        _midShaftPingPong ^= 1;

        KeyedSet midSet = _volMidSets[currIdx];
        if (!midSet.Matches(rd, depth, shadowAtlas, _mistNoiseTex))
        {
            midSet.Replace(rd, depth, shadowAtlas, _mistNoiseTex, _volShaftsShader, new[]
            {
                Sampler(_nearestSampler, depth, 0),
                Sampler(_nearestSampler, shadowAtlas, 1),
                Sampler(_linearSampler, _midShaftHalf[prevIdx], 2),
                Sampler(_nearestSampler, _midShaftDepthHalf[prevIdx], 3),
                Image(_midShaftHalf[currIdx], 4),
                Image(_midShaftDepthHalf[currIdx], 5),
                Buffer(_midBuffer, 6),
                Sampler(_linearRepeatSampler, _mistNoiseTex, 7),
            });
        }

        Vector3 mistAmbient = Engine_VolumetricLightShafts.MistAmbientColor;
        Span<byte> pushMid = _pushShafts;
        BitConverter.TryWriteBytes(pushMid.Slice(0, 4), _midSize.X);
        BitConverter.TryWriteBytes(pushMid.Slice(4, 4), _midSize.Y);
        BitConverter.TryWriteBytes(pushMid.Slice(8, 4), size.X);
        BitConverter.TryWriteBytes(pushMid.Slice(12, 4), size.Y);
        BitConverter.TryWriteBytes(pushMid.Slice(16, 4), midLightCount);
        BitConverter.TryWriteBytes(pushMid.Slice(20, 4), 0);
        BitConverter.TryWriteBytes(pushMid.Slice(24, 4), midCapsuleCount);
        BitConverter.TryWriteBytes(pushMid.Slice(28, 4), (int)(_frameIndex & 0x7FFFFFFF));
        BitConverter.TryWriteBytes(pushMid.Slice(32, 4), Engine_PostFxParams.VolumetricShaftScale);
        BitConverter.TryWriteBytes(pushMid.Slice(36, 4), _shaftQuality.MidRaySteps);
        BitConverter.TryWriteBytes(pushMid.Slice(40, 4), _shaftQuality.StaticTemporalAlpha);
        BitConverter.TryWriteBytes(pushMid.Slice(44, 4), _shaftQuality.DynamicTemporalAlpha);
        BitConverter.TryWriteBytes(pushMid.Slice(48, 4), _shaftQuality.ShadowSoftness);
        BitConverter.TryWriteBytes(pushMid.Slice(52, 4), mistAmbient.X);
        BitConverter.TryWriteBytes(pushMid.Slice(56, 4), mistAmbient.Y);
        BitConverter.TryWriteBytes(pushMid.Slice(60, 4), mistAmbient.Z);

        Dispatch(
            _volShaftsPipeline,
            midSet.Set,
            _pushShafts,
            (_midSize.X + 7) / 8,
            (_midSize.Y + 7) / 8);

        _prevMidCamOrigin = camOrigin;
        _prevMidForward = forward;
        _prevMidRight = right;
        _prevMidUp = up;
        _prevMidPx = px;
        _prevMidPy = py;
        _midShaftHistoryValid = true;
        return currIdx;
    }

    private bool PrepareFarVolumetricShafts(
        Basis camBasis,
        Vector3 camOrigin,
        Projection projection,
        in Projection inverse,
        out int farLightCount,
        out int farMidLightCount,
        out int farMistCount,
        out Rid shadowAtlas,
        out float px,
        out float py,
        out Vector3 forward,
        out Vector3 right,
        out Vector3 up)
    {
        farLightCount = 0;
        farMidLightCount = 0;
        farMistCount = 0;
        shadowAtlas = default;
        px = 0f;
        py = 0f;
        forward = Vector3.Zero;
        right = Vector3.Zero;
        up = Vector3.Zero;

        long frame = Engine.GetFramesDrawn();
        if (_farShaftFrame < 0 || frame - _farShaftFrame > 1)
        {
            _farShaftHistoryValid = false;
        }

        _farShaftFrame = frame;
        if (Engine_PostFxParams.VolumetricShaftScale <= 1e-4f ||
            !_volFarPipeline.IsValid || !_volUpsamplePipeline.IsValid ||
            !Engine_VolumetricLightShafts.TrySnapshotFar(
                _farLightScratch,
                out farLightCount,
                out farMidLightCount,
                _farMistScratch,
                out farMistCount,
                out float farMaxRange,
                out Vector3 medScattering,
                out float medExtinction,
                out float medAnisotropy,
                out float fogStart) ||
            !EnsureFarShaftTargets())
        {
            return false;
        }

        px = MathF.Abs(projection.X.X);
        py = MathF.Abs(projection.Y.Y);
        if (px <= 1e-8f || py <= 1e-8f)
        {
            return false;
        }

        _farMaxRangeCached = farMaxRange;
        RenderingDevice rd = _rd!;
        shadowAtlas = Engine_LevelShadowMaps.ActiveAtlasRdRid;
        int atlasRes = Engine_LevelShadowMaps.ActiveAtlasSize;
        if (!shadowAtlas.IsValid || !rd.TextureIsValid(shadowAtlas))
        {
            shadowAtlas = _shadowFallbackArray;
            atlasRes = 4;
        }

        forward = (-camBasis.Z).Normalized();
        right = camBasis.X.Normalized();
        up = camBasis.Y.Normalized();
        float invAtlasSize = 1.0f / Math.Max(atlasRes, 1);

        float[] s = _farScratch;
        Set(s, 0, camOrigin.X, camOrigin.Y, camOrigin.Z, fogStart);
        Set(s, 1, forward.X, forward.Y, forward.Z, px);
        Set(s, 2, right.X, right.Y, right.Z, py);
        Set(s, 3, up.X, up.Y, up.Z, medExtinction);
        Set(s, 4, medScattering.X, medScattering.Y, medScattering.Z, medAnisotropy);
        Set(s, 5, _prevFarCamOrigin.X, _prevFarCamOrigin.Y, _prevFarCamOrigin.Z, _farShaftHistoryValid ? 1.0f : 0.0f);
        Set(s, 6, _prevFarForward.X, _prevFarForward.Y, _prevFarForward.Z, _prevFarPx);
        Set(s, 7, _prevFarRight.X, _prevFarRight.Y, _prevFarRight.Z, _prevFarPy);
        Set(s, 8, _prevFarUp.X, _prevFarUp.Y, _prevFarUp.Z, invAtlasSize);
        Set(s, 9, inverse.Z.Z, inverse.W.Z, inverse.Z.W, inverse.W.W);

        const int baseLights = 10;
        for (int i = 0; i < farLightCount; i++)
        {
            ref readonly Engine_VolumetricLightShafts.FarVolumetricLightGpu l = ref _farLightScratch[i];
            float fluxScale = l.Energy * l.FogEnergyScale;
            float nodeRange = MathF.Max(l.NodeRange, 0.01f);
            float statedRange = MathF.Max(l.StatedRange, 0.01f);
            float invStatedR2 = 1.0f / (statedRange * statedRange);
            int slot = baseLights + (i * 4);
            Set(s, slot + 0, l.Position.X, l.Position.Y, l.Position.Z, nodeRange);
            Set(s, slot + 1,
                l.LinearColor.X * fluxScale,
                l.LinearColor.Y * fluxScale,
                l.LinearColor.Z * fluxScale,
                l.SpotCosHalfAngle);
            Set(s, slot + 2, l.AtlasRect.X, l.AtlasRect.Y, l.AtlasRect.Z, l.AtlasRect.W);
            Set(s, slot + 3, l.SpotDir.X, l.SpotDir.Y, l.SpotDir.Z, invStatedR2);
        }

        const int baseMists = 10 + (Engine_VolumetricLightShafts.MaxFarLights * 4);
        for (int m = 0; m < farMistCount; m++)
        {
            ref readonly Engine_VolumetricLightShafts.MistVolumeSnapshot mv = ref _farMistScratch[m];
            int slot = baseMists + (m * 4);
            Set(s, slot + 0, mv.Min.X, mv.Min.Y, mv.Min.Z, mv.Extinction);
            Set(s, slot + 1, mv.Max.X, mv.Max.Y, mv.Max.Z, mv.Flatten);
            Set(s, slot + 2, mv.LinearAlbedo.X, mv.LinearAlbedo.Y, mv.LinearAlbedo.Z, 0.0f);
            Set(s, slot + 3,
                mv.NoiseScaleOffset.X,
                mv.NoiseScaleOffset.Y,
                mv.NoiseScaleOffset.Z,
                mv.NoiseScaleOffset.W);
        }

        int activeVec4s = farMistCount > 0 ? baseMists + (farMistCount * 4) : baseLights + (farLightCount * 4);
        int activeBytes = Math.Clamp(activeVec4s * 16, 160, FarBufferBytes);
        System.Buffer.BlockCopy(s, 0, _farBytes, 0, activeBytes);
        EndBatch();
        rd.BufferUpdate(_farBuffer, 0, (uint)activeBytes, _farBytes.AsSpan(0, activeBytes));
        return true;
    }

    private int DispatchFarVolumetricShaftsPass(
        Rid depth,
        Vector2I size,
        Vector3 camOrigin,
        int farLightCount,
        int farMidLightCount,
        int farMistCount,
        Rid shadowAtlas,
        float px,
        float py,
        Vector3 forward,
        Vector3 right,
        Vector3 up)
    {
        RenderingDevice rd = _rd!;

        int currIdx = _farShaftPingPong & 1;
        int prevIdx = 1 - currIdx;
        _farShaftPingPong ^= 1;

        Rid hizTex = Engine_HiZPyramidEffect.GetLatestPyramidRdRid(View);
        bool hizValid = hizTex.IsValid && rd.TextureIsValid(hizTex);
        Rid hizBind = hizValid ? hizTex : depth;

        KeyedSet farSet = _volFarSets[currIdx];
        if (!farSet.Matches(rd, depth, shadowAtlas, hizBind, _mistNoiseTex))
        {
            farSet.Replace(rd, depth, shadowAtlas, hizBind, _mistNoiseTex, _volFarShader, new[]
            {
                Sampler(_nearestSampler, depth, 0),
                Sampler(_nearestSampler, shadowAtlas, 1),
                Sampler(_linearSampler, _farShaftQuarter[prevIdx], 2),
                Sampler(_nearestSampler, _farShaftDepthQuarter[prevIdx], 3),
                Image(_farShaftQuarter[currIdx], 4),
                Image(_farShaftDepthQuarter[currIdx], 5),
                Buffer(_farBuffer, 6),
                Sampler(_nearestSampler, hizBind, 7),
                Sampler(_linearRepeatSampler, _mistNoiseTex, 8),
            });
        }

        Vector3 mistAmbient = Engine_VolumetricLightShafts.MistAmbientColor;
        Span<byte> pushFar = _pushFarShafts;
        BitConverter.TryWriteBytes(pushFar.Slice(0, 4), _quarterSize.X);
        BitConverter.TryWriteBytes(pushFar.Slice(4, 4), _quarterSize.Y);
        BitConverter.TryWriteBytes(pushFar.Slice(8, 4), size.X);
        BitConverter.TryWriteBytes(pushFar.Slice(12, 4), size.Y);
        BitConverter.TryWriteBytes(pushFar.Slice(16, 4), farLightCount);
        BitConverter.TryWriteBytes(pushFar.Slice(20, 4), (int)(_frameIndex & 0x7FFFFFFF));
        BitConverter.TryWriteBytes(pushFar.Slice(24, 4), Engine_PostFxParams.VolumetricShaftScale);
        BitConverter.TryWriteBytes(pushFar.Slice(28, 4), _farMaxRangeCached);
        BitConverter.TryWriteBytes(pushFar.Slice(32, 4), _shaftQuality.FarRaySteps);
        BitConverter.TryWriteBytes(pushFar.Slice(36, 4), hizValid ? 1.0f : 0.0f);
        BitConverter.TryWriteBytes(pushFar.Slice(40, 4), farMidLightCount);
        BitConverter.TryWriteBytes(pushFar.Slice(44, 4), _shaftQuality.MidRaySteps);
        BitConverter.TryWriteBytes(pushFar.Slice(48, 4), farMistCount);
        BitConverter.TryWriteBytes(pushFar.Slice(52, 4), mistAmbient.X);
        BitConverter.TryWriteBytes(pushFar.Slice(56, 4), mistAmbient.Y);
        BitConverter.TryWriteBytes(pushFar.Slice(60, 4), mistAmbient.Z);

        Dispatch(
            _volFarPipeline,
            farSet.Set,
            _pushFarShafts,
            (_quarterSize.X + 7) / 8,
            (_quarterSize.Y + 7) / 8);

        _prevFarCamOrigin = camOrigin;
        _prevFarForward = forward;
        _prevFarRight = right;
        _prevFarUp = up;
        _prevFarPx = px;
        _prevFarPy = py;
        _farShaftHistoryValid = true;
        return currIdx;
    }

    private void DispatchVolumetricUpsample(
        Rid colour,
        Rid depth,
        Vector2I size,
        in Projection inverse,
        float px,
        float py,
        bool nearEnabled,
        int nearIdx,
        bool midEnabled,
        int midIdx,
        bool farEnabled,
        int farIdx)
    {
        RenderingDevice rd = _rd!;
        Rid nearTex = nearEnabled ? _shaftHalf[nearIdx] : _farFallbackTex;
        Rid nearDepth = nearEnabled ? _shaftDepthHalf[nearIdx] : _farFallbackDepthTex;
        Rid midTex = midEnabled ? _midShaftHalf[midIdx] : _farFallbackTex;
        Rid midDepth = midEnabled ? _midShaftDepthHalf[midIdx] : _farFallbackDepthTex;
        Rid farTex = farEnabled ? _farShaftQuarter[farIdx] : _farFallbackTex;
        Rid farDepth = farEnabled ? _farShaftDepthQuarter[farIdx] : _farFallbackDepthTex;

        int setIdx = ((nearEnabled ? nearIdx : 0) << 2) | ((farEnabled ? farIdx : 0) << 1) | (midEnabled ? midIdx : 0);
        KeyedSet upsampleSet = _volUpsampleSets[setIdx];
        if (!upsampleSet.Matches(rd, colour, depth, nearTex, farTex, midTex))
        {
            upsampleSet.Replace(rd, colour, depth, nearTex, farTex, midTex, _volUpsampleShader, new[]
            {
                Image(colour, 0),
                Sampler(_nearestSampler, depth, 1),
                Sampler(_nearestSampler, nearTex, 2),
                Sampler(_nearestSampler, nearDepth, 3),
                Sampler(_nearestSampler, farTex, 4),
                Sampler(_nearestSampler, farDepth, 5),
                Sampler(_nearestSampler, midTex, 6),
                Sampler(_nearestSampler, midDepth, 7),
            });
        }

        Span<byte> pushUp = _pushShaftUpsample;
        BitConverter.TryWriteBytes(pushUp.Slice(0, 4), size.X);
        BitConverter.TryWriteBytes(pushUp.Slice(4, 4), size.Y);
        BitConverter.TryWriteBytes(pushUp.Slice(8, 4), _halfSize.X);
        BitConverter.TryWriteBytes(pushUp.Slice(12, 4), _halfSize.Y);
        BitConverter.TryWriteBytes(pushUp.Slice(16, 4), inverse.Z.Z);
        BitConverter.TryWriteBytes(pushUp.Slice(20, 4), inverse.W.Z);
        BitConverter.TryWriteBytes(pushUp.Slice(24, 4), inverse.Z.W);
        BitConverter.TryWriteBytes(pushUp.Slice(28, 4), inverse.W.W);
        BitConverter.TryWriteBytes(pushUp.Slice(32, 4), 1.0f / px);
        BitConverter.TryWriteBytes(pushUp.Slice(36, 4), 1.0f / py);
        BitConverter.TryWriteBytes(pushUp.Slice(40, 4), Engine_VolumetricLightShafts.MaxFogRangeMetres);
        BitConverter.TryWriteBytes(pushUp.Slice(44, 4), _farMaxRangeCached);
        BitConverter.TryWriteBytes(pushUp.Slice(48, 4), _quarterSize.X);
        BitConverter.TryWriteBytes(pushUp.Slice(52, 4), _quarterSize.Y);
        BitConverter.TryWriteBytes(pushUp.Slice(56, 4), _midSize.X);
        BitConverter.TryWriteBytes(pushUp.Slice(60, 4), _midSize.Y);
        BitConverter.TryWriteBytes(pushUp.Slice(64, 4), nearEnabled ? 1 : 0);
        BitConverter.TryWriteBytes(pushUp.Slice(68, 4), farEnabled ? 1 : 0);
        BitConverter.TryWriteBytes(pushUp.Slice(72, 4), midEnabled ? 1 : 0);
        BitConverter.TryWriteBytes(pushUp.Slice(76, 4), 0);

        Dispatch(
            _volUpsamplePipeline,
            upsampleSet.Set,
            _pushShaftUpsample,
            (size.X + 7) / 8,
            (size.Y + 7) / 8);
    }

    /// <summary>
    /// colour += min(layer, 1) × gain, the layer sampled bilinearly from its half-res
    /// viewport. The clamp IS the guest's A8R8G8B8 target; the gain is 1.0 in the host's units,
    /// where a scene value is the guest's exposed value over the exposure — see
    /// <see cref="Refii.Fx.Engine_FxAdditiveLayer"/>. The classic look's scene is already
    /// exposed, so there the shader multiplies the gain by E as 0162 does (c31.x).
    /// </summary>
    /// <summary>The highlight layer's texture is a live device texture; a dead one is reported
    /// back so the layer re-reads it, and nothing is bound to it this frame.</summary>
    private bool HighlightLayerLive(Rid layer)
    {
        if (_rd!.TextureIsValid(layer)) return true;
        Refii.Entities.Engine_EntityHighlightLayer.MarkStale(View);
        return false;
    }

    /// <summary>The additive layer's texture is a live device texture; see <see cref="HighlightLayerLive"/>.</summary>
    private float _highlightUnionU0;
    private float _highlightUnionV0;
    private float _highlightUnionU1;
    private float _highlightUnionV1;
    private readonly byte[] _pushHighlight = new byte[48];

    internal readonly record struct HighlightScissorRects(
        Vector2I PrepOrigin,
        Vector2I PrepSize,
        Vector2I BlurHOrigin,
        Vector2I BlurHSize,
        Vector2I BlurVOrigin,
        Vector2I BlurVSize,
        Vector2I CompOrigin,
        Vector2I CompSize);

    private static (Vector2I Origin, Vector2I Size) ClampScissorRect(int x0, int y0, int x1, int y1, Vector2I bounds)
    {
        int cx0 = Math.Clamp(x0, 0, bounds.X);
        int cy0 = Math.Clamp(y0, 0, bounds.Y);
        int cx1 = Math.Clamp(x1, cx0, bounds.X);
        int cy1 = Math.Clamp(y1, cy0, bounds.Y);
        return (new Vector2I(cx0, cy0), new Vector2I(cx1 - cx0, cy1 - cy0));
    }

    /// <summary>
    /// Computes exact per-pass scissor rectangles covering the active highlight target union UV box,
    /// expanding earlier passes just enough to satisfy downstream blur/bilinear tap aprons with zero
    /// stale-texel bleed. Pure.
    /// </summary>
    internal static HighlightScissorRects ComputeHighlightScissorRects(
        float unionU0,
        float unionV0,
        float unionU1,
        float unionV1,
        Vector2I glowSize,
        Vector2I fullSize)
    {
        if (glowSize.X <= 0 || glowSize.Y <= 0 || fullSize.X <= 0 || fullSize.Y <= 0 ||
            unionU0 >= unionU1 || unionV0 >= unionV1)
        {
            return default;
        }

        float cu0 = Math.Clamp(unionU0, 0f, 1f);
        float cv0 = Math.Clamp(unionV0, 0f, 1f);
        float cu1 = Math.Clamp(unionU1, 0f, 1f);
        float cv1 = Math.Clamp(unionV1, 0f, 1f);
        if (cu0 >= cu1 || cv0 >= cv1)
        {
            return default;
        }

        int gx0 = (int)MathF.Floor(cu0 * glowSize.X);
        int gy0 = (int)MathF.Floor(cv0 * glowSize.Y);
        int gx1 = (int)MathF.Ceiling(cu1 * glowSize.X);
        int gy1 = (int)MathF.Ceiling(cv1 * glowSize.Y);

        // BlurV requires a 1-texel apron for bilinear glow_tex lookup in HighlightComposite;
        // BlurH requires +/-7 vertical texels for BlurV; Prep requires +/-7 horizontal texels for BlurH.
        const int BlurTaps = 7;
        (Vector2I prepOrigin, Vector2I prepSize) = ClampScissorRect(gx0 - (1 + BlurTaps), gy0 - (1 + BlurTaps), gx1 + (1 + BlurTaps), gy1 + (1 + BlurTaps), glowSize);
        (Vector2I blurHOrigin, Vector2I blurHSize) = ClampScissorRect(gx0 - 1, gy0 - (1 + BlurTaps), gx1 + 1, gy1 + (1 + BlurTaps), glowSize);
        (Vector2I blurVOrigin, Vector2I blurVSize) = ClampScissorRect(gx0 - 1, gy0 - 1, gx1 + 1, gy1 + 1, glowSize);

        int fx0 = (int)MathF.Floor(cu0 * fullSize.X);
        int fy0 = (int)MathF.Floor(cv0 * fullSize.Y);
        int fx1 = (int)MathF.Ceiling(cu1 * fullSize.X);
        int fy1 = (int)MathF.Ceiling(cv1 * fullSize.Y);
        (Vector2I compOrigin, Vector2I compSize) = ClampScissorRect(fx0, fy0, fx1, fy1, fullSize);

        return new HighlightScissorRects(
            prepOrigin, prepSize,
            blurHOrigin, blurHSize,
            blurVOrigin, blurVSize,
            compOrigin, compSize);
    }

    private bool AdditiveLayerLive(Rid layer)
    {
        if (_rd!.TextureIsValid(layer)) return true;
        Refii.Fx.Engine_FxAdditiveLayer.MarkStale(View);
        return false;
    }

    private void AddLayer(Rid colour, Vector2I size, Rid layer) =>
        AddLayer(colour, size, layer, _addlayerSet, Refii.Fx.Engine_FxAdditiveLayer.Gain);

    /// <summary>
    /// Adds one half-res layer into the colour buffer. Each caller brings its OWN uniform set:
    /// the set is keyed on (colour, layer), so two layers sharing one set would rebuild it on
    /// every dispatch.
    /// </summary>
    private void AddLayer(Rid colour, Vector2I size, Rid layer, KeyedSet set, float gain) =>
        AddLayer(colour, size, layer, set, gain, Refii.Models.Engine_ClassicMaterial.Active ? 1.0f : 0.0f);

    private const float ShaftLayerSpace = 2.0f;

    private void AddLayer(Rid colour, Vector2I size, Rid layer, KeyedSet set, float gain, float space)
    {
        // Both callers (AdditiveViewport particles via fx_particle_addone and SunLayer via PushColour)
        // already apply EmissionBoost selectively where needed (isolating !is_pbr particles).
        // Do not apply EmissionBoost a second time here.
        float effectiveGain = gain;
        if (effectiveGain <= 1e-6f)
        {
            return;
        }

        RenderingDevice rd = _rd!;
        if (!set.Matches(rd, colour, layer))
        {
            set.Replace(rd, colour, layer, _addlayerShader, new RDUniform[]
            {
                Image(colour, 0),
                Sampler(_linearSampler, layer, 1),
                Buffer(_stateBuffer, 2),
            });
        }

        byte[] push = _pushSmall;
        BitConverter.TryWriteBytes(push.AsSpan(0), size.X);
        BitConverter.TryWriteBytes(push.AsSpan(4), size.Y);
        BitConverter.TryWriteBytes(push.AsSpan(8), effectiveGain);
        BitConverter.TryWriteBytes(push.AsSpan(12), space);
        Dispatch(_addlayerPipeline, set.Set, push, (size.X + 7) / 8, (size.Y + 7) / 8);
    }

    /// <summary>
    /// Fills the highlight objects table from this frame's camera: each slot's stated colour,
    /// its padded screen rect and its nearest depth. False when no target has a rect on screen.
    /// </summary>
    /// <remarks>
    /// `sub_82A69D40` projects the eight corners of the
    /// owner's box (owner+80 min, +96 max) and keeps the NEAREST corner's depth; a camera inside
    /// the box (`sub_82A6C740`) makes the rect the whole screen. `sub_82A69BB0` snaps the rect to
    /// the half-res texel grid, floor on the low side and ceil on the high, and pads it by 16
    /// half-res texels a side (0x82a69cb4..0x82a69cf4). An empty rect adds nothing.
    /// </remarks>
    private bool HighlightTargets(Basis camBasis, Vector3 camOrigin, Projection projection)
    {
        System.Array.Clear(_highlightScratch);
        float px = MathF.Abs(projection.X.X);
        float py = MathF.Abs(projection.Y.Y);
        if (px <= 1e-8f || py <= 1e-8f)
        {
            return false;
        }

        Vector3 forward = -camBasis.Z;
        Vector3 right = camBasis.X;
        Vector3 up = camBasis.Y;
        // Rects are padded by 16 texels of the guest's half-res buffer, which is the layer's size.
        float hw = Math.Max(_glowSize.X, 1);
        float hh = Math.Max(_glowSize.Y, 1);
        float unionU0 = 1f, unionV0 = 1f, unionU1 = 0f, unionV1 = 0f;
        bool any = false;

        for (int k = 0; k < _highlightTargets.Length; ++k)
        {
            Refii.Entities.Engine_EntityHighlightLayer.Target t = _highlightTargets[k];
            if (!t.Present)
            {
                continue;
            }

            float x0 = 1f, y0 = 1f, x1 = 0f, y1 = 0f, nearest = float.MaxValue;
            bool inside = false;
            for (int c = 0; c < 8; ++c)
            {
                Vector3 corner = new(
                    (c & 1) == 0 ? t.Min.X : t.Max.X,
                    (c & 2) == 0 ? t.Min.Y : t.Max.Y,
                    (c & 4) == 0 ? t.Min.Z : t.Max.Z);
                Vector3 offset = corner - camOrigin;
                float facing = offset.Dot(forward);
                if (facing <= 0.05f)
                {
                    inside = true;
                    break;
                }

                float x = ((offset.Dot(right) * px / facing) + 1.0f) * 0.5f;
                float y = (1.0f - (offset.Dot(up) * py / facing)) * 0.5f;
                x0 = MathF.Min(x0, x);
                x1 = MathF.Max(x1, x);
                y0 = MathF.Min(y0, y);
                y1 = MathF.Max(y1, y);
                nearest = MathF.Min(nearest, facing);
            }

            if (inside)
            {
                x0 = 0f;
                y0 = 0f;
                x1 = 1f;
                y1 = 1f;
                nearest = 0f;
            }
            else
            {
                x0 = MathF.Max(x0, 0f);
                y0 = MathF.Max(y0, 0f);
                x1 = MathF.Min(x1, 1f);
                y1 = MathF.Min(y1, 1f);
                if (x0 >= x1 || y0 >= y1)
                {
                    continue;
                }

                float pad = Refii.Entities.Engine_EntityHighlight.HighlightPadTexels;
                x0 = MathF.Floor(x0 * hw) / hw - pad / hw;
                y0 = MathF.Floor(y0 * hh) / hh - pad / hh;
                x1 = MathF.Ceiling(x1 * hw) / hw + pad / hw;
                y1 = MathF.Ceiling(y1 * hh) / hh + pad / hh;
            }

            Vector3 centre = (t.Min + t.Max) * 0.5f;
            float centreDepth = inside ? 0f : MathF.Max((centre - camOrigin).Dot(forward), 0f);
            float radius = (t.Max - t.Min).Length() * 0.5f;
            float compositeDepth = Refii.Entities.Engine_EntityHighlight.SelectCompositeDepth(nearest, centreDepth);

            int at = k * HighlightFloats;
            _highlightScratch[at] = t.Colour.X;
            _highlightScratch[at + 1] = t.Colour.Y;
            _highlightScratch[at + 2] = t.Colour.Z;
            _highlightScratch[at + 3] = t.Colour.W;
            _highlightScratch[at + 4] = x0;
            _highlightScratch[at + 5] = y0;
            _highlightScratch[at + 6] = x1;
            _highlightScratch[at + 7] = y1;
            _highlightScratch[at + 8] = compositeDepth;
            _highlightScratch[at + 9] = centreDepth;
            _highlightScratch[at + 10] = radius <= 3f ? 1f : 0f;
            unionU0 = MathF.Min(unionU0, x0);
            unionV0 = MathF.Min(unionV0, y0);
            unionU1 = MathF.Max(unionU1, x1);
            unionV1 = MathF.Max(unionV1, y1);
            any = true;
        }

        if (!any)
        {
            return false;
        }

        _highlightUnionU0 = unionU0;
        _highlightUnionV0 = unionV0;
        _highlightUnionU1 = unionU1;
        _highlightUnionV1 = unionV1;
        System.Buffer.BlockCopy(_highlightScratch, 0, _highlightBytes, 0, HighlightBufferBytes);
        EndBatch();
        _rd!.BufferUpdate(_highlightBuffer, 0, HighlightBufferBytes, _highlightBytes);
        return true;
    }

    /// <summary>The layer's slots resolved to the guest's buffer contents, into _glow[0].</summary>
    /// <summary>
    /// Keeps the glow ping-pong at the layer's own size. Asked of the render device only when
    /// the layer's texture changes, which is a resize; every set that binds a glow texture is
    /// released with it, because the composite's set is keyed on (colour, layer) and would
    /// otherwise keep sampling the freed one.
    /// </summary>
    private bool EnsureGlow(Rid layer)
    {
        RenderingDevice rd = _rd!;
        if (layer == _glowLayer && _glow[0].IsValid)
        {
            return true;
        }

        _glowLayer = layer;
        RDTextureFormat format = rd.TextureGetFormat(layer);
        var size = new Vector2I(Math.Max((int)format.Width, 1), Math.Max((int)format.Height, 1));
        if (size == _glowSize && _glow[0].IsValid)
        {
            return true;
        }

        _highlightPrepSet.Release(rd);
        _highlightPrepDepth = default;
        _highlightCompositeSet.Release(rd);
        _highlightCompositeDepth = default;
        _glowHSet.Release(rd);
        _glowVSet.Release(rd);
        for (int i = 0; i < 2; i++)
        {
            Free(ref _glow[i]);
            _glow[i] = CreateTexture(size.X, size.Y, RenderingDevice.DataFormat.R16G16B16A16Sfloat);
        }

        _glowSize = size;
        return _glow[0].IsValid && _glow[1].IsValid;
    }

    private void HighlightPrep(Rid layer, Rid depth, in Projection inverse, Vector2I origin, Vector2I rectSize)
    {
        RenderingDevice rd = _rd!;
        if (_highlightPrepDepth != depth || !_highlightPrepSet.Matches(rd, layer, _glow[0]))
        {
            _highlightPrepSet.Replace(rd, layer, _glow[0], _highlightPrepShader, new RDUniform[]
            {
                Sampler(_nearestSampler, layer, 0),
                Image(_glow[0], 1),
                Buffer(_highlightBuffer, 2),
                Sampler(_nearestSampler, depth, 3),
            });
            _highlightPrepDepth = depth;
        }

        byte[] push = _pushHighlight;
        BitConverter.TryWriteBytes(push.AsSpan(0), _glowSize.X);
        BitConverter.TryWriteBytes(push.AsSpan(4), _glowSize.Y);
        BitConverter.TryWriteBytes(push.AsSpan(8), Refii.Entities.Engine_EntityHighlightLayer.Slots);
        BitConverter.TryWriteBytes(push.AsSpan(12), 0.0f);
        BitConverter.TryWriteBytes(push.AsSpan(16), inverse.Z.Z);
        BitConverter.TryWriteBytes(push.AsSpan(20), inverse.W.Z);
        BitConverter.TryWriteBytes(push.AsSpan(24), inverse.Z.W);
        BitConverter.TryWriteBytes(push.AsSpan(28), inverse.W.W);
        BitConverter.TryWriteBytes(push.AsSpan(32), origin.X);
        BitConverter.TryWriteBytes(push.AsSpan(36), origin.Y);
        BitConverter.TryWriteBytes(push.AsSpan(40), rectSize.X);
        BitConverter.TryWriteBytes(push.AsSpan(44), rectSize.Y);
        Dispatch(_highlightPrepPipeline, _highlightPrepSet.Set, push, (rectSize.X + 7) / 8, (rectSize.Y + 7) / 8);
    }

    /// <summary>
    /// One axis of the guest's outline bleed, at the half resolution its buffer has; see
    /// <c>fable_postfx_highlightblur.glsl</c>. <paramref name="scale"/> is the stated width's gain.
    /// </summary>
    private void HighlightBlur(KeyedSet set, Rid src, Rid dst, Vector2I dir, float scale, Vector2I origin, Vector2I rectSize)
    {
        RenderingDevice rd = _rd!;
        if (!set.Matches(rd, src, dst))
        {
            set.Replace(rd, src, dst, _highlightShader, new RDUniform[]
            {
                Sampler(_nearestSampler, src, 0),
                Image(dst, 1),
            });
        }

        byte[] push = _pushHighlight;
        BitConverter.TryWriteBytes(push.AsSpan(0), _glowSize.X);
        BitConverter.TryWriteBytes(push.AsSpan(4), _glowSize.Y);
        BitConverter.TryWriteBytes(push.AsSpan(8), dir.X);
        BitConverter.TryWriteBytes(push.AsSpan(12), dir.Y);
        BitConverter.TryWriteBytes(push.AsSpan(16), scale);
        BitConverter.TryWriteBytes(push.AsSpan(20), 0.0f);
        BitConverter.TryWriteBytes(push.AsSpan(24), 0.0f);
        BitConverter.TryWriteBytes(push.AsSpan(28), 0.0f);
        BitConverter.TryWriteBytes(push.AsSpan(32), origin.X);
        BitConverter.TryWriteBytes(push.AsSpan(36), origin.Y);
        BitConverter.TryWriteBytes(push.AsSpan(40), rectSize.X);
        BitConverter.TryWriteBytes(push.AsSpan(44), rectSize.Y);
        Dispatch(_highlightPipeline, set.Set, push, (rectSize.X + 7) / 8, (rectSize.Y + 7) / 8);
    }

    /// <summary>
    /// The outline composite over the scene: gated off the highlighted silhouettes, depth-tested
    /// per object at its nearest corner, blended ONE / INVSRCALPHA. See
    /// <c>fable_postfx_highlightcomposite.glsl</c>.
    /// </summary>
    private void HighlightComposite(Rid colour, Rid depth, Rid layer, Vector2I size, in Projection inverse, Vector2I origin, Vector2I rectSize)
    {
        RenderingDevice rd = _rd!;
        if (_highlightCompositeDepth != depth || !_highlightCompositeSet.Matches(rd, colour, layer))
        {
            _highlightCompositeSet.Replace(rd, colour, layer, _highlightCompositeShader, new RDUniform[]
            {
                Image(colour, 0),
                Sampler(_nearestSampler, depth, 1),
                Sampler(_linearSampler, _glow[0], 2),
                Sampler(_nearestSampler, layer, 3),
                Buffer(_highlightBuffer, 4),
            });
            _highlightCompositeDepth = depth;
        }

        byte[] push = _pushHighlight;
        BitConverter.TryWriteBytes(push.AsSpan(0), size.X);
        BitConverter.TryWriteBytes(push.AsSpan(4), size.Y);
        BitConverter.TryWriteBytes(push.AsSpan(8), Refii.Entities.Engine_EntityHighlightLayer.Slots);
        BitConverter.TryWriteBytes(push.AsSpan(12), 0.0f);
        BitConverter.TryWriteBytes(push.AsSpan(16), inverse.Z.Z);
        BitConverter.TryWriteBytes(push.AsSpan(20), inverse.W.Z);
        BitConverter.TryWriteBytes(push.AsSpan(24), inverse.Z.W);
        BitConverter.TryWriteBytes(push.AsSpan(28), inverse.W.W);
        BitConverter.TryWriteBytes(push.AsSpan(32), origin.X);
        BitConverter.TryWriteBytes(push.AsSpan(36), origin.Y);
        BitConverter.TryWriteBytes(push.AsSpan(40), rectSize.X);
        BitConverter.TryWriteBytes(push.AsSpan(44), rectSize.Y);
        Dispatch(_highlightCompositePipeline, _highlightCompositeSet.Set, push, (rectSize.X + 7) / 8, (rectSize.Y + 7) / 8);
    }

    /// <summary>
    /// Synthesizes the guest's SUN LAYER into _rays[0]: the disc's own texture and colour at
    /// its projected position, per-pixel depth-tested against the scene. The guest renders
    /// this into off_8331A9A8 (half-res 2_10_10_10 UNORM, additive, z-tested) and the rays
    /// chain reads NOTHING else — not the scene, not a beams billboard.
    /// </summary>
    private static void WriteVector(System.Span<byte> push, int offset, Vector3 value, float w)
    {
        BitConverter.TryWriteBytes(push.Slice(offset, 4), value.X);
        BitConverter.TryWriteBytes(push.Slice(offset + 4, 4), value.Y);
        BitConverter.TryWriteBytes(push.Slice(offset + 8, 4), value.Z);
        BitConverter.TryWriteBytes(push.Slice(offset + 12, 4), w);
    }

    private static Rid SunLayerTexture(in Engine_PostFxSunSources.Sources sun)
    {
        if (sun.Disc.Active && sun.Disc.TextureRid.IsValid &&
            RenderingServer.TextureGetRdTexture(sun.Disc.TextureRid) is var discRd && discRd.IsValid)
        {
            return discRd;
        }

        if (Engine_PostFxParams.SunShafts > 0.0f &&
            Refii.Level.Engine_DynamicSunOcclusion.TryShaftMask(out Rid maskRid, out _, out _))
        {
            return RenderingServer.TextureGetRdTexture(maskRid);
        }

        return default;
    }

    private void SunLayer(
        Rid depth, Vector2 sunUv, in Engine_PostFxSunSources.Sources sun, Rid discTexture,
        Basis camBasis, Vector3 camOrigin, Projection projection)
    {
        Engine_PostFxSunSources.Source disc = sun.Disc;
        RenderingDevice rd = _rd!;
        float shaftStrength = Engine_PostFxParams.SunShafts;
        Rid shaftMask = default;
        Vector3 maskSun = sun.SunDirection;
        float maskRadius = 0.0f;
        if (shaftStrength > 0.0f &&
            Refii.Level.Engine_DynamicSunOcclusion.TryShaftMask(out Rid maskRid, out Vector3 publishedSun, out float publishedRadius) &&
            RenderingServer.TextureGetRdTexture(maskRid) is var maskRd && maskRd.IsValid)
        {
            shaftMask = maskRd;
            maskSun = publishedSun;
            maskRadius = publishedRadius;
        }

        Rid boundMask = shaftMask.IsValid ? shaftMask : discTexture;
        if (!_sunlayerSet.Matches(rd, depth, discTexture, boundMask))
        {
            _sunlayerSet.Replace(rd, depth, discTexture, boundMask, _sunlayerShader, new RDUniform[]
            {
                Sampler(_nearestSampler, depth, 0),
                Sampler(_linearSampler, discTexture, 1),
                Image(_rays[0], 2),
                Sampler(_linearSampler, boundMask, 3),
            });
        }

        // World half-extent at the disc's stated distance, through the projection, into UV
        // units. The guest's draw is the same camera-facing quad; only the rasteriser differs.
        float px = MathF.Abs(projection.X.X);
        float py = MathF.Abs(projection.Y.Y);
        var halfUv = new Vector2(
            disc.Distance > 1e-3f ? disc.Half.X / disc.Distance * px * 0.5f : 0.0f,
            disc.Distance > 1e-3f ? disc.Half.Y / disc.Distance * py * 0.5f : 0.0f);

        // Reversed-Z: the far plane is where the scene wrote nothing. Same convention the
        // celestial overlay derives in-shader from PROJECTION[2][2].
        float farValue = -projection.Z.Z >= 0.5f ? 1.0f : 0.0f;
        float boost = Refii.Models.Engine_ClassicMaterial.Active ? 1.0f : Math.Max(Engine_PostFxParams.EmissionBoost, 1.0f);
        Engine_PostFxParams.GetVistaOcean(out bool oceanActive, out float oceanY);
        Vector4 waterPlane = Engine_PostFxParams.BuildWaterPlanePush(oceanActive, oceanY, camOrigin, camBasis, px, py);

        System.Span<byte> push = _pushSun;
        BitConverter.TryWriteBytes(push.Slice(0, 4), _quarterSize.X);
        BitConverter.TryWriteBytes(push.Slice(4, 4), _quarterSize.Y);
        BitConverter.TryWriteBytes(push.Slice(8, 4), farValue);
        BitConverter.TryWriteBytes(push.Slice(12, 4), shaftStrength);
        BitConverter.TryWriteBytes(push.Slice(16, 4), sunUv.X);
        BitConverter.TryWriteBytes(push.Slice(20, 4), sunUv.Y);
        BitConverter.TryWriteBytes(push.Slice(24, 4), halfUv.X);
        BitConverter.TryWriteBytes(push.Slice(28, 4), halfUv.Y);
        BitConverter.TryWriteBytes(push.Slice(32, 4), disc.Colour.X * boost);
        BitConverter.TryWriteBytes(push.Slice(36, 4), disc.Colour.Y * boost);
        BitConverter.TryWriteBytes(push.Slice(40, 4), disc.Colour.Z * boost);
        BitConverter.TryWriteBytes(push.Slice(44, 4), disc.Active ? disc.Visibility : 0.0f);
        BitConverter.TryWriteBytes(push.Slice(48, 4), waterPlane.X);
        BitConverter.TryWriteBytes(push.Slice(52, 4), waterPlane.Y);
        BitConverter.TryWriteBytes(push.Slice(56, 4), waterPlane.Z);
        BitConverter.TryWriteBytes(push.Slice(60, 4), waterPlane.W);
        Engine_PostFxParams.ShaftFrame(maskSun, camBasis, out Vector3 sunView, out Vector3 rightView, out Vector3 upView);
        WriteVector(push, 64, sunView, maskRadius);
        WriteVector(push, 80, rightView, px > 1e-8f ? 1.0f / px : 0.0f);
        WriteVector(push, 96, upView, py > 1e-8f ? 1.0f / py : 0.0f);

        Dispatch(
            _sunlayerPipeline,
            _sunlayerSet.Set,
            _pushSun,
            (_quarterSize.X + 7) / 8,
            (_quarterSize.Y + 7) / 8);
    }

    /// <summary>
    /// Rasterises the guest's GLOW LAYER into _occl: every registered halo as a depth-tested
    /// soft disc at its light's projected position. The guest draws these quads into
    /// off_8331A9CC (half-res 2_10_10_10 UNORM, additive, z-tested), whose only reader is the
    /// bright pass — a lamp's glow blooms but never brightens the scene draw, and a wall kills
    /// it per pixel. False = nothing visible; the caller clears the layer instead.
    /// </summary>
    private bool PrepareHaloLayer(
        Basis camBasis,
        Vector3 camOrigin,
        Projection projection,
        out Rid spriteArray,
        out int count,
        out float px,
        out float py)
    {
        spriteArray = default;
        count = 0;
        px = 0f;
        py = 0f;

        Refii.Fx.Engine_PostFxHalos.Snapshot(_haloSnapshot, out spriteArray);
        if (_haloSnapshot.Count == 0)
        {
            return false;
        }

        if (!spriteArray.IsValid)
        {
            spriteArray = _haloFallbackArray;
        }

        px = MathF.Abs(projection.X.X);
        py = MathF.Abs(projection.Y.Y);
        if (px <= 1e-8f || py <= 1e-8f)
        {
            return false;
        }

        Vector3 forward = -camBasis.Z;
        Vector3 right = camBasis.X;
        Vector3 up = camBasis.Y;

        float boost = Refii.Models.Engine_ClassicMaterial.Active ? 1.0f : Math.Max(Engine_PostFxParams.EmissionBoost, 1.0f);
        foreach (Refii.Fx.Engine_PostFxHalos.WorldHalo halo in _haloSnapshot)
        {
            // ProjectSun's maths on a POSITION: the ratios are scale-free, so the camera-space
            // offset needs no normalising, and `facing` doubles as the view distance the
            // per-pixel occlusion test compares against.
            Vector3 offset = halo.Position - camOrigin;
            float facing = offset.Dot(forward);
            if (facing <= 0.05f)
            {
                continue;
            }

            float x = ((offset.Dot(right) * px / facing) + 1.0f) * 0.5f;
            float y = (1.0f - (offset.Dot(up) * py / facing)) * 0.5f;

            // Smoothly shrink local fixture halos and attenuate their radiance with view distance
            // so distant lanterns/torches at 60m+ read as subtle warm pinpoints rather than
            // full-energy bloom orbs. Sky halos (facing >= 250m) keep 100% full extent and radiance.
            float sizeScale = 1.0f;
            float colourAtten = 1.0f;
            if (Engine_PostFxParams.HaloDistanceFade && facing < 250.0f)
            {
                float t = Math.Clamp((facing - 6.0f) / 29.0f, 0.0f, 1.0f);
                sizeScale = 1.0f + (0.15f - 1.0f) * (t * t * (3.0f - 2.0f * t));
                colourAtten = 1.0f / (1.0f + 0.008f * facing * facing);
            }

            float halfExtent = halo.WorldHalf * sizeScale;
            float hx = halfExtent / facing * px * 0.5f;
            float hy = halfExtent / facing * py * 0.5f;
            if (!float.IsFinite(x) || !float.IsFinite(y) ||
                x + hx < 0.0f || x - hx > 1.0f || y + hy < 0.0f || y - hy > 1.0f)
            {
                continue;
            }

            float effectiveBoost = boost * colourAtten;
            int at = count * HaloFloats;
            _haloScratch[at] = x;
            _haloScratch[at + 1] = y;
            _haloScratch[at + 2] = hx;
            _haloScratch[at + 3] = hy;
            _haloScratch[at + 4] = halo.Colour.X * effectiveBoost;
            _haloScratch[at + 5] = halo.Colour.Y * effectiveBoost;
            _haloScratch[at + 6] = halo.Colour.Z * effectiveBoost;
            _haloScratch[at + 7] = facing;
            _haloScratch[at + 8] = halo.Layer;
            _haloScratch[at + 9] = 0f;
            _haloScratch[at + 10] = 0f;
            _haloScratch[at + 11] = 0f;
            if (++count == HaloCapacity)
            {
                break;
            }
        }

        if (count == 0)
        {
            return false;
        }

        uint bytes = (uint)(count * HaloFloats * sizeof(float));
        System.Buffer.BlockCopy(_haloScratch, 0, _haloBytes, 0, (int)bytes);
        EndBatch();
        _rd!.BufferUpdate(_haloBuffer, 0, bytes, _haloBytes.AsSpan(0, (int)bytes));
        return true;
    }

    private void DispatchHaloLayer(
        Rid depth,
        Basis camBasis,
        Vector3 camOrigin,
        in Projection inverse,
        Rid spriteArray,
        int count,
        float px,
        float py)
    {
        RenderingDevice rd = _rd!;
        _occlZeroCleared = false;

        if (!_halolayerSet.Matches(rd, depth, spriteArray))
        {
            _halolayerSet.Replace(rd, depth, spriteArray, _halolayerShader, new RDUniform[]
            {
                Sampler(_nearestSampler, depth, 0),
                Image(_occl, 1),
                Buffer(_haloBuffer, 2),
                Sampler(_linearSampler, spriteArray, 3),
            });
        }

        Engine_PostFxParams.GetVistaOcean(out bool oceanActive, out float oceanY);
        Vector4 waterPlane = Engine_PostFxParams.BuildWaterPlanePush(oceanActive, oceanY, camOrigin, camBasis, px, py);
        byte[] push = _pushHalo;
        BitConverter.TryWriteBytes(push.AsSpan(0), _quarterSize.X);
        BitConverter.TryWriteBytes(push.AsSpan(4), _quarterSize.Y);
        BitConverter.TryWriteBytes(push.AsSpan(8), count);
        // PrepareHaloLayer already applies EmissionBoost to each halo's colour once; pass 1.0 here
        // so fable_postfx_halolayer.glsl does not square EmissionBoost in HDR mode.
        float haloBoost = 1.0f;
        BitConverter.TryWriteBytes(push.AsSpan(12), haloBoost);
        BitConverter.TryWriteBytes(push.AsSpan(16), inverse.Z.Z);
        BitConverter.TryWriteBytes(push.AsSpan(20), inverse.W.Z);
        BitConverter.TryWriteBytes(push.AsSpan(24), inverse.Z.W);
        BitConverter.TryWriteBytes(push.AsSpan(28), inverse.W.W);
        BitConverter.TryWriteBytes(push.AsSpan(32), waterPlane.X);
        BitConverter.TryWriteBytes(push.AsSpan(36), waterPlane.Y);
        BitConverter.TryWriteBytes(push.AsSpan(40), waterPlane.Z);
        BitConverter.TryWriteBytes(push.AsSpan(44), waterPlane.W);

        Dispatch(
            _halolayerPipeline,
            _halolayerSet.Set,
            push,
            (_quarterSize.X + 7) / 8,
            (_quarterSize.Y + 7) / 8);
    }

    internal static bool ShouldRunRaysPass(
        bool raysEnabled,
        bool ultraLowPost,
        bool classicPost,
        bool bloomOn,
        float sunShafts) =>
        raysEnabled && !ultraLowPost && (classicPost || bloomOn || sunShafts > 0.0f);

    internal static bool ShouldFoldSunShaftsIntoComposite(
        bool classicPost,
        bool dofReady,
        float sunShafts) =>
        !classicPost && !dofReady && sunShafts > 0.0f;

    private void Composite(Rid colour, Rid depth, Vector2I size, Projection inverse, bool foldRaysInComposite = false)
    {
        if (ClassicPost)
        {
            ClassicComposite(colour, depth, size);
            return;
        }
        RenderingDevice rd = _rd!;
        if (!_compositeSet.Matches(rd, colour, depth))
        {
            _compositeSet.Replace(rd, colour, depth, _compositeShader, new RDUniform[]
            {
                Image(colour, 0),
                Buffer(_stateBuffer, 1),
                UniformBlock(_paramsBuffer, 2),
                Sampler(_linearSampler, _bloom[0], 3),
                Sampler(_linearSampler, _dof[1].IsValid ? _dof[1] : _exposureRd, 4),
                Sampler(_nearestSampler, depth, 5),
                Sampler(_nearestSampler, _satMask?.Texture ?? _exposureRd, 6),
                Sampler(_linearSampler, _rays[0].IsValid ? _rays[0] : _exposureRd, 7),
            });
        }

        byte[] push = PushSizeDepth(size, inverse);
        BitConverter.TryWriteBytes(push.AsSpan(8), foldRaysInComposite ? 1.0f : 0.0f);
        Dispatch(
            _compositePipeline,
            _compositeSet.Set,
            push,
            (size.X + 7) / 8,
            (size.Y + 7) / 8);
    }

}
