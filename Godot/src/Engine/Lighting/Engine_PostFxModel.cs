using System;
using Refii.Level;

namespace Refii.Lighting;

public static class Engine_PostFxModel
{
    public const int Bins = 512;
    public const float Range = 4.0f;
    public const int CurveSize = 512;
    public const float ExposureMin = 1.0f;
    public const float ExposureMax = 16.0f;
    public const float ExposureBlend = 0.05f;
    public const int GaussianTaps = 7;
    public const float SdrKneeY = 0.58f;
    public const float HdrKneeY = 0.80f;
    public const float MinWhiteX = 2.0f;
    public const float PeakToneBlend = 0.35f;
    public const float HdrPeakToneBlend = 0.08f;
    public const float HdrPivotX = 0.22f;
    public const float HdrTargetSlope = 1.40f;
    public const float HdrSlopeKnee = 0.20f;
    public const float HdrShoulderFraction = 0.62f;
    public const float HdrBlendCeiling = 1.35f;
    public const float HdrEmissionBoostFraction = 0.65f;
    public const float HdrEmissionBoostMax = 4.0f;

    private const float Pi = 3.14159265358979f;

    /// <summary>How the post-fx chain reaches the scene's colour layer.</summary>
    public enum ColourRoute
    {
        /// <summary>The chain cannot run on this colour layer; it is skipped for the frame.</summary>
        Unusable,

        /// <summary>The colour layer is a storage image and every pass binds it directly.</summary>
        Direct,

        /// <summary>
        /// The colour layer is not a storage image, so the chain runs on an owned rgba16f copy:
        /// the MSAA colour is resolved into it, and the result is copied back at the end.
        /// </summary>
        Staged,
    }

    /// <summary>
    /// Picks the route from the colour layer's actual format and usage bits rather than from
    /// what the renderer is expected to allocate.
    ///
    /// Callers must pass <c>msaa: false</c> to <c>RenderSceneBuffersRD.GetColorLayer(view, false)</c>
    /// so Godot returns the resolved single-sample <c>RB_TEX_COLOR</c> target (<c>StorageBit</c> ->
    /// <see cref="ColourRoute.Direct"/> on Forward+, or <c>CanCopyToBit</c> without <c>StorageBit</c>
    /// -> <see cref="ColourRoute.Staged"/> on Mobile/drivers without storage on resolve targets).
    /// Note: the legacy 1-arg <c>GetColorLayer(view)</c> compat overload returns
    /// <c>RB_TEX_COLOR_MSAA</c> whenever MSAA is enabled, which lacks both <c>StorageBit</c> and
    /// <c>CanCopyToBit</c> and falsely forces <see cref="ColourRoute.Unusable"/>.
    /// </summary>
    /// <param name="format">The colour layer's data format.</param>
    /// <param name="colourUsage">The colour layer's usage bits.</param>
    /// <param name="msaaUsage">The MSAA colour layer's usage bits, or null when MSAA is off.</param>
    /// <returns>The route the chain must take this frame.</returns>
    public static ColourRoute ChooseColourRoute(
        Godot.RenderingDevice.DataFormat format,
        Godot.RenderingDevice.TextureUsageBits colourUsage,
        Godot.RenderingDevice.TextureUsageBits? msaaUsage)
    {
        if (format != Godot.RenderingDevice.DataFormat.R16G16B16A16Sfloat)
        {
            return ColourRoute.Unusable;
        }

        if ((colourUsage & Godot.RenderingDevice.TextureUsageBits.StorageBit) != 0)
        {
            return ColourRoute.Direct;
        }

        // Staging needs the MSAA source to be resolvable (copy-from) and the scene layer to take
        // the result back (copy-to). Without MSAA there is nothing to resolve from, and a
        // non-MSAA layer without copy-from cannot be read into the staging texture either.
        bool canResolve = msaaUsage is { } msaa &&
            (msaa & Godot.RenderingDevice.TextureUsageBits.CanCopyFromBit) != 0;
        bool canWriteBack = (colourUsage & Godot.RenderingDevice.TextureUsageBits.CanCopyToBit) != 0;
        return canResolve && canWriteBack ? ColourRoute.Staged : ColourRoute.Unusable;
    }

