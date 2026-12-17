using System;
using System.Collections.Generic;
using Godot;
using Godot.Collections;
using Refii.Core;

namespace Refii.Lighting;

public partial class Engine_PostFxEffect
{

    private const int TrapPollFrames = 20;

    private int _shaftDiv;

    internal readonly record struct VolumetricShaftQuality(
        int CloseDiv,
        int MidDiv,
        int CloseRaySteps,
        int MidRaySteps,
        int FarRaySteps,
        float StaticTemporalAlpha,
        float DynamicTemporalAlpha,
        float ShadowSoftness,
        bool UseHalfResMid)
    {
        public int ShaftDiv => CloseDiv;
        public int NearRaySteps => CloseRaySteps;
    }

    /// <summary>
    /// Resolves preset-scaled 3-tier volumetric shaft resolutions, per-tier raymarch step counts,
    /// temporal blend weights, and shadow softness from <c>volumetric_fog_quality</c>.
    /// Tier-1 Close and Tier-2 Mid run at half resolution (<c>CloseDiv = 2, MidDiv = 2</c>) while
    /// Tier-3 Far runs at quarter resolution; Close keeps higher ray-step density, dynamic capsule
    /// occlusion, and tighter shadow softness so Close shafts read crisper than Mid. Pure.
    /// </summary>
    internal static VolumetricShaftQuality ResolveShaftQuality(Vector2I size, string? volumetricQuality)
    {
        _ = size;
        string q = (volumetricQuality ?? "balanced").Trim().ToLowerInvariant();
        return q switch
        {
            "low" => new VolumetricShaftQuality(
                CloseDiv: 2,
                MidDiv: 2,
                CloseRaySteps: 8,
                MidRaySteps: 6,
                FarRaySteps: 4,
                StaticTemporalAlpha: 0.82f,
                DynamicTemporalAlpha: 0.62f,
                ShadowSoftness: 0.018f,
                UseHalfResMid: true),
            "high" => new VolumetricShaftQuality(
                CloseDiv: 2,
                MidDiv: 2,
                CloseRaySteps: 14,
                MidRaySteps: 8,
                FarRaySteps: 4,
                StaticTemporalAlpha: 0.76f,
                DynamicTemporalAlpha: 0.56f,
                ShadowSoftness: 0.012f,
                UseHalfResMid: true),
            "ultra" => new VolumetricShaftQuality(
                CloseDiv: 2,
                MidDiv: 2,
                CloseRaySteps: 16,
                MidRaySteps: 10,
                FarRaySteps: 6,
                StaticTemporalAlpha: 0.72f,
                DynamicTemporalAlpha: 0.52f,
                ShadowSoftness: 0.010f,
                UseHalfResMid: true),
            _ => new VolumetricShaftQuality(
                CloseDiv: 2,
                MidDiv: 2,
                CloseRaySteps: 10,
                MidRaySteps: 6,
                FarRaySteps: 4,
                StaticTemporalAlpha: 0.78f,
                DynamicTemporalAlpha: 0.60f,
                ShadowSoftness: 0.016f,
                UseHalfResMid: true),
        };
    }

    /// <summary>Selects volumetric shaft resolution divisor for legacy shadow-map callers. Pure.</summary>
    internal static int ResolveShaftDiv(Vector2I size, int sunShadowMap) =>
        ResolveShaftQuality(size, sunShadowMap >= 8192 ? "ultra" : (sunShadowMap >= 4096 ? "high" : "low")).CloseDiv;

    /// <summary>Asks the armed trap to write its ring on the next rendered frame.</summary>
    public static void RequestTrapDump() => _trapDumpRequested = true;