    public sealed class Derived
    {
        public bool TonemapEnabled = true;
        public float[] SunUv = { 0.5f, 0.5f };
        public float ExposureSpeed = 0.01f;
        public float BlackMin = 0.1f;
        public float MidMin = 0.3f;
        public float WhiteMin = 0.6f;
        public float Knee = 0.36f;
        public float ColourSensitivity = 0.15f;
        public float[] Pct = { 0.01f, 0.5f, 0.99f };
        public float ContrastEnhancement;
        public float ContrastExponent = 2.0f;
        public float ContrastMaxDeviation = 32.0f;
        public float BloomFactor = 1.0f;
        public float BloomThresholdAvg = 0.9f;
        public float WhiteFactor = 0.9f;
        public float BloomBlurSize = 4.0f;
        public float[] InverseBloom = { 0.2f, 0.01f, 0.0f };
        public float RadialFactor = 0.2f;
        public float RadialFalloff = 0.87f;
        public float RadialMagnification = 0.935f;
        public float RadialBlurSize = 1.4f;
        public float RadialBlurIntensity = 0.9f;
        public float Saturation;
        public float SaturationMasked;
        public float Brightness;
        public float BrightnessMasked;
        public float Darkening;
        public float DarkeningParam;
        public float Gamma = 1.0f;
        public float DofNearPlane = 1.0f;
        public float DofNearFocal = 5.0f;
        public float DofFarFocal = 6.0f;
        public float DofFarPlane = 60.0f;
        public float DofNearBlur;
        public float DofFarBlur;

        public void CopyFrom(Derived o)
        {
            TonemapEnabled = o.TonemapEnabled;
            SunUv[0] = o.SunUv[0];
            SunUv[1] = o.SunUv[1];
            ExposureSpeed = o.ExposureSpeed;
            BlackMin = o.BlackMin;
            MidMin = o.MidMin;
            WhiteMin = o.WhiteMin;
            Knee = o.Knee;
            ColourSensitivity = o.ColourSensitivity;
            Pct[0] = o.Pct[0];
            Pct[1] = o.Pct[1];
            Pct[2] = o.Pct[2];
            ContrastEnhancement = o.ContrastEnhancement;
            ContrastExponent = o.ContrastExponent;
            ContrastMaxDeviation = o.ContrastMaxDeviation;
            BloomFactor = o.BloomFactor;
            BloomThresholdAvg = o.BloomThresholdAvg;
            WhiteFactor = o.WhiteFactor;
            BloomBlurSize = o.BloomBlurSize;
            InverseBloom[0] = o.InverseBloom[0];
            InverseBloom[1] = o.InverseBloom[1];
            InverseBloom[2] = o.InverseBloom[2];
            RadialFactor = o.RadialFactor;
            RadialFalloff = o.RadialFalloff;
            RadialMagnification = o.RadialMagnification;
            RadialBlurSize = o.RadialBlurSize;
            RadialBlurIntensity = o.RadialBlurIntensity;
            Saturation = o.Saturation;
            SaturationMasked = o.SaturationMasked;
            Brightness = o.Brightness;
            BrightnessMasked = o.BrightnessMasked;
            Darkening = o.Darkening;
            DarkeningParam = o.DarkeningParam;
            Gamma = o.Gamma;
            DofNearPlane = o.DofNearPlane;
            DofNearFocal = o.DofNearFocal;
            DofFarFocal = o.DofFarFocal;
            DofFarPlane = o.DofFarPlane;
            DofNearBlur = o.DofNearBlur;
            DofFarBlur = o.DofFarBlur;
        }
    }