    private void EnsureTargets(Vector2I size)
    {
        if (Refii.Core.Engine_RdHealth.IsDeviceLost || _rd is null)
        {
            return;
        }

        VolumetricShaftQuality shaftQuality = ResolveShaftQuality(size, Engine_LevelLighting.VolumetricFogQuality);
        _shaftQuality = shaftQuality;
        int shaftDiv = shaftQuality.CloseDiv;
        if (_quarter.IsValid && size == _fullSize && shaftDiv == _shaftDiv)
        {
            return;
        }

        FreeTargets();
        _fullSize = size;
        _shaftDiv = shaftDiv;
        _quarterSize = new Vector2I(Math.Max(size.X / 4, 1), Math.Max(size.Y / 4, 1));
        _midSize = new Vector2I(Math.Max(size.X / 2, 1), Math.Max(size.Y / 2, 1));
        _halfSize = new Vector2I(Math.Max(size.X / shaftDiv, 1), Math.Max(size.Y / shaftDiv, 1));

        _quarter = CreateTexture(_quarterSize.X, _quarterSize.Y, RenderingDevice.DataFormat.R16G16B16A16Sfloat);
        _satMask?.Resize(size);
        _occl = CreateTexture(_quarterSize.X, _quarterSize.Y, RenderingDevice.DataFormat.R16G16B16A16Sfloat);
        for (int i = 0; i < 2; i++)
        {
            _rays[i] = CreateTexture(_quarterSize.X, _quarterSize.Y, RenderingDevice.DataFormat.R16G16B16A16Sfloat);
            _bloom[i] = CreateTexture(_quarterSize.X, _quarterSize.Y, RenderingDevice.DataFormat.R16G16B16A16Sfloat);
        }

        bool targetsValid =
            Refii.Core.Engine_RdHealth.CheckRdValid(_quarter, "Engine_PostFxEffect.EnsureTargets.quarter") &&
            Refii.Core.Engine_RdHealth.CheckRdValid(_occl, "Engine_PostFxEffect.EnsureTargets.occl") &&
            Refii.Core.Engine_RdHealth.CheckRdValid(_rays[0], "Engine_PostFxEffect.EnsureTargets.rays0") &&
            Refii.Core.Engine_RdHealth.CheckRdValid(_rays[1], "Engine_PostFxEffect.EnsureTargets.rays1") &&
            Refii.Core.Engine_RdHealth.CheckRdValid(_bloom[0], "Engine_PostFxEffect.EnsureTargets.bloom0") &&
            Refii.Core.Engine_RdHealth.CheckRdValid(_bloom[1], "Engine_PostFxEffect.EnsureTargets.bloom1");
        if (!targetsValid || Refii.Core.Engine_RdHealth.IsDeviceLost)
        {
            FreeTargets();
            _fullSize = default;
            return;
        }

        _shaftHistoryValid = false;
        _farShaftHistoryValid = false;
        _raysZeroCleared = true;
        _occlZeroCleared = true;
        _bloomZeroCleared = true;

        if (_trapRatio > 0f)
        {
            for (int i = 0; i < TrapRingDepth; i++)
            {
                _trapRing[i] = CreateTexture(
                    _quarterSize.X, _quarterSize.Y, RenderingDevice.DataFormat.R16G16B16A16Sfloat,
                    readable: true);
                _trapRingFrame[i] = 0;
            }
        }

        Engine_PostFxModel.FixedGaussianWeights(
            _quarterSize.X * SigmaPerQuarterWidth * BloomSigmaScale, _bloomWeightsH);
        Engine_PostFxModel.FixedGaussianWeights(
            _quarterSize.Y * SigmaPerQuarterHeight * BloomSigmaScale, _bloomWeightsV);
        Engine_PostFxModel.FixedGaussianWeights(
            _quarterSize.X * SigmaPerQuarterWidth * DofSigmaScale, _dofWeightsH);
        Engine_PostFxModel.FixedGaussianWeights(
            _quarterSize.Y * SigmaPerQuarterHeight * DofSigmaScale, _dofWeightsV);

        _histogramSet = _rd!.UniformSet(new RDUniform[]
        {
            Image(_quarter, 0),
            Buffer(_histogramBuffer, 1),
        }, _histogramShader, 0);
        _brightcutSet = _rd!.UniformSet(new RDUniform[]
        {
            Image(_quarter, 0),
            Image(_rays[0], 1),
            Image(_occl, 2),
            Buffer(_stateBuffer, 3),
            UniformBlock(_paramsBuffer, 4),
            Image(_bloom[0], 5),
        }, _brightcutShader, 0);
        for (int i = 0; i < 2; i++)
        {
            _radialSets[i] = _rd!.UniformSet(new RDUniform[]
            {
                Sampler(_linearSampler, _rays[i], 0),
                Image(_rays[1 - i], 1),
                UniformBlock(_paramsBuffer, 2),
            }, _radialShader, 0);
        }

        _gaussBloomHSet = GaussSet(_bloom[0], _bloom[1]);
        _gaussBloomVSet = GaussSet(_bloom[1], _bloom[0]);
    }

    private bool EnsureDofTargets()
    {
        if (Refii.Core.Engine_RdHealth.IsDeviceLost || _rd is null)
        {
            return false;
        }

        if (_dof[0].IsValid && _dof[1].IsValid)
        {
            return true;
        }

        FreeSet(ref _gaussDofHSet);
        FreeSet(ref _gaussDofVSet);
        _dofDownscaleSet.Release(_rd);
        _compositeSet.Release(_rd);
        for (int i = 0; i < 2; i++)
        {
            FreeTexture(ref _dof[i]);
            _dof[i] = CreateTexture(_quarterSize.X, _quarterSize.Y, RenderingDevice.DataFormat.R16G16B16A16Sfloat);
        }

        bool valid =
            Refii.Core.Engine_RdHealth.CheckRdValid(_dof[0], "Engine_PostFxEffect.EnsureDofTargets.dof0") &&
            Refii.Core.Engine_RdHealth.CheckRdValid(_dof[1], "Engine_PostFxEffect.EnsureDofTargets.dof1");
        if (!valid || Refii.Core.Engine_RdHealth.IsDeviceLost)
        {
            FreeTexture(ref _dof[0]);
            FreeTexture(ref _dof[1]);
            return false;
        }

        _gaussDofHSet = GaussSet(_dof[1], _dof[0]);
        _gaussDofVSet = GaussSet(_dof[0], _dof[1]);
        return true;
    }

    private void FreeTargets(bool immediate = false)
    {
        bool prevImmediate = _immediateFree;
        _immediateFree = immediate;
        try
        {
            FreeClassicTargets();
            FreeSet(ref _histogramSet);
            FreeSet(ref _brightcutSet);
            for (int i = 0; i < 2; i++)
            {
                FreeSet(ref _radialSets[i]);
            }

            FreeSet(ref _gaussBloomHSet);
            FreeSet(ref _gaussBloomVSet);
            FreeSet(ref _gaussDofHSet);
            FreeSet(ref _gaussDofVSet);
            if (_rd is not null)
            {
                _downscale4Set.Release(_rd);
                _dofDownscaleSet.Release(_rd);
                _compositeSet.Release(_rd);
                _sunlayerSet.Release(_rd);
                _addlayerSet.Release(_rd);
                _shaftAddSet.Release(_rd);
                _halolayerSet.Release(_rd);
                _glowHSet.Release(_rd);
                _glowVSet.Release(_rd);
                _highlightPrepSet.Release(_rd);
                _highlightPrepDepth = default;
                _highlightCompositeSet.Release(_rd);
                _highlightCompositeDepth = default;
                for (int i = 0; i < 2; i++)
                {
                    _volShaftsSets[i].Release(_rd);
                    _volMidSets[i].Release(_rd);
                    _volFarSets[i].Release(_rd);
                }
                for (int i = 0; i < _volUpsampleSets.Length; i++)
                {
                    _volUpsampleSets[i].Release(_rd);
                }
            }

            for (int i = 0; i < TrapRingDepth; i++)
            {
                FreeSet(ref _trapRingSets[i]);
                FreeTexture(ref _trapRing[i]);
            }

            _trapRingColour = default;
            FreeTexture(ref _staging);
            FreeTexture(ref _quarter);
            FreeTexture(ref _occl);
            for (int i = 0; i < 2; i++)
            {
                FreeTexture(ref _rays[i]);
                FreeTexture(ref _bloom[i]);
                FreeTexture(ref _dof[i]);
                FreeTexture(ref _glow[i]);
                FreeTexture(ref _shaftHalf[i]);
                FreeTexture(ref _shaftDepthHalf[i]);
                FreeTexture(ref _midShaftHalf[i]);
                FreeTexture(ref _midShaftDepthHalf[i]);
                FreeTexture(ref _farShaftQuarter[i]);
                FreeTexture(ref _farShaftDepthQuarter[i]);
            }

            _shaftHistoryValid = false;
            _midShaftHistoryValid = false;
            _farShaftHistoryValid = false;
            _raysZeroCleared = true;
            _occlZeroCleared = true;
            _bloomZeroCleared = true;

            _glowSize = default;
            _glowLayer = default;
        }
        finally
        {
            _immediateFree = prevImmediate;
        }
    }