    private static float Clampf(float v, float lo, float hi) => MathF.Min(MathF.Max(v, lo), hi);

    public static void Derive(
        ToneMapTheme t, bool tonemapEnabled, float[]? sunUv,
        float darkening, float darkeningParam, float gamma, Derived o)
    {
        float[] v = t.V;
        o.TonemapEnabled = tonemapEnabled;
        o.SunUv[0] = sunUv is not null ? sunUv[0] : 0.5f;
        o.SunUv[1] = sunUv is not null ? sunUv[1] : 0.5f;
        o.ExposureSpeed = v[(int)ToneMapParam.ExposureSpeed];

        float cc = v[(int)ToneMapParam.ContrastClamping];
        float minUb = v[(int)ToneMapParam.MinLumUpperBound];
        o.BlackMin = ((1.0f - minUb) * (1.0f - cc)) + minUb;
        o.MidMin = v[(int)ToneMapParam.AvgLumLowerBound] * cc;
        o.WhiteMin = v[(int)ToneMapParam.MaxLumLowerBound] * cc;

        o.Knee = MathF.Exp((v[(int)ToneMapParam.MiddleGray] * 10.0f) - 6.0f);
        o.ColourSensitivity = v[(int)ToneMapParam.ColourSensitivityThreshold];

        float k = v[(int)ToneMapParam.Contrast];
        float pmin = v[(int)ToneMapParam.MinLumPct];
        float pavg = v[(int)ToneMapParam.AvgLumPct];
        float pmax = v[(int)ToneMapParam.MaxLumPct];
        o.Pct[0] = pmin + ((pavg - pmin) * k);
        o.Pct[1] = pavg;
        o.Pct[2] = pavg + ((pmax - pavg) * (1.0f - k));

        o.ContrastEnhancement = v[(int)ToneMapParam.ContrastEnhancement];
        o.ContrastExponent = v[(int)ToneMapParam.ContrastEnhancementExponent];
        o.ContrastMaxDeviation = v[(int)ToneMapParam.ContrastMaxDeviation];
        o.BloomFactor = v[(int)ToneMapParam.BloomFactor];
        o.BloomThresholdAvg = v[(int)ToneMapParam.BloomThresholdAvgFactor];
        o.WhiteFactor = 0.9f;
        o.BloomBlurSize = Clampf(v[(int)ToneMapParam.BloomBlurSize], 1.0f, 4.0f);
        o.InverseBloom[0] = v[(int)ToneMapParam.InverseBloomThreshold];
        o.InverseBloom[1] = v[(int)ToneMapParam.InverseBloomDarkeningFactor];
        o.InverseBloom[2] = v[(int)ToneMapParam.InverseBloomStrength];
        o.RadialFactor = v[(int)ToneMapParam.RadialBlurFactor];
        o.RadialFalloff = v[(int)ToneMapParam.RadialBlurFalloff];
        o.RadialMagnification = v[(int)ToneMapParam.RadialBlurMagnification];
        o.RadialBlurSize = v[(int)ToneMapParam.RadialBlurBlurSize];
        o.RadialBlurIntensity = v[(int)ToneMapParam.RadialBlurBlurIntensity];
        o.Saturation = v[(int)ToneMapParam.Saturation];
        o.SaturationMasked = v[(int)ToneMapParam.SaturationMasked];
        o.Brightness = v[(int)ToneMapParam.Brightness];
        o.BrightnessMasked = v[(int)ToneMapParam.BrightnessMasked];
        o.Darkening = darkening;
        o.DarkeningParam = darkeningParam;
        o.Gamma = gamma;
        o.DofNearPlane = v[(int)ToneMapParam.DofNearPlane];
        o.DofNearFocal = v[(int)ToneMapParam.DofNearFocalPlane];
        o.DofFarFocal = v[(int)ToneMapParam.DofFarFocalPlane];
        o.DofFarPlane = v[(int)ToneMapParam.DofFarPlane];
        o.DofNearBlur = v[(int)ToneMapParam.DofNearBlur];
        o.DofFarBlur = v[(int)ToneMapParam.DofFarBlur];
    }