    public override void _Notification(int what)
    {
        if (what != NotificationPredelete)
        {
            return;
        }

        // Fallback if caller did not invoke ReleaseNow() before SceneTree shutdown; note that at
        // Quit() time NotificationPredelete can fire after the render thread stops draining CallOnRenderThread.
        ReleaseNow(releaseStaticFallbacks: false);
    }

    /// <summary>
    /// Detaches published globals and frees RD resources deterministically while the render thread is alive.
    /// </summary>
    public void ReleaseNow(bool releaseStaticFallbacks = false)
    {
        if (_disposed && !releaseStaticFallbacks)
        {
            return;
        }

        _disposed = true;
        _ready = false;
        Engine_PostFxRoute.Withdraw(this);

        if (View is >= 0 and < 2 && ReferenceEquals(_publishers[View], this))
        {
            _publishers[View] = null;
            if (View == 0)
            {
                RenderingServer.GlobalShaderParameterSet(GlobalExposureValidName, 0.0f);
            }

            if (!releaseStaticFallbacks && _placeholderTexture is not null && GodotObject.IsInstanceValid(_placeholderTexture))
            {
                RenderingServer.GlobalShaderParameterSet(ExposureGlobal, _placeholderTexture);
            }
            else
            {
                RenderingServer.GlobalShaderParameterSet(ExposureGlobal, default(Variant));
            }
        }

        if (releaseStaticFallbacks)
        {
            if (View == 0)
            {
                RenderingServer.GlobalShaderParameterSet(GlobalExposureValidName, 0.0f);
                RenderingServer.GlobalShaderParameterSet(GlobalExposureName, default(Variant));
                RenderingServer.GlobalShaderParameterSet(GlobalExposureSecondName, default(Variant));
            }
            if (_placeholderTexture is not null && GodotObject.IsInstanceValid(_placeholderTexture))
            {
                _placeholderTexture.Dispose();
            }
            _placeholderTexture = null;
            _globalsRegistered = false;
        }

        WithdrawClassicSky();

        if (_exposureTexture is not null)
        {
            Refii.Core.Engine_RdHealth.ClearTextureRdRidSafely(_exposureTexture);
            _exposureTexture = null;
        }

        // Schedule ReleaseDeviceObjects() on the render thread even if _rd still looks null on the
        // main thread (Initialise() may still be queued ahead of us in CommandQueueMT).
        if (RenderingServer.IsOnRenderThread())
        {
            ReleaseDeviceObjects();
            return;
        }

        Engine_PostFxEffect self = this;
        RenderingServer.CallOnRenderThread(Callable.From(() => self.ReleaseDeviceObjects()));
        if (!releaseStaticFallbacks)
        {
            RenderingServer.ForceSync();
        }
    }

    private void ReleaseDeviceObjects()
    {
        RenderingDevice? rd = RenderingServer.GetRenderingDevice();
        if (_rd is null || rd is null)
        {
            _rd = null;
            return;
        }

        bool prevImmediate = _immediateFree;
        _immediateFree = true;
        try
        {
            FreeClassicPost();
            FreeTargets(immediate: true);
            FreeSet(ref _reduceSet);
            FreeTexture(ref _exposureRd);
            Free(ref _nearestSampler);
            Free(ref _linearSampler);
            Free(ref _linearRepeatSampler);
            FreeTexture(ref _mistNoiseTex);
            FreeTexture(ref _haloFallbackArray);
            Free(ref _haloBuffer);
            FreeTexture(ref _shadowFallbackArray);
        }
        finally
        {
            _immediateFree = prevImmediate;
        }
        Free(ref _shaftBuffer);
        Free(ref _midBuffer);
        Free(ref _farBuffer);
        FreeTexture(ref _farFallbackTex);
        FreeTexture(ref _farFallbackDepthTex);
        Free(ref _highlightBuffer);
        Free(ref _paramsBuffer);
        Free(ref _stateBuffer);
        Free(ref _trapUnitState);
        Free(ref _histogramBuffer);
        Free(ref _compositePipeline);
        Free(ref _gaussPipeline);
        Free(ref _dofDownscalePipeline);
        Free(ref _brightcutPipeline);
        Free(ref _radialPipeline);
        Free(ref _sunlayerPipeline);
        Free(ref _addlayerPipeline);
        Free(ref _highlightPipeline);
        Free(ref _highlightPrepPipeline);
        Free(ref _highlightCompositePipeline);
        Free(ref _halolayerPipeline);
        Free(ref _volShaftsPipeline);
        Free(ref _volFarPipeline);
        Free(ref _volUpsamplePipeline);
        Free(ref _downscale4Pipeline);
        Free(ref _histogramPipeline);
        Free(ref _reducePipeline);
        Free(ref _compositeShader);
        _satMask?.Release();
        _satMask = null;
        Free(ref _gaussShader);
        Free(ref _dofDownscaleShader);
        Free(ref _brightcutShader);
        Free(ref _radialShader);
        Free(ref _sunlayerShader);
        Free(ref _addlayerShader);
        Free(ref _highlightShader);
        Free(ref _highlightPrepShader);
        Free(ref _highlightCompositeShader);
        Free(ref _halolayerShader);
        Free(ref _volShaftsShader);
        Free(ref _volFarShader);
        Free(ref _volUpsampleShader);
        Free(ref _downscale4Shader);
        Free(ref _histogramShader);
        Free(ref _reduceShader);
        _rd = null;
    }