    public static void FixedGaussianWeights(float sigma, float[] outWeights)
    {
        float sg = MathF.Max(sigma, 1e-4f);
        Span<float> g = stackalloc float[GaussianTaps];
        for (int i = 0; i < GaussianTaps; i++)
        {
            float x = i;
            g[i] = MathF.Exp(-(x * x) / (2.0f * sg * sg)) / (MathF.Sqrt(2.0f * Pi) * sg);
        }

        float norm = g[0];
        for (int i = 1; i < GaussianTaps; i++)
        {
            norm += 2.0f * g[i];
        }

        for (int i = 0; i < GaussianTaps; i++)
        {
            outWeights[i] = g[i] / MathF.Max(norm, 1e-8f);
        }
    }

    public static float Luminance(float r, float g, float b) =>
        (0.2125f * r) + (0.7154f * g) + (0.0721f * b);

    /// <summary>
    /// Computes <c>1 / W_x^2</c> in curve space (<c>x = l_exp * knee_n / prev_exp</c>) where
    /// <c>W_x = max((smWhite - smBlack) * knee_n, 2.0)</c>, preventing Extended Reinhard from
    /// becoming super-linear when <c>smWhite - smBlack &lt; 1.0</c>.
    /// </summary>
    public static float ComputeInvWhiteSq(float smBlack, float smMid, float smWhite, float knee)
    {
        float kneeN = knee / MathF.Max(smMid - smBlack, 1e-4f);
        float wb = MathF.Max(smWhite - smBlack, 1e-4f);
        float whiteX = MathF.Max(wb * kneeN, MinWhiteX);
        return 1.0f / (whiteX * whiteX);
    }

    /// <summary>
    /// Unified C1 exponential highlight shoulder applied in curve output space (<c>curved &gt; knee</c>)
    /// for both SDR (<c>headroom == 1.0</c>, <c>knee = 0.58</c>) and HDR (<c>headroom &gt; 1.0</c>, <c>knee = 0.80</c>).
    /// </summary>
    public static float FableShoulder(float curved, float headroom)
    {
        float knee = headroom > 1.001f ? HdrKneeY : SdrKneeY;
        if (curved <= knee)
        {
            return curved;
        }

        float room = MathF.Max(headroom - knee, 1e-4f);
        return knee + (room * (1.0f - MathF.Exp(-(curved - knee) / room)));
    }

    /// <summary>
    /// Computes the display-adaptive legacy HDR emission boost multiplier from the display headroom
    /// (<c>1.0</c> in SDR; <c>2.52x</c> at <c>3.33x</c> headroom [300w/1000p]; <c>3.60x</c> at <c>5.0x</c> [200w/1000p]).
    /// </summary>
    public static float ComputeEmissionBoost(float headroom) =>
        Math.Clamp(1.0f + (HdrEmissionBoostFraction * MathF.Max(headroom - 1.0f, 0.0f)), 1.0f, HdrEmissionBoostMax);

    /// <summary>The ACES fitted curve: a toe that reaches black and a shoulder that rolls off.</summary>
    public static float FableFilmic(float u) =>
        Math.Clamp((u * ((2.51f * u) + 0.03f)) / ((u * ((2.43f * u) + 0.59f)) + 0.14f), 0.0f, 1.0f);

    /// <summary>
    /// Exact derivative of <see cref="FableFilmic"/> with respect to pre-0.6x exposed input <c>x</c>.
    /// </summary>
    public static float FableFilmicDerivAtX(float x)
    {
        const float Eps = 1e-4f;
        return (FableFilmic((x + Eps) * 0.6f) - FableFilmic(MathF.Max(x - Eps, 0.0f) * 0.6f)) / (2.0f * Eps);
    }

    /// <summary>The legacy 2008 extended Reinhard curve with white point.</summary>
    public static float FableReinhard(float x, float invWhiteSq) =>
        ((x * invWhiteSq) + 1.0f) * x / (x + 1.0f);

    /// <summary>Exact analytic derivative of <see cref="FableReinhard"/> with respect to <paramref name="x"/>.</summary>
    public static float FableReinhardDeriv(float x, float invWhiteSq)
    {
        float denom = x + 1.0f;
        return (1.0f + (2.0f * invWhiteSq * x) + (invWhiteSq * x * x)) / (denom * denom);
    }

    /// <summary>Smooth hermite blend factor over display headroom <c>[1.0, 1.35]</c>.</summary>
    public static float FableHdrBlend(float headroom)
    {
        float t = Math.Clamp((headroom - 1.0f) / (HdrBlendCeiling - 1.0f), 0.0f, 1.0f);
        return t * t * (3.0f - (2.0f * t));
    }

    /// <summary>
    /// Shared C1 HDR headroom expansion + exponential highlight shoulder used across both Fable and Filmic
    /// tone curves. Anchors shadows and midtones (<paramref name="x"/> &lt;= <paramref name="pivotX"/>) identically to
    /// <paramref name="sdrVal"/>, then smoothly releases the SDR shoulder slope into display headroom.
    /// </summary>
    public static float FableHdrExpandShoulder(
        float x,
        float sdrVal,
        float pivotX,
        float pivotY,
        float pivotSlope,
        float headroom)
    {
        if (headroom <= 1.001f || x <= pivotX)
        {
            return sdrVal;
        }

        float dx = x - pivotX;
        float sHi = MathF.Max(pivotSlope, HdrTargetSlope);
        float u = (sHi * dx) - ((sHi - pivotSlope) * HdrSlopeKnee * MathF.Log(1.0f + (dx / HdrSlopeKnee)));
        float yLin = pivotY + u;
        float yK = Math.Clamp(HdrShoulderFraction * headroom, 0.85f, MathF.Max(headroom - 0.15f, 0.85f));
        float hdr;
        if (yLin <= yK)
        {
            hdr = yLin;
        }
        else
        {
            float rK = MathF.Max(headroom - yK, 1e-4f);
            hdr = headroom - (rK * MathF.Exp(-(yLin - yK) / rK));
        }

        float blend = FableHdrBlend(headroom);
        return blend >= 1.0f ? hdr : sdrVal + ((hdr - sdrVal) * blend);
    }

    /// <summary>
    /// Scene-referred Fable tone curve spanning SDR (<paramref name="headroom"/> == 1.0) and HDR displays.
    /// Anchors shadows and midtones (<c>x &lt;= 0.25</c>) identically to SDR paper white while releasing
    /// Extended Reinhard's <c>1/W_x^2</c> highlight crush via <see cref="FableHdrExpandShoulder"/>.
    /// </summary>
    public static float FableToneCurve(float x, float invWhiteSq, float headroom)
    {
        float safeX = MathF.Max(x, 0.0f);
        float sdr = FableShoulder(FableReinhard(safeX, invWhiteSq), 1.0f);
        return FableHdrExpandShoulder(
            safeX,
            sdr,
            HdrPivotX,
            FableReinhard(HdrPivotX, invWhiteSq),
            FableReinhardDeriv(HdrPivotX, invWhiteSq),
            headroom);
    }

    /// <summary>
    /// Scene-referred ACES Filmic tone curve spanning SDR (<paramref name="headroom"/> == 1.0) and HDR displays,
    /// sharing <see cref="FableHdrExpandShoulder"/> so Filmic delivers the same highlight headroom as Fable.
    /// </summary>
    public static float FableFilmicHdr(float x, float headroom)
    {
        float safeX = MathF.Max(x, 0.0f);
        float sdr = FableFilmic(safeX * 0.6f);
        return FableHdrExpandShoulder(
            safeX,
            sdr,
            HdrPivotX,
            FableFilmic(HdrPivotX * 0.6f),
            FableFilmicDerivAtX(HdrPivotX),
            headroom);
    }