    private Projection UpdateParams(
        float dt, Vector3 sunDirection, Basis camBasis, Projection camProjection,
        bool bloomOn, bool raysOn, bool dofOn)
    {
        Engine_PostFxModel.Derived d = _derived;
        float[] p = _paramsScratch;
        System.Array.Clear(p, 0, p.Length);

        float lockValue = Engine_PostFxParams.ExposureLock
            ? Math.Clamp(Engine_PostFxParams.ExposureLockValue, Engine_PostFxModel.ExposureMin, Engine_PostFxModel.ExposureMax)
            : 0.0f;
        bool snap = _firstFrame || _historyResetSeen != _historyResetGeneration;
        Set(p, 0, dt, snap ? 1.0f : 0.0f, _histogramValid ? 1.0f : 0.0f, lockValue);
        Set(p, 1, d.ExposureSpeed, d.BlackMin, d.MidMin, d.WhiteMin);
        Set(p, 2, d.Pct[0], d.Pct[1], d.Pct[2], d.Knee);
        Set(p, 3, d.ContrastEnhancement, d.ContrastExponent, d.ContrastMaxDeviation, d.WhiteFactor);
        // The classic look is the title's chain: its own operator (PSHADER_POSTPROCESSINGMATERIAL
        // _TONEMAP1) on a scene the materials already exposed, and none of the remaster's lift.
        bool classic = Refii.Models.Engine_ClassicMaterial.Active;
        // `bloom_scale` (BloomGain) rides the BRIGHT term alone, here in bloom.y, not the bloom
        // buffer in the composite: the glow layer (sun and moon discs, fixture halos) joins that
        // same buffer unscaled in brightcut, so at 0 the scene's bloom is gone and the sun still
        // glows. The composite's 2x is the title's rescale and nothing else.
        Set(p, 4,
            d.BloomThresholdAvg,
            classic ? d.BloomFactor : d.BloomFactor * Engine_PostFxParams.BloomGain,
            raysOn ? 6.0f * d.RadialFactor * Engine_PostFxParams.RayGain : 0.0f,
            d.TonemapEnabled ? 1.0f : 0.0f);
        TrySunScreenUv(sunDirection, camBasis, camProjection, out Vector2 sunUv);
        Set(p, 5, sunUv.X, sunUv.Y, d.RadialFalloff, d.RadialMagnification);
        Set(p, 6,
            1.0f / MathF.Max(d.DofNearFocal - d.DofNearPlane, 1e-4f),
            d.DofNearFocal,
            d.DofFarFocal,
            1.0f / MathF.Max(d.DofFarPlane - d.DofFarFocal, 1e-4f));
        bool fableStyle = !classic && Engine_PostFxParams.FableStyleTonemap;
        Set(p, 7, d.DofFarBlur, d.DofNearBlur, dofOn ? 1.0f : 0.0f, classic ? 1.0f : Engine_PostFxParams.DarkLift);
        Set(p, 13, Engine_PostFxParams.DarkLiftOnsetNow, classic ? 0.0f : (float)Engine_PostFxParams.ToneCurveMode,
            Engine_PostFxParams.OutputHeadroom, fableStyle ? 1.0f : 0.0f);
        Set(p, 14, _trapRatio > 0f ? (float)_frameIndex : 0.0f, _trapRatio, classic ? 1.0f : 0.0f, _maskWanted ? 1.0f : 0.0f);
        float wideGamutMode = (!classic && Engine_PostFxParams.OutputHeadroom > 1.001f && Engine_PostFxParams.HdrWideGamut)
            ? (Engine_PostFxParams.HdrWcgScRgb ? 2.0f : 1.0f)
            : 0.0f;
        Set(p, 15, wideGamutMode, 0.0f, 0.0f, 0.0f);
        Set(p, 8, d.Saturation, d.Brightness + 1.0f, d.SaturationMasked, d.BrightnessMasked);

        float gammaRatio = d.Gamma > 0.0f && MathF.Abs(d.Gamma - 1.0f) > 1e-4f ? d.Gamma : 0.0f;
        Set(p, 9,
            1.0f / MathF.Max(d.ColourSensitivity, 1e-4f),
            gammaRatio,
            Math.Clamp(1.0f - d.Darkening, 0.0f, 1.0f),
            1.0f / Engine_PostFxModel.Range);
        Set(p, 10,
            d.TonemapEnabled ? 1.0f : 0.0f,
            dofOn ? 1.0f : 0.0f,
            Engine_PostFxParams.Saturation ? 1.0f : 0.0f,
            bloomOn ? 1.0f : 0.0f);

        Projection inverse = camProjection.Inverse();
        Set(p, 11, inverse.Z.Z, inverse.W.Z, inverse.Z.W, inverse.W.W);
        // c31.x for the title's operator is 2 x TONE_MAPPING_BLOOM_FACTOR (`Render_LitMaterialSubmit_INFERRED`
        // 0x821E5FC0: lfs P+0x4C; fmuls by 2.0) to undo the 0.5 = 1/g_BloomRescaleFactor in brightcut.
        // Both looks: `bloom_scale` is already in the bright term (slot 4.y above).
        float bloomScale = 2.0f * d.BloomFactor;
        Set(p, 12,
            bloomScale,
            d.RadialFactor,
            Engine_PostFxParams.MaterialExposureFollowsApplied ? 1.0f : 0.0f,
            Engine_PostFxParams.BloomThresholdScale);

        System.Buffer.BlockCopy(p, 0, _paramsBytes, 0, ParamsBytes);
        if (!_paramsUploaded || !_paramsBytes.AsSpan().SequenceEqual(_lastParamsBytes))
        {
            System.Buffer.BlockCopy(_paramsBytes, 0, _lastParamsBytes, 0, ParamsBytes);
            _paramsUploaded = true;
            _rd!.BufferUpdate(_paramsBuffer, 0, ParamsBytes, _paramsBytes);
        }
        return inverse;
    }