    private static float AllenWpCurveScalar(float x, float headroom)
    {
        const float Cross = 0.18f;
        const float Contrast = 1.22f;
        // a = Cross^(Contrast - 1) * (1 - Cross) gives exact C0 match at x == Cross;
        // baseSlope = Contrast * (1 - Cross) gives exact C1 derivative continuity in SDR,
        // relaxing smoothly to 1.34 in HDR so AgX hits the same highlight peaks as Fable & Filmic.
        float safeX = MathF.Max(x, 0.0f);
        if (safeX <= Cross)
        {
            float a = MathF.Pow(Cross, Contrast - 1.0f) * (1.0f - Cross);
            float xc = MathF.Pow(safeX, Contrast);
            return xc / (xc + a);
        }

        float baseSlope = Contrast * (1.0f - Cross);
        float slope = baseSlope + ((1.34f - baseSlope) * FableHdrBlend(headroom));
        float shoulderMax = MathF.Max(headroom - Cross, 1e-4f);
        return Cross + (shoulderMax * (1.0f - MathF.Exp(-((safeX - Cross) * slope) / shoulderMax)));
    }

    /// <summary>
    /// Scene-referred AgX + AllenWP HDR tone mapper (Godot 4.7.1 inset/outset) with HDR highlight
    /// slope parity, vivid wide-gamut headroom preservation, and optional negative scRGB output.
    /// </summary>
    public static Godot.Vector3 AgxHdr(Godot.Vector3 col, float headroom) =>
        AgxHdr(col, headroom, allowNegativeScRgb: false);

    /// <summary>Converts linear Rec.709 / sRGB coordinates into linear ITU-R BT.2020 primaries.</summary>
    public static Godot.Vector3 Rec709ToRec2020(Godot.Vector3 c) => new(
        (0.6274040f * c.X) + (0.3292820f * c.Y) + (0.0433136f * c.Z),
        (0.0690970f * c.X) + (0.9195400f * c.Y) + (0.0113612f * c.Z),
        (0.0163916f * c.X) + (0.0880132f * c.Y) + (0.8955950f * c.Z));

    /// <summary>Converts linear ITU-R BT.2020 coordinates back into linear scRGB (Rec.709 primaries).</summary>
    public static Godot.Vector3 Rec2020ToRec709(Godot.Vector3 c) => new(
        (1.6604910f * c.X) - (0.5876411f * c.Y) - (0.0728499f * c.Z),
        (-0.1245505f * c.X) + (1.1328999f * c.Y) - (0.0083494f * c.Z),
        (-0.0181508f * c.X) - (0.1005789f * c.Y) + (1.1187297f * c.Z));

    /// <summary>
    /// Clamps linear scRGB strictly inside physical Rec.2020 (<c>c2020 &gt;= 0</c>) when
    /// <paramref name="allowNegativeScRgb"/> is true, or strictly inside non-negative Rec.709 <c>[0, headroom]</c>.
    /// </summary>
    public static Godot.Vector3 ClampRec2020ScRgb(Godot.Vector3 col, float headroom, bool allowNegativeScRgb)
    {
        float safeH = MathF.Max(headroom, 1.0f);
        if (!allowNegativeScRgb)
        {
            return new Godot.Vector3(
                Math.Clamp(col.X, 0.0f, safeH),
                Math.Clamp(col.Y, 0.0f, safeH),
                Math.Clamp(col.Z, 0.0f, safeH));
        }

        Godot.Vector3 c2020 = Rec709ToRec2020(col);
        c2020 = new Godot.Vector3(MathF.Max(c2020.X, 0.0f), MathF.Max(c2020.Y, 0.0f), MathF.Max(c2020.Z, 0.0f));
        Godot.Vector3 scRgb = Rec2020ToRec709(c2020);
        return new Godot.Vector3(MathF.Min(scRgb.X, safeH), MathF.Min(scRgb.Y, safeH), MathF.Min(scRgb.Z, safeH));
    }