    private void Reduce()
    {
        Dispatch(_reducePipeline, _reduceSet, null, 1, 1);
    }

    private void Downscale4(Rid colour, Vector2I size)
    {
        if (ClassicPost)
        {
            ClassicDownscale4(colour);
            return;
        }
        RenderingDevice rd = _rd!;
        if (!_downscale4Set.Matches(rd, colour, default))
        {
            _downscale4Set.Replace(rd, colour, default, _downscale4Shader, new RDUniform[]
            {
                Sampler(_linearSampler, colour, 0),
                Image(_quarter, 1),
                Buffer(_stateBuffer, 2),
            });
        }

        Dispatch(
            _downscale4Pipeline,
            _downscale4Set.Set,
            PushDownscale(size, _quarterSize, Refii.Models.Engine_ClassicMaterial.Active),
            (_quarterSize.X + 7) / 8,
            (_quarterSize.Y + 7) / 8);
    }

    private void Radial(int src, Vector2 centre)
    {
        if (ClassicPost)
        {
            ClassicRadial(src, centre);
            return;
        }
        Dispatch(
            _radialPipeline,
            _radialSets[src],
            PushSizeVector(_quarterSize, centre),
            (_quarterSize.X + 7) / 8,
            (_quarterSize.Y + 7) / 8);
    }

    private void Brightcut()
    {
        if (ClassicPost)
        {
            ClassicBrightcut();
            return;
        }
        Dispatch(
            _brightcutPipeline,
            _brightcutSet,
            PushSizeFloats(_quarterSize, 0.0f, 0.0f),
            (_quarterSize.X + 7) / 8,
            (_quarterSize.Y + 7) / 8);
    }