    public static Godot.Vector3 AgxHdr(Godot.Vector3 col, float headroom, bool allowNegativeScRgb)
    {
        float safeH = MathF.Max(headroom, 1.0f);
        float r = MathF.Max(col.X, 0.0f);
        float g = MathF.Max(col.Y, 0.0f);
        float b = MathF.Max(col.Z, 0.0f);

        float insetBlend = 1.0f - (0.48f * FableHdrBlend(safeH));

        // Godot 4.7.1 rec709_to_rec2020_agx_inset_matrix (rows normalized to 1 for white preservation):
        float irMat = (0.54481475f * r) + (0.37378740f * g) + (0.08139786f * b);
        float igMat = (0.14041695f * r) + (0.75413755f * g) + (0.10544550f * b);
        float ibMat = (0.08881042f * r) + (0.17887176f * g) + (0.73231782f * b);

        float ir = r + ((irMat - r) * insetBlend);
        float ig = g + ((igMat - g) * insetBlend);
        float ib = b + ((ibMat - b) * insetBlend);

        float cr = MathF.Min(AllenWpCurveScalar(ir, safeH), safeH);
        float cg = MathF.Min(AllenWpCurveScalar(ig, safeH), safeH);
        float cb = MathF.Min(AllenWpCurveScalar(ib, safeH), safeH);

        // Godot 4.7.1 agx_outset_rec2020_to_rec709_matrix:
        float orMat = (1.96488741f * cr) - (0.85598850f * cg) - (0.10889892f * cb);
        float ogMat = (-0.29931336f * cr) + (1.32639796f * cg) - (0.02708460f * cb);
        float obMat = (-0.16435274f * cr) - (0.23818397f * cg) + (1.40253671f * cb);

        float orVal = cr + ((orMat - cr) * insetBlend);
        float ogVal = cg + ((ogMat - cg) * insetBlend);
        float obVal = cb + ((obMat - cb) * insetBlend);

        return ClampRec2020ScRgb(new Godot.Vector3(orVal, ogVal, obVal), safeH, allowNegativeScRgb);
    }

    private static float SmoothStep(float edge0, float edge1, float v)
    {
        float t = Math.Clamp((v - edge0) / (edge1 - edge0), 0.0f, 1.0f);
        return t * t * (3.0f - (2.0f * t));
    }

    /// <summary>
    /// HDR 3D Color Volume &amp; Wide Color Gamut expansion bounded strictly inside physical Rec.2020.
    /// When <paramref name="allowNegativeScRgb"/> is false (stock Godot whose <c>blit.glsl</c> clamps at 0.0),
    /// analytically caps expansion inside <c>[0, headroom]</c>. When true, guards warm sunlit diffuse
    /// midtones while unlocking sapphire Rec.2020/P3 blue for moonlight, water, and arcane magic.
    /// </summary>
    public static Godot.Vector3 FableHdrColorVolume(Godot.Vector3 col, float headroom, float strength) =>
        FableHdrColorVolume(col, headroom, strength, allowNegativeScRgb: false);