    private void DofDownscale(Rid colour, Rid depth, Vector2I size, Projection inverse)
    {
        RenderingDevice rd = _rd!;
        if (!_dofDownscaleSet.Matches(rd, colour, depth))
        {
            _dofDownscaleSet.Replace(rd, colour, depth, _dofDownscaleShader, new RDUniform[]
            {
                Image(colour, 0),
                Image(_dof[1], 1),
                Buffer(_stateBuffer, 2),
                Sampler(_nearestSampler, depth, 3),
            });
        }

        byte[] push = PushSizeDepth(size, inverse);
        BitConverter.TryWriteBytes(push.AsSpan(8), _quarterSize.X);
        BitConverter.TryWriteBytes(push.AsSpan(12), _quarterSize.Y);
        Dispatch(_dofDownscalePipeline, _dofDownscaleSet.Set, push,
            (_quarterSize.X + 7) / 8, (_quarterSize.Y + 7) / 8);
    }

    private void Gauss(Rid set, Rid src, Rid dst, Vector2I direction, float[] weights)
    {
        if (ClassicPost)
        {
            ClassicGauss(src, dst, direction, weights);
            return;
        }
        Dispatch(
            _gaussPipeline,
            set,
            PushGauss(_quarterSize, direction, weights),
            (_quarterSize.X + 7) / 8,
            (_quarterSize.Y + 7) / 8);
    }

    private void Histogram()
    {
        if (ClassicPost)
        {
            ClassicHistogram();
            return;
        }
        Dispatch(
            _histogramPipeline,
            _histogramSet,
            PushSizeFloats(_quarterSize, 0.0f, 0.0f),
            (_quarterSize.X + 15) / 16,
            (_quarterSize.Y + 15) / 16);
    }

    /// <summary>
    /// Records this frame's composited colour into the ring, at quarter resolution and with
    /// the exposure already applied, so a dump shows what the player saw.
    /// </summary>
    private void TrapCapture(Rid colour, Vector2I size)
    {
        RenderingDevice rd = _rd!;
        if (!_trapUnitState.IsValid || !_trapRing[0].IsValid)
        {
            return;
        }

        if (colour != _trapRingColour)
        {
            for (int i = 0; i < TrapRingDepth; i++)
            {
                FreeSet(ref _trapRingSets[i]);
                _trapRingSets[i] = rd.UniformSet(new RDUniform[]
                {
                    Sampler(_linearSampler, colour, 0),
                    Image(_trapRing[i], 1),
                    Buffer(_trapUnitState, 2),
                }, _downscale4Shader, 0);
            }

            _trapRingColour = colour;
        }

        int slot = _trapRingNext;
        _trapRingNext = (slot + 1) % TrapRingDepth;
        _trapRingFrame[slot] = _frameIndex;
        Dispatch(
            _downscale4Pipeline,
            _trapRingSets[slot],
            PushDownscale(size, _quarterSize, false),
            (_quarterSize.X + 7) / 8,
            (_quarterSize.Y + 7) / 8);
    }

    /// <summary>
    /// Reads the trap's four scalars back every TrapPollFrames frames (a device stall, which
    /// is why it is not every frame) and writes the ring on a new hit or on request.
    /// </summary>
    /// <remarks>
    /// A hit at reduce frame F compared the histogram of frame F-1 with that of F-2, so the
    /// frame that changed is F-1; a one-frame flicker trips twice (the drop and the recovery),
    /// and the recovery's hit is the one still recorded when the poll comes round. Both are in
    /// the ring either way; trap.txt says which frames to look at first.
    /// </remarks>
    private void TrapPoll()
    {
        bool manual = _trapDumpRequested;
        if (!manual && _frameIndex % TrapPollFrames != 0)
        {
            return;
        }

        _trapDumpRequested = false;
        byte[] bytes = _rd!.BufferGetData(
            _stateBuffer, (uint)(Engine_PostFxState.TrapPrevMean * sizeof(float)), 4 * sizeof(float));
        if (bytes.Length < 4 * sizeof(float))
        {
            return;
        }

        float hitFrame = BitConverter.ToSingle(bytes, 4);
        float hitMean = BitConverter.ToSingle(bytes, 8);
        float hitPrev = BitConverter.ToSingle(bytes, 12);
        bool hit = hitFrame > _trapLastHitFrame;
        if (!hit && !manual)
        {
            return;
        }

        _trapLastHitFrame = Math.Max(hitFrame, _trapLastHitFrame);
        TrapDump(hit ? (long)hitFrame : -1, hitMean, hitPrev, manual);
    }

    private void TrapDump(long hitFrame, float hitMean, float hitPrev, bool manual)
    {
        string dir = System.IO.Path.Combine(
            OS.GetUserDataDir(), "flicker", $"{DateTime.Now:yyyyMMdd-HHmmss}-f{_frameIndex}");
        try
        {
            System.IO.Directory.CreateDirectory(dir);
        }
        catch (Exception e)
        {
            GD.PrintErr($"[postfx] flicker trap: cannot create {dir}: {e.Message}");
            return;
        }

        // The texture reads must happen on this thread, inside the frame; the conversion, the
        // PNGs and the summary go to a worker, so an armed trap never holds the frame.
        var frames = new List<(long Frame, byte[] Data)>(TrapRingDepth);
        for (int k = 0; k < TrapRingDepth; k++)
        {
            int slot = (_trapRingNext + k) % TrapRingDepth;
            long frame = _trapRingFrame[slot];
            if (frame <= 0 || !_trapRing[slot].IsValid)
            {
                continue;
            }

            frames.Add((frame, _rd!.TextureGetData(_trapRing[slot], 0)));
        }

        Vector2I quarter = _quarterSize;
        Vector2I full = _fullSize;
        float ratio = _trapRatio;
        long dumpedAt = _frameIndex;
        System.Threading.Tasks.Task.Run(() =>
        {
            int written = 0;
            long first = long.MaxValue;
            long last = 0;
            foreach ((long frame, byte[] data) in frames)
            {
                var image = Godot.Image.CreateFromData(
                    quarter.X, quarter.Y, false, Godot.Image.Format.Rgbah, data);
                image.Convert(Godot.Image.Format.Rgba8);
                if (image.SavePng(System.IO.Path.Combine(dir, $"frame_{frame:D8}.png")) == Error.Ok)
                {
                    written++;
                    first = Math.Min(first, frame);
                    last = Math.Max(last, frame);
                }
            }

            string why = hitFrame >= 0
                ? $"hit at reduce frame {hitFrame}: mean {hitPrev:0.####} -> {hitMean:0.####} " +
                  $"(x{(hitPrev > 0f ? hitMean / hitPrev : 0f):0.##}); look at frames " +
                  $"{hitFrame - 2} and {hitFrame - 1} first"
                : "no hit recorded";
            string summary = $"flicker trap ratio x{ratio:0.##}, {(manual ? "on request" : "automatic")}; " +
                $"{why}; {written} frame(s) {first}..{last} at {quarter.X}x{quarter.Y}, " +
                $"internal {full.X}x{full.Y}, dumped at frame {dumpedAt}";
            try
            {
                System.IO.File.WriteAllText(System.IO.Path.Combine(dir, "trap.txt"), summary + "\n");
            }
            catch (Exception e)
            {
                GD.PrintErr($"[postfx] flicker trap: cannot write trap.txt: {e.Message}");
            }

            _trapLastDump = dir;
            GD.Print($"[postfx] {summary} -> {dir}");
        });
    }

    private void Dispatch(Rid pipeline, Rid uniformSet, byte[]? push, int groupsX, int groupsY)
    {
        if (Refii.Core.Engine_RdHealth.IsDeviceLost || !pipeline.IsValid || !uniformSet.IsValid)
        {
            return;
        }

        if (_batchList >= 0)
        {
            if (_batchHasDispatch)
            {
                _rd!.ComputeListAddBarrier(_batchList);
            }

            _rd!.ComputeListBindComputePipeline(_batchList, pipeline);
            _rd.ComputeListBindUniformSet(_batchList, uniformSet, 0);
            if (push is not null)
            {
                _rd.ComputeListSetPushConstant(_batchList, push, (uint)push.Length);
            }

            _rd.ComputeListDispatch(_batchList, (uint)groupsX, (uint)groupsY, 1);
            _batchHasDispatch = true;
            return;
        }

        long list = _rd!.ComputeListBegin();
        _rd.ComputeListBindComputePipeline(list, pipeline);
        _rd.ComputeListBindUniformSet(list, uniformSet, 0);
        if (push is not null)
        {
            _rd.ComputeListSetPushConstant(list, push, (uint)push.Length);
        }

        _rd.ComputeListDispatch(list, (uint)groupsX, (uint)groupsY, 1);
        _rd.ComputeListEnd();
    }

}