    public static Godot.Vector3 FableHdrColorVolume(
        Godot.Vector3 col,
        float headroom,
        float strength,
        bool allowNegativeScRgb)
    {
        float safeH = MathF.Max(headroom, 1.0f);
        float r = MathF.Max(col.X, 0.0f);
        float g = MathF.Max(col.Y, 0.0f);
        float b = MathF.Max(col.Z, 0.0f);
        float peak = MathF.Max(r, MathF.Max(g, b));
        if (peak <= 1e-4f || strength <= 1e-4f || safeH <= 1.001f)
        {
            return new Godot.Vector3(MathF.Min(r, safeH), MathF.Min(g, safeH), MathF.Min(b, safeH));
        }

        float minC = MathF.Min(r, MathF.Min(g, b));
        float chroma = (peak - minC) / peak;
        float lum709 = Luminance(r, g, b);
        float stim = MathF.Max(lum709, peak * 0.92f);

        float warmChroma = Math.Clamp((r - b) / peak, 0.0f, 1.0f);
        float ryPos = (g - b) / MathF.Max(r - b, 1e-4f);
        float yoT = SmoothStep(0.30f, 0.52f, ryPos);
        float warmYo = warmChroma * yoT;
        float warmFire = warmChroma * (1.0f - yoT);
        float coolBc = Math.Clamp((b - MathF.Max(r, g * 0.78f)) / peak, 0.0f, 1.0f);

        float eLo = 0.16f + ((0.62f - 0.16f) * warmYo);
        float eHi = 0.68f + ((1.30f - 0.68f) * warmYo);
        eLo += (0.20f - eLo) * warmFire;
        eHi += (0.65f - eHi) * warmFire;
        eLo += (0.035f - eLo) * coolBc;
        eHi += (0.22f - eHi) * coolBc;

        float energyW = SmoothStep(eLo, eHi, stim);
        float chromaW = SmoothStep(0.16f, 0.65f, chroma);
        float maxGain = 0.70f + ((0.30f - 0.70f) * warmYo) + (0.22f * warmFire) + (0.45f * coolBc);
        float expand = maxGain * strength * energyW * chromaW;
        if (expand <= 1e-4f)
        {
            return new Godot.Vector3(MathF.Min(r, safeH), MathF.Min(g, safeH), MathF.Min(b, safeH));
        }

        if (!allowNegativeScRgb)
        {
            if (lum709 > minC + 1e-5f)
            {
                float maxSafeExpand = MathF.Max((lum709 / (lum709 - minC)) - 1.0f, 0.0f);
                expand = MathF.Min(expand, maxSafeExpand * 0.95f);
            }

            float scale709 = 1.0f + expand;
            return new Godot.Vector3(
                Math.Clamp(lum709 + ((r - lum709) * scale709), 0.0f, safeH),
                Math.Clamp(lum709 + ((g - lum709) * scale709), 0.0f, safeH),
                Math.Clamp(lum709 + ((b - lum709) * scale709), 0.0f, safeH));
        }

        Godot.Vector3 c2020 = Rec709ToRec2020(new Godot.Vector3(r, g, b));
        c2020 = new Godot.Vector3(MathF.Max(c2020.X, 0.0f), MathF.Max(c2020.Y, 0.0f), MathF.Max(c2020.Z, 0.0f));
        float lum2020 = (0.2627f * c2020.X) + (0.6780f * c2020.Y) + (0.0593f * c2020.Z);
        float min2020 = MathF.Min(c2020.X, MathF.Min(c2020.Y, c2020.Z));
        if (lum2020 > min2020 + 1e-5f)
        {
            float max2020 = MathF.Max((lum2020 / (lum2020 - min2020)) - 1.0f, 0.0f);
            expand = MathF.Min(expand, max2020 * 0.85f);
        }

        float scale2020 = 1.0f + expand;
        var exp2020 = new Godot.Vector3(
            MathF.Max(lum2020 + ((c2020.X - lum2020) * scale2020), 0.0f),
            MathF.Max(lum2020 + ((c2020.Y - lum2020) * scale2020), 0.0f),
            MathF.Max(lum2020 + ((c2020.Z - lum2020) * scale2020), 0.0f));
        Godot.Vector3 outScRgb = Rec2020ToRec709(exp2020);
        return new Godot.Vector3(
            MathF.Min(outScRgb.X, safeH),
            MathF.Min(outScRgb.Y, safeH),
            MathF.Min(outScRgb.Z, safeH));
    }
}
