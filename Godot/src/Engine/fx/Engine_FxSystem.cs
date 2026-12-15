using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Godot;

namespace Refii.Fx;

public sealed class FxPlacement
{
    public float[] Pos = new float[3];
    public float Yaw;
    public float Scale = 1f;
    public bool HasRot;
    public float[] Rot = { 1f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f };
    public float[] Socket = new float[3];
    public string EffectName = string.Empty;
    public uint EffectHash;
    public bool Resolved;

    public float MaxVisibilityDistance;
}

/// <summary>
/// The Modern renderer's native particle simulation and geometry builder, used by <see cref="FableFx"/>.
/// </summary>
/// <remarks>
/// SEPARATION OF CONCERNS BETWEEN RENDERER MODES.
/// - Modern mode (<c>Engine_ClassicMaterial.Active == false</c>) uses <see cref="FableFx"/> and
///   <see cref="Engine_FxSystem"/> exclusively across the full 0..200m range: 30 Hz simulation,
///   persistent particle state with GPU sub-step interpolation (<c>fx_billboard.gdshaderinc</c>),
///   unclamped 32-bit float linear HDR vertex colours (<c>CUSTOM1</c>), dynamic FX lights,
///   ribbons/trails, and mod/recipe overlays.
/// - Classic mode (<c>Engine_ClassicMaterial.Active == true</c>) uses
///   <see cref="Refii.Models.Engine_ClassicParticles"/> exclusively to render the guest's 50m
///   <c>CParticleGroupRenderTwin</c> quad streams with translated Xenos microcode shaders.
/// - Both systems remain strictly separated at runtime while sharing pure static math, matrix
///   decomposition, and keyframe-table helpers hosted on this class.
/// </remarks>
public sealed partial class Engine_FxSystem
{

    /// <summary>The classic particle render layer bit (22), excluded by Modern decals.</summary>
    public const uint ClassicParticleLayer = 1u << 21;

    public const int TrailHistory = 48;

    public const float RateToPerSec = 30f;

    public const float MinLife = 0.02f;

    public const float Exposure = 10f / 3f;

    public const float Gravity = -9.8f;

    private const float Fps = 30f;

    private const float Dt = 1f / 30f;

    private const float FrameDt = 1f / 30f;

    private const float TwoPi = 6.28318530717959f;

    private sealed class ParticleState
    {
        public float[] Pos = new float[3];

        /// <summary>
        /// Where the particle was at the start of the last simulation step (or its birth point on
        /// its first step). The billboard shader draws between <see cref="PrevPos"/> and
        /// <see cref="Pos"/> by the effect's sub-step fraction, so particles move at the display's
        /// refresh rate while the simulation keeps the authored 30 frames a second.
        /// </summary>
        public float[] PrevPos = new float[3];
        public bool HasPrev;
        public float[] Vel = new float[3];
        public float Age;
        public float KeyAge;
        public float Life;

        /// <summary>The instance intensity at this particle's birth (guest particle+0x48).</summary>
        public float Intensity = 1f;
        public int Seg = 1;
        public int LoopIter;
        public float Rot;
        public float PrevRot;
        public float Spin;
        public float SpinNext;
        public float Seed;
        public float HueShift;
        public float IntensityScale = 1f;
        public float FlickX = 1f;
        public float PrevFlickX = 1f;
        public float FlickY = 1f;
        public float[] TexFrame = new float[4];
        public float[] Axis = new float[3];

        /// <summary>
        /// A mesh particle's birth orientation (<see cref="FxVisual.MeshAlign"/>, identity when the
        /// visual states none): the emitter's rotation × the align (the guest's particle+0x30), the
        /// axis in the visual's own frame and its initial angle (the guest's +0x40).
        /// <see cref="HasBase"/> says whether this particle was born under a mesh visual.
        /// </summary>
        public bool HasBase;
        public float[]? Base;
        public float[] AxisBody = new float[3];
        public float Rot0;

        /// <summary>The trail's past positions, newest first; made the first time a trail emitter spawns this particle.</summary>
        public float[][]? Hist;
        public int HistCount;

        /// <summary>Second edge point for <c>Mode == 3</c> double-trail ribbons (e.g. weapon tip opposite <see cref="Pos"/>).</summary>
        public readonly float[] EdgeB = new float[3];
        public readonly float[] PrevEdgeB = new float[3];
        public bool HasDoubleEdge;
    }

    private sealed class VisualRuntime
    {
        /// <summary>The batch this visual last drew into, at <see cref="SinkZ"/> (<see cref="SinkFor"/>).</summary>
        public List<(Vector3 Pos, Vector2 Uv, Color Col, Vector2 Off, Vector4 Motion)>? Sink;
        public int SinkZ;

        public string Texture = string.Empty;
        public int Cols = 1;
        public int Rows = 1;
        public float FrameSpeed;
        public bool RandomFrame;
        public string BlendMode = "mix";
        public bool SatMask;
        public float SoftDepth;
        public float[] Colour = { 1f, 1f, 1f };
        public float Alpha = 1f;
        public float SelfIllum = 1f;
        public float HalfX = 0.5f;
        public float HalfY = 0.5f;
        public float GlobalScaleX = 1f;
        public float GlobalScaleY = 1f;
        public float Delay;
        public int DelayFrames;
        public float InvSpan;
        public int TexSlot;

        public bool HasRotation;
        public float RotSpeed;
        public float RotSpread;
        public bool RotInitialRandom;

        public bool HasFlicker;
        public int FlickerFrames;
        public float FlickerBaseX = 1f;
        public float FlickerBaseY = 1f;
        public float FlickerSpreadX;
        public float FlickerSpreadY;
        public bool FlickerShared = true;

        public float TrailWidth = 1f;
        public int TrailLen = 1;

        public bool Aligned;
        public float[] AxisR = { 1f, 0f, 0f };
        public float[] AxisU = { 0f, 1f, 0f };
        public float[] LocalAxisR = { 1f, 0f, 0f };
        public float[] LocalAxisU = { 0f, 1f, 0f };

        public bool IsMesh;
        public uint MeshHash;
        public string MeshPath = string.Empty;

        /// <summary>
        /// The key this visual's instances are bucketed under in the emit map, folded once so the
        /// displacement suffix is not concatenated per particle.
        /// </summary>
        public string? MeshKey;
        public float MeshScale = 1f;
        public bool HasRandScale;
        public int RsFrames;
        public float RsMin = 1f;
        public float RsRange;
        public float OrSpeed;
        public float OrSpread;
        public bool OrRandAngle;
        public float[] OrAxis = { 1f, 0f, 0f };
        public bool OrRandAxis = true;

        /// <summary>A mesh visual's rest orientation as a matrix (<see cref="FxVisual.MeshAlign"/>, identity when it states none); null for a sprite.</summary>
        public float[]? MeshAlign;
    }

    private sealed class ChainNode
    {
        public FxEmitter? Def;
        public float[] Quat = { 0f, 0f, 0f, 1f };
        public float[] Pos = new float[3];
        public float Angle;
        public float T = -1f;
        public float Dir = 1f;
        public float[] LocalRot = { 1f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f };

        public ChainNode Clone()
        {
            var c = new ChainNode { Def = Def, Angle = Angle, T = T, Dir = Dir };
            Array.Copy(Quat, c.Quat, 4);
            Array.Copy(Pos, c.Pos, 3);
            Array.Copy(LocalRot, c.LocalRot, 9);
            return c;
        }
    }

    private sealed class AttractorRuntime
    {
        public FxEmitter? Def;
        public List<ChainNode> Chain = new();
        public float[] WorldPos = new float[3];
        public float[] PlacePos = new float[3];
        public float[] PlaceRot = { 1f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f };
        public float Age;
        public bool Global;
        public int ChainId = -1;
    }

    private sealed class LightRuntime
    {
        public FxEmitter? Def;
        public List<ChainNode> Chain = new();
        public float[] WorldPos = new float[3];
        public float[] PlacePos = new float[3];
        public float[] PlaceRot = { 1f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f };
        public int ChainId = -1;
        public float Age;
        public float Scale = 1f;

        /// <summary>
        /// The flicker walk's state in [-1, 1], the render light's +0x1BC. Zero at birth
        /// (`82b1c074 stfs f0, 0x1BC`), so a light opens at its authored brightness.
        /// </summary>
        public float Phase;

        /// <summary>The light as it stood at the start of the last step, for the draw between steps.</summary>
        public float[] PrevWorldPos = new float[3];
        public float PrevAge;
        public float PrevPhase;
        public bool HasPrev;

        /// <summary>The curve reads behind <see cref="Engine_FxSystem.LightAt"/>, kept while the frame and phase hold.</summary>
        public LightCurves NowCurves;
        public LightCurves PrevCurves;
    }

    /// <summary>One light's curves read at a frame and flicker phase; the same inputs give the same values.</summary>
    private struct LightCurves
    {
        public bool Valid;
        public int Frame;
        public float Phase;
        public Color Colour;
        public float Range, Energy, Cutoff, Ramp, Cone, BaseRange;
    }

    private sealed partial class EmitterRuntime
    {
        public FxEmitter? Def;
        public List<VisualRuntime> Visuals { get; } = new();
        public List<ChainNode> Chain = new();
        public int ChainId = -1;

        public float Accum;
        public float Age;
        public bool FirstFrame = true;
        public float[] PrevPos = new float[3];
        public float[] PosW = new float[3];
        public float[] RotW = { 1f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f };
        public float Scale = 1f;

        public float[] PlacePos = new float[3];
        public float[] PlaceRot = { 1f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f };

        public bool Trail;
        public int Mode = 1;
        public bool Ribbon;
        public bool Frozen;
        public int[] SlotFrames = new int[4];
        public bool[] SlotRandom = new bool[4];
        public List<VisualRuntime> TrailVisuals { get; } = new();
        public float TrailLife = -1f;
        public float LifeFrames = -1f;
        public float LoopStart;
        public float LoopEnd;
        public int LoopCount;
        public bool PositionalInteractable;
        public List<int> Attractors = new();

        public float[] WindDisp = new float[3];
        public float[] VelMul = { 1f, 1f, 1f };
        public float[] Fade = { 0.8f, 1f, 25f, 32f };
        public int ZOrder;

        public bool Beam;
        public bool HasWorldTrailOverride;
        public int BeamIndex = -1;
        public float[][]? BeamSplineOverride;
        public int BeamSplineSerial;
        public bool BeamSplineFresh;
        public List<float[]> BeamBase = new();
        public List<float[]> BeamPts = new();
        public List<float[]> BeamWander = new();
        public float BeamSegLen;

        /// <summary>The spline serial this beam's base was built from.</summary>
        public int BeamSerial = -1;
        public float BeamJerkTimer;

        public List<ParticleState> Particles { get; } = new();
    }

    private sealed class InstanceState
    {
        public FxPlacement Place = new();
        public float[] PlacePos = new float[3];
        public float[] PlaceRot = { 1f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f };
        public float Scale = 1f;
        public float[] Lit = { 1f, 1f, 1f };

        /// <summary>The effect's authored tint (<see cref="FxEffect.Tint"/>), beside the node's.</summary>
        public float[] Tint = { 1f, 1f, 1f };
        public float Time;
        public int Frame;
        public int Step = 1;
        public float AuthoredStep = 1f;

        /// <summary>The size scale also scales launch speed and each chain node's offset
        /// (<see cref="FxBank.ScaleCarriesMotion"/>).</summary>
        public bool ScaleCarriesMotion;
        public float DtSec = 1f / 30f;
        public float SharedRand = -1f;
        public List<EmitterRuntime> Emitters { get; } = new();
        public List<AttractorRuntime> Attractors { get; } = new();
        public List<LightRuntime> Lights { get; } = new();
    }

    private readonly List<InstanceState> _instances = new();

    private readonly List<(Vector3 Pos, Vector2 Uv, Color Col, Vector2 Off, Vector4 Motion)> _scratch = new();

    private uint _rng = 0x1234567u;

    private bool _randomizePhase;

    private bool _colorVariation;

    private float _maxHueDegrees = Refii.Core.Engine_ColorVariation.DefaultFxMaxHueDegrees;

    private float _maxNeutralChroma = Refii.Core.Engine_ColorVariation.DefaultFxMaxNeutralChroma;

    private float _maxIntensityVariation = Refii.Core.Engine_ColorVariation.DefaultFxMaxIntensityVariation;

    private float _instanceHueBias;

    private float _instanceIntensityBias;

    private bool _loop = true;

    private bool _emitting = true;

    private float _intensity = 1f;

    /// <summary>Avalanche-mixes a sequential instance id into an uncorrelated non-zero 32-bit LCG seed.</summary>
    public static uint MixSeed(uint value)
    {
        value += 0x9E3779B9u;
        value ^= value >> 16;
        value *= 0x85EBCA6Bu;
        value ^= value >> 13;
        value *= 0xC2B2AE35u;
        value ^= value >> 16;
        return value != 0u ? value : 0x1234567u;
    }

    /// <summary>
    /// Seeds this simulation's RNG and optionally staggers continuous spawn/step phases and
    /// enables subtle per-particle HDR hue and intensity variation. Unseeded systems remain
    /// deterministic for offline tools and unit tests.
    /// </summary>
    public void Seed(uint seed, bool randomizePhase = true, bool enableColorVariation = true)
    {
        _rng = MixSeed(seed);
        _randomizePhase = randomizePhase;
        _colorVariation = enableColorVariation;
        _instanceHueBias = enableColorVariation ? Srand2() * 0.35f : 0f;
        _instanceIntensityBias = enableColorVariation ? Srand2() * 0.35f : 0f;
        if (randomizePhase)
        {
            _baseAccum = Frand() * FrameDt;
        }
    }

    /// <summary>Configures subtle per-particle hue shift and intensity variation bounds.</summary>
    public void SetColorVariation(
        bool enabled,
        float maxHueDegrees = Refii.Core.Engine_ColorVariation.DefaultFxMaxHueDegrees,
        float maxNeutralChroma = Refii.Core.Engine_ColorVariation.DefaultFxMaxNeutralChroma,
        float maxIntensityVariation = Refii.Core.Engine_ColorVariation.DefaultFxMaxIntensityVariation)
    {
        _colorVariation = enabled;
        _maxHueDegrees = float.IsFinite(maxHueDegrees) ? MathF.Max(0f, maxHueDegrees) : 0f;
        _maxNeutralChroma = float.IsFinite(maxNeutralChroma) ? MathF.Max(0f, maxNeutralChroma) : 0f;
        _maxIntensityVariation = float.IsFinite(maxIntensityVariation) ? MathF.Max(0f, maxIntensityVariation) : 0f;
    }

    /// <summary>
    /// Returns whether a visual batch should receive subtle per-particle hue/intensity variation
    /// (glowing/additive and self-illuminated effects, excluding displacement, darken, sub, and
    /// scene-lit smoke/dust).
    /// </summary>
    public static bool IsColorVariationEligible(string blendMode, float selfIllum) =>
        blendMode is "addone" or "add" || (selfIllum >= 0.85f && blendMode is "mix" or "mixalpha");

    /// <summary>
    /// On, because the guest's particle vertex shaders fade every particle by its camera
    /// distance, unconditionally: 0038 lines 1358–1378 compute
    /// `saturate((d − FadeIn.x)·FadeIn.z) × saturate((FadeOut.x − d)·FadeOut.y)` with
    /// d = |g_CameraPosition − vertex| and fold it into the vertex alpha (0040/0042 the same).
    /// The constants are the emitter's four fade distances (resource +204..+216 → bindings
    /// 320/321), default 0.8, 1, 25, 32 — so a torch flame is gone 32 m from the eye.
    /// </summary>
    private bool _distanceFade = true;

    private Transform3D? _previousGlobal;

    /// <summary>
    /// World gravity in the simulation's own (guest-layout, node-local) space, per unit of
    /// <see cref="Gravity"/>. The guest adds `unk_8349E4D0 × p7` in WORLD space and carries the
    /// sum into storage space through the inverted root matrix (`sub_8322D988`: `sub_8322EEC8`
    /// then `sub_8227CB80`, the rows applied at 0x8322dc5c..0x8322dc74 — identity for a
    /// world-space emitter). Our storage space is the node's, so down is the node's inverse
    /// basis applied to world down.
    /// </summary>
    private readonly float[] _down = { 0f, 0f, 1f };

    private bool _detachedParticles;

    public int ResolvedCount { get; private set; }

    public bool IsEmpty => _instances.Count == 0;

    public bool HasDetachedParticles => _detachedParticles;

    public void SetLoop(bool loop) => _loop = loop;

    public void SetEmitting(bool emitting) => _emitting = emitting;

    /// <summary>
    /// Computes an individual particle's lifespan in authored frames (30 Hz):
    /// infinitely looping systems (<paramref name="loopCount"/> == -1) use the emitter lifetime when
    /// <paramref name="useLife"/> is set, whereas non-looping systems use the visual system's
    /// <paramref name="systemLifeFrames"/> (<c>LastStartFrames</c>) with fallback to the emitter
    /// lifetime only if the system has no positive frame span.
    /// </summary>
    public static float ComputeParticleLife(
        bool useLife, float emitterLifetimeFrames, int loopCount, float systemLifeFrames) =>
        loopCount == -1
            ? (useLife ? emitterLifetimeFrames : -1f)
            : (systemLifeFrames > 0f ? systemLifeFrames : (useLife ? emitterLifetimeFrames : -1f));

    /// <summary>
    /// The instance intensity new particles are born with — the guest's <c>handle+52</c>,
    /// stored per element at +408 by <c>sub_832323E0</c> and read by the spawn routines
    /// (<c>sub_82A03D58</c> at 0x82a04090) into particle+0x48. Particles already born keep
    /// theirs, which is what makes a change travel rather than snap.
    /// </summary>
    public void SetIntensity(float intensity) =>
        _intensity = float.IsFinite(intensity) ? MathF.Max(intensity, 0f) : 1f;

    /// <summary>A multiplier on every particle's colour after lighting — an FX recipe's tint.</summary>
    private readonly float[] _tint = { 1f, 1f, 1f };

    public void SetTint(float r, float g, float b)
    {
        _tint[0] = float.IsFinite(r) ? MathF.Max(r, 0f) : 1f;
        _tint[1] = float.IsFinite(g) ? MathF.Max(g, 0f) : 1f;
        _tint[2] = float.IsFinite(b) ? MathF.Max(b, 0f) : 1f;
    }

    /// <summary>
    /// A multiplier on every particle's alpha at draw time — a title's stated alpha (Fable 3's
    /// SetAlpha, uploaded with each draw), so it reaches particles already born.
    /// </summary>
    private float _liveAlpha = 1f;

    public void SetLiveAlpha(float alpha) =>
        _liveAlpha = float.IsFinite(alpha) ? MathF.Max(alpha, 0f) : 1f;

    /// <summary>
    /// Every live particle of the standard emitters (type 0) dies now; emission goes on. Fable 3's
    /// flush (opcode 22, sub_831BA3D0 ages each live particle to 999999.88).
    /// </summary>
    public void FlushParticles()
    {
        foreach (InstanceState inst in _instances)
        {
            foreach (EmitterRuntime rt in inst.Emitters)
            {
                if (rt.Def is not { TypeId: 0 })
                {
                    continue;
                }

                foreach (ParticleState pt in rt.Particles)
                {
                    ReturnParticle(pt);
                }

                rt.Particles.Clear();
            }
        }
    }

    private float _sizeScale = 1f;

    private float[][]? _splineOverride;

    private bool _doubleSpanHostDriven;

    private readonly float[] _doubleSpanA = new float[3];

    private readonly float[] _doubleSpanB = new float[3];

    private bool _hasGuestDoubleCursor;

    private uint _lastGuestDoubleTail;

    private uint _lastGuestDoubleCount;

    private int _doubleSpanSeq;

    private int _lastSpawnedDoubleSpanSeq = -1;

    private bool _liveWeaponTipDirty;

    private bool _doubleSpanFresh;

    private readonly float[] _singleTrailHead = new float[3];

    private bool _hasGuestSingleCursor;

    private uint _lastGuestSingleTail;

    private uint _lastGuestSingleCount;

    private int _singleHeadSeq;

    private int _lastSpawnedSingleHeadSeq = -1;

    private bool _singleHeadFresh;

    private int _ringCount;

    private bool _ringFresh;

    private bool _ringDirty;

    private float _ringBoundRadius;

    private bool _beamDirty;

    private float _chainBoundRadius;

    private bool _hasChainRoots;

    /// <summary>Returns and clears whether a weapon-locked double trail tip or guest double-trail ring moved since the last emit.</summary>
    public bool ConsumeLiveWeaponTipDirty()
    {
        bool dirty = _liveWeaponTipDirty || _ringDirty;
        _liveWeaponTipDirty = false;
        _ringDirty = false;
        return dirty;
    }

    /// <summary>The live size scale — the guest's element+412: folded into the keyframe global
    /// scales (binding 338) at draw time, and multiplied into the spawn-shape offset and the
    /// per-update acceleration by the simulation itself.</summary>
    public void SetSizeScale(float scale) =>
        _sizeScale = float.IsFinite(scale) && scale > 0f ? scale : 1f;

    public void SetDistanceFade(bool on) => _distanceFade = on;

    public int TotalSpawned { get; private set; }

    private static void QuatToMat(float[] q, float[] m)
    {
        float x = q[0], y = q[1], z = q[2], w = q[3];
        float xx = x * x, yy = y * y, zz = z * z, xy = x * y, xz = x * z, yz = y * z, wx = w * x, wy = w * y, wz = w * z;
        m[0] = 1 - (2 * (yy + zz)); m[1] = 2 * (xy - wz); m[2] = 2 * (xz + wy);
        m[3] = 2 * (xy + wz); m[4] = 1 - (2 * (xx + zz)); m[5] = 2 * (yz - wx);
        m[6] = 2 * (xz - wy); m[7] = 2 * (yz + wx); m[8] = 1 - (2 * (xx + yy));
    }

    [ThreadStatic] private static float[]? _matMulScratch;

    private static void MatMul(float[] a, float[] b, float[] o)
    {
        float[] t = _matMulScratch ??= new float[9];
        for (int r = 0; r < 3; r++)
        {
            for (int c = 0; c < 3; c++)
            {
                t[(r * 3) + c] = (a[(r * 3) + 0] * b[c]) + (a[(r * 3) + 1] * b[3 + c]) + (a[(r * 3) + 2] * b[6 + c]);
            }
        }

        Array.Copy(t, o, 9);
    }

    private static void MatVec(float[] m, float[] v, float[] o)
    {
        float x = v[0], y = v[1], z = v[2];
        o[0] = (m[0] * x) + (m[1] * y) + (m[2] * z);
        o[1] = (m[3] * x) + (m[4] * y) + (m[5] * z);
        o[2] = (m[6] * x) + (m[7] * y) + (m[8] * z);
    }

    private static void AxisAngleMat(float[] axis, float ang, float[] m)
    {
        float c = MathF.Cos(ang), s = MathF.Sin(ang), ic = 1f - c;
        float ax = axis[0], ay = axis[1], az = axis[2];
        m[0] = c + (ax * ax * ic); m[1] = (ax * ay * ic) - (az * s); m[2] = (ax * az * ic) + (ay * s);
        m[3] = (ay * ax * ic) + (az * s); m[4] = c + (ay * ay * ic); m[5] = (ay * az * ic) - (ax * s);
        m[6] = (az * ax * ic) - (ay * s); m[7] = (az * ay * ic) + (ax * s); m[8] = c + (az * az * ic);
    }

    private static float VLen(float[] v) => MathF.Sqrt((v[0] * v[0]) + (v[1] * v[1]) + (v[2] * v[2]));

    private static bool VNorm(float[] v, float eps)
    {
        float l = VLen(v);
        if (l <= eps) return false;
        v[0] /= l; v[1] /= l; v[2] /= l;
        return true;
    }

    [ThreadStatic] private static float[]? _splineLinA;
    [ThreadStatic] private static float[]? _splineLinB;

    private static void SplineEval(float[][] p, bool looped, bool straight, float t, float[] o)
    {
        int n = p.Length;
        if (n <= 0) { o[0] = o[1] = o[2] = 0; return; }
        if (n == 1 || t <= 0f) { Array.Copy(p[0], o, 3); return; }
        if (t >= 1f) { Array.Copy(p[n - 1], o, 3); return; }
        bool loop = looped && n > 2;
        int segs = loop ? n : n - 1;
        float u = segs * t;
        int i = (int)u;
        float s = u - i;
        float[] P0, P1, P2, P3;

        // Two scratch endpoints rather than an array per call: runs per spline particle per frame
        // and needs only the two extrapolated control points at once.
        float[] linA = _splineLinA ??= new float[3];
        float[] linB = _splineLinB ??= new float[3];
        static float[] Lin(float[] into, float[] a, float[] b, float ka, float kb)
        {
            into[0] = (a[0] * ka) + (b[0] * kb);
            into[1] = (a[1] * ka) + (b[1] * kb);
            into[2] = (a[2] * ka) + (b[2] * kb);
            return into;
        }
        if (loop)
        {
            if (i >= n) i = n - 1;
            if (i == 0) { P1 = p[0]; P0 = p[n - 1]; P2 = p[1]; P3 = p[2 % n]; }
            else if (i == n - 1) { P1 = p[n - 1]; P0 = p[n - 2]; P2 = p[0]; P3 = p[1]; }
            else if (i == n - 2) { P1 = p[n - 2]; P0 = p[n - 3]; P2 = p[n - 1]; P3 = p[0]; }
            else { P1 = p[i]; P0 = p[i - 1]; P2 = p[i + 1]; P3 = p[i + 2]; }
        }
        else
        {
            if (i >= n - 1) i = n - 2;
            if (i == 0) { P1 = p[0]; P2 = p[1]; P0 = Lin(linA, p[0], p[1], 2, -1); P3 = n == 2 ? Lin(linB, p[1], p[0], 2, -1) : p[2]; }
            else if (i == n - 2) { P1 = p[i]; P2 = p[i + 1]; P0 = p[i - 1]; P3 = Lin(linB, p[i + 1], p[i], 2, -1); }
            else { P1 = p[i]; P2 = p[i + 1]; P0 = p[i - 1]; P3 = p[i + 2]; }
        }

        if (straight)
        {
            for (int k = 0; k < 3; k++) o[k] = P1[k] + ((P2[k] - P1[k]) * s);
            return;
        }

        for (int k = 0; k < 3; k++)
        {
            float c1 = 0.5f * (P2[k] - P0[k]);
            float c2 = P0[k] - (2.5f * P1[k]) + (2f * P2[k]) - (0.5f * P3[k]);
            float c3 = (-0.5f * P0[k]) + (1.5f * P1[k]) - (1.5f * P2[k]) + (0.5f * P3[k]);
            o[k] = P1[k] + (c1 * s) + (c2 * s * s) + (c3 * s * s * s);
        }
    }

    private float Frand()
    {
        _rng = (_rng * 1664525u) + 1013904223u;
        return ((_rng >> 8) & 0xFFFFFF) / (float)0x1000000;
    }

    private float Srand2() => (Frand() * 2f) - 1f;

    private static Vector3 ToGodot(float[] game) => new(game[0], game[2], game[1]);

    /// <summary>
    /// Fills a spawned instance's `Lit` colour from the scene. The guest's particle vertex
    /// shader lights a particle as `lerp(g_GlobalAmbient + point lights, keyframeColour,
    /// selfIllum)` (blob 0038) — left unbound, `Lit` stays (1,1,1) and every particle with
    /// selfIllum &lt; 1 lerps toward WHITE instead of toward scene light, which reads as smoke,
    /// dust and spell debris all glowing. Bound by <see cref="BindAmbientToScene"/>.
    /// </summary>
    public static Action<float[], float[]>? AmbientProvider;

    public static bool DebugEmit;

    /// <summary>
    /// What this system holds, per effect rather than per process; the global counters beside
    /// DebugEmit cannot separate the live feed from the level effects.
    /// </summary>
    public (int Emitters, int Visuals, int TrailVisuals, int Particles) Census()
    {
        int emitters = 0, visuals = 0, trails = 0, particles = 0;
        foreach (InstanceState inst in _instances)
        {
            foreach (EmitterRuntime rt in inst.Emitters)
            {
                ++emitters;
                visuals += rt.Visuals.Count;
                trails += rt.TrailVisuals.Count;
                particles += rt.Particles.Count;
            }
        }

        return (emitters, visuals, trails, particles);
    }

    /// <summary>Whether any visual is ONE/ONE — the blend the guest routes to its additive
    /// effects surface rather than the scene.</summary>
    public bool HasAdditive
    {
        get
        {
            foreach (InstanceState inst in _instances)
                foreach (EmitterRuntime rt in inst.Emitters)
                {
                    foreach (VisualRuntime v in rt.Visuals) if (v.BlendMode == "addone") return true;
                    foreach (VisualRuntime v in rt.TrailVisuals) if (v.BlendMode == "addone") return true;
                }
            return false;
        }
    }

    public bool HasDisplacement
    {
        get
        {
            foreach (InstanceState inst in _instances)
                foreach (EmitterRuntime rt in inst.Emitters)
                {
                    foreach (VisualRuntime v in rt.Visuals) if (v.BlendMode == "disp") return true;
                    foreach (VisualRuntime v in rt.TrailVisuals) if (v.BlendMode == "disp") return true;
                }
            return false;
        }
    }

    public bool HasMeshParticles
    {
        get
        {
            foreach (InstanceState inst in _instances)
                foreach (EmitterRuntime rt in inst.Emitters)
                    foreach (VisualRuntime v in rt.Visuals)
                        if (v.IsMesh) return true;
            return false;
        }
    }

    public void SetAmbient(float r, float g, float b)
    {
        foreach (InstanceState inst in _instances)
        {
            inst.Lit[0] = r; inst.Lit[1] = g; inst.Lit[2] = b;
        }
    }

    public static string BlendModeFor(int src, int dst, int op)
    {
        if (src < 0 || src > 10) src = 1;
        if (dst < 0 || dst > 10) dst = 1;
        if (op < 0 || op > 4) op = 0;
        if (op == 2) return src == 1 && dst == 5 ? "revsub" : "sub";
        if (op != 0) return "mix";
        if (src == 1 && dst == 5) return "mix";
        if (src == 1 && dst == 1) return "addone";
        if (src == 4 && dst == 1) return "add";
        if (src == 4 && dst == 5) return "mixalpha";
        if (src == 0 && dst == 5) return "darken";
        return "mix";
    }

    private readonly float[] _chainR = new float[9];

    private readonly float[] _chainRa = new float[9];

    private readonly float[] _chainT = new float[3];

    private readonly float[] _chainLp = new float[3];

    private readonly float[] _chainLps = new float[3];

    private readonly float[] _chainW = new float[3];

    private readonly float[] _chainZax = new float[3];

    private readonly float[] _chainYax = new float[3];

    private readonly float[] _chainBase = new float[3];

    private static readonly float[] UnitZ = { 0f, 0f, 1f };

    private static readonly float[] UnitY = { 0f, 1f, 0f };

    /// <summary>
    /// Why a particle produced no quad: which of the emission loop's silent `continue`s took it.
    /// </summary>
    public static long SkipZeroSize;

    public static long SkipZeroAlpha;

    public static long EmittedBillboards;

    /// <summary>Emitters added to the transform chain (fewer than two children).</summary>
    public static long ChainedNoVisuals;

    /// <summary>Chain links that also have something to draw.</summary>
    public static long ChainedButDrawable;

    public static long BuiltButEmpty;

    public static (string BlendMode, bool SatMask, float SoftDepth) ResolveVisualRenderState(FxVisual vis) => (
        vis.Displacement ? "disp" : BlendModeFor(vis.SrcBlend, vis.DstBlend, vis.BlendOp),
        vis.SaturationMask,
        vis.SoftDepthContrast > 0f ? vis.SoftDepthContrast : 0f);

    /// <summary>
    /// True when at least one visual or trail visual in this system has <c>SelfIllum &lt; 0.999f</c>
    /// and therefore mixes in scene lighting (<c>inst.Lit</c>). Fully self-illuminated effects
    /// (<c>SelfIllum &gt;= 1.0f</c>) multiply <c>inst.Lit</c> by zero and can skip <c>SceneLightAt</c>.
    /// </summary>
    public bool NeedsSceneLight { get; private set; }

    private readonly float[] _dirScratch = new float[3];

    private readonly float[] _perpScratch = new float[3];

    /// <summary>
    /// The particle-to-attractor vector, reused: this is the innermost simulation loop and must
    /// not allocate.
    /// </summary>
    private readonly float[] _attractDelta = new float[3];

    /// <summary>
    /// <see cref="FxEmitter.Spin"/>, as the guest's hook applies it after each integrator step
    /// (Fable2/src/vfs/src/hooks/particle_motion.cpp): the particle's position turned about the emitter's
    /// own Z axis through its origin by <paramref name="angle"/>, and its velocity with it.
    /// </summary>
    private void Spin(EmitterRuntime rt, ParticleState pt, float angle)
    {
        float[] axis = _spinAxis;
        axis[0] = rt.RotW[2]; axis[1] = rt.RotW[5]; axis[2] = rt.RotW[8];
        if (!VNorm(axis, 1e-6f)) return;
        float[] m = _spinMat;
        AxisAngleMat(axis, angle, m);
        float[] d = _spinD, o = _spinO;
        d[0] = pt.Pos[0] - rt.PosW[0]; d[1] = pt.Pos[1] - rt.PosW[1]; d[2] = pt.Pos[2] - rt.PosW[2];
        MatVec(m, d, o);
        pt.Pos[0] = rt.PosW[0] + o[0]; pt.Pos[1] = rt.PosW[1] + o[1]; pt.Pos[2] = rt.PosW[2] + o[2];
        if (pt.HasDoubleEdge)
        {
            d[0] = pt.EdgeB[0] - rt.PosW[0]; d[1] = pt.EdgeB[1] - rt.PosW[1]; d[2] = pt.EdgeB[2] - rt.PosW[2];
            MatVec(m, d, o);
            pt.EdgeB[0] = rt.PosW[0] + o[0]; pt.EdgeB[1] = rt.PosW[1] + o[1]; pt.EdgeB[2] = rt.PosW[2] + o[2];
        }
        MatVec(m, pt.Vel, o);
        pt.Vel[0] = o[0]; pt.Vel[1] = o[1]; pt.Vel[2] = o[2];
    }

    private readonly float[] _spinAxis = new float[3];

    private readonly float[] _spinMat = new float[9];

    private readonly float[] _spinD = new float[3];

    private readonly float[] _spinO = new float[3];

    private void RollSize(VisualRuntime v0, ParticleState pt)
    {
        if (v0.IsMesh)
        {
            pt.FlickX = v0.RsMin + (Frand() * v0.RsRange);
            pt.FlickY = pt.FlickX;
            return;
        }

        float r1 = Frand();
        pt.FlickX = v0.FlickerBaseX + (r1 * v0.FlickerSpreadX);
        float r2 = v0.FlickerShared ? r1 : Frand();
        pt.FlickY = v0.FlickerBaseY + (r2 * v0.FlickerSpreadY);
    }

    // Pooled particles. A particle lives for seconds, so a fresh one (object, four vectors, a
    // history array per trail step) would be promoted out of gen0. Dead particles return here
    // and are rented back with their arrays; only the scalar state is reset.
    //
    // One pool per thread, shared by every system on it, rather than one per system: effects
    // come and go as the camera moves (a new system per guest effect), and a system's own pool
    // began empty and died with it, so every particle of every new effect was a new object
    // that lived long enough to be promoted and then had to be collected from an older
    // generation. Systems step on the main thread; the pool is per thread so a tool stepping
    // one elsewhere cannot share it.
    [ThreadStatic]
    private static Stack<ParticleState>? s_particlePool;

    private static Stack<ParticleState> _particlePool => s_particlePool ??= new Stack<ParticleState>();

    private readonly float[] _spawnOff = new float[3];

    private readonly float[] _spawnDir = new float[3];

    private readonly float[] _spawnO = new float[3];

    private readonly float[] _spawnOd = new float[3];

    private readonly float[] _beamDir = new float[3];

    private readonly float[] _beamDelta = new float[3];

    private void ReturnParticle(ParticleState pt)
    {
        if (_particlePool.Count < 4096)
        {
            _particlePool.Push(pt);
        }
    }

    private void ReleaseAllParticles()
    {
        foreach (InstanceState inst in _instances)
        {
            foreach (EmitterRuntime rt in inst.Emitters)
            {
                List<ParticleState> particles = rt.Particles;
                for (int i = 0; i < particles.Count; i++)
                {
                    ReturnParticle(particles[i]);
                }

                particles.Clear();
            }
        }
    }

    private static readonly float[] s_beamLocalAxis = { 0f, 3f, 0f };

    private readonly float[] _beamEndW = new float[3];

    private readonly List<float[]> _beamRestated = new();

    private readonly float[] _tickRot = new float[9];

    private readonly float[] _tickV0L = new float[3];

    private readonly float[] _tickV0W = new float[3];

    private readonly float[] _tickAcc = new float[3];

    /// <summary>Simulation steps taken by the last <see cref="Update"/>, over every instance.</summary>
    public int LastSteps { get; private set; }

    /// <summary>
    /// True when the last <see cref="Update"/> rebased detached world-space particles because the
    /// effect node's global transform moved (e.g. weapon sparkles or character aura following an
    /// animated skeleton bone between simulation steps). <see cref="FableFx.Step"/> must re-emit
    /// geometry on that frame so the GPU vertices match the moved <c>MODEL_MATRIX</c>.
    /// </summary>
    public bool LastRebased { get; private set; }

    private float _baseAccum;

    private long _baseSteps;

    /// <summary>How far between its last two steps a full-rate emitter is drawn, 0 to 1.</summary>
    public float StepAlpha => Math.Clamp(_baseAccum / FrameDt, 0f, 1f);

    /// <summary>The same for a half-rate emitter (Step 2), which steps on even base steps.</summary>
    public float StepAlphaHalf =>
        Math.Clamp(((_baseSteps % 2 == 1 ? FrameDt : 0f) + _baseAccum) / (2f * FrameDt), 0f, 1f);

    /// <summary>
    /// Every live particle's current and previous position in Godot space, for offline tools and
    /// headless unit tests.
    /// </summary>
    public IEnumerable<(Vector3 PrevPos, Vector3 Pos, bool HasPrev)> ParticleMotionStates()
    {
        foreach (InstanceState inst in _instances)
            foreach (EmitterRuntime rt in inst.Emitters)
                foreach (ParticleState pt in rt.Particles)
                    yield return (ToGodot(pt.PrevPos), ToGodot(pt.Pos), pt.HasPrev);
    }

    /// <summary>Every live particle's position in Godot space, for the offline tools.</summary>
    public IEnumerable<Vector3> ParticlePositions()
    {
        foreach (InstanceState inst in _instances)
            foreach (EmitterRuntime rt in inst.Emitters)
                foreach (ParticleState pt in rt.Particles)
                    yield return ToGodot(pt.Pos);
    }

    public int AliveCount()
    {
        int alive = 0;
        foreach (InstanceState inst in _instances) foreach (EmitterRuntime rt in inst.Emitters) alive += rt.Particles.Count;
        return alive;
    }

    public static bool EffectSustains(FxBank bank, uint effectHash, float seconds = 12f)
    {
        var probe = new Engine_FxSystem();
        var placement = new FxPlacement { EffectHash = effectHash };
        probe.Build(bank, new[] { placement });
        if (!placement.Resolved) return false;
        probe.SetLoop(false);
        int steps = (int)(seconds * 30f);
        int clipEnd = -1;
        int lastSpawnStep = 0;
        int previousSpawned = 0;
        bool everAlive = false;
        for (int i = 0; i < steps; i++)
        {
            probe.Update(1f / 30f);
            if (probe.TotalSpawned > previousSpawned) { previousSpawned = probe.TotalSpawned; lastSpawnStep = i; }
            if (probe.AliveCount() > 0) everAlive = true;
            else if (everAlive && clipEnd < 0) { clipEnd = i; break; }
        }

        if (!everAlive) return false;
        if (clipEnd < 0) return true;
        return lastSpawnStep >= (int)(clipEnd * 0.5f);
    }

    public IEnumerable<string> Textures()
    {
        var seen = new HashSet<string>();
        foreach (InstanceState inst in _instances)
        {
            foreach (EmitterRuntime rt in inst.Emitters)
            {
                foreach (VisualRuntime vis in rt.Visuals) if (vis.Texture.Length != 0 && seen.Add(vis.Texture)) yield return vis.Texture;
                foreach (VisualRuntime vis in rt.TrailVisuals) if (vis.Texture.Length != 0 && seen.Add(vis.Texture)) yield return vis.Texture;
            }
        }
    }

    public IEnumerable<string> MeshPaths()
    {
        var seen = new HashSet<string>();
        foreach (InstanceState inst in _instances)
            foreach (EmitterRuntime rt in inst.Emitters)
                foreach (VisualRuntime vis in rt.Visuals)
                    if (vis.IsMesh && vis.MeshPath.Length != 0 && seen.Add(vis.MeshPath)) yield return vis.MeshPath;
    }

    public int LightCount
    {
        get { int total = 0; foreach (InstanceState inst in _instances) total += inst.Lights.Count; return total; }
    }

    /// <summary>
    /// The halo texture the light at <paramref name="index"/> states, or 0 — the same walk as
    /// <see cref="LightAt"/>, so the indices agree with the lights FableFx built.
    /// </summary>
    public uint HaloAt(int index)
    {
        foreach (InstanceState inst in _instances)
        {
            foreach (LightRuntime light in inst.Lights)
            {
                if (index-- != 0) continue;
                return light.Def?.HaloTextureHash ?? 0;
            }
        }

        return 0;
    }

    public sealed class MeshInstanceData
    {
        public uint MeshHash;
        public string MeshPath = string.Empty;
        public bool Displacement;
        /// <summary>
        /// Each mesh particle at its last step, its colour, and its last step's displacement with
        /// the rate class in w — placed between steps every frame (`FableFx.PlaceMeshParticles`).
        /// </summary>
        public List<(Transform3D Transform, Color Colour, Vector4 Motion)> Instances { get; } = new();
        /// <summary>Parallel previous-step transforms for smooth display-rate Slerp and scale interpolation.</summary>
        public List<Transform3D> PrevTransforms { get; } = new();
    }

    private readonly struct DrawKey : IEquatable<DrawKey>
    {
        public readonly string Texture; public readonly string Mode; public readonly bool Sat; public readonly float Soft; public readonly int ZOrder;
        public DrawKey(string t, string m, bool sat, float soft, int z) { Texture = t; Mode = m; Sat = sat; Soft = soft; ZOrder = z; }
        public bool Equals(DrawKey o) => Texture == o.Texture && Mode == o.Mode && Sat == o.Sat && Soft == o.Soft && ZOrder == o.ZOrder;
        public override bool Equals(object? o) => o is DrawKey k && Equals(k);
        public override int GetHashCode() => HashCode.Combine(Texture, Mode, Sat, Soft, ZOrder);
    }

    /// <summary>
    /// Whether effects fade out with distance as authored. The modern model keeps every effect in
    /// view drawn however far it is (user, 2026-10-16: "if you can see it you should be able to
    /// view it"); the authored fade-outs suit the original draw distance. The fade-in near the
    /// camera stays either way.
    /// </summary>
    public static bool FadeOut = true;

    private float DistanceFadeFactor(EmitterRuntime rt, Vector3 p, Vector3 cam)
    {
        if (!_distanceFade || rt.Def is null) return 1f;
        float dist = (cam - p).Length();
        float[] fade = rt.Fade;
        float f2 = fade[2], f3 = fade[3];
        float fi = fade[1] > fade[0] ? Math.Clamp((dist - fade[0]) / (fade[1] - fade[0]), 0f, 1f) : (dist >= fade[1] ? 1f : 0f);
        float fo = !FadeOut ? 1f : f3 > f2 ? Math.Clamp((f3 - dist) / (f3 - f2), 0f, 1f) : (dist <= f3 ? 1f : 0f);
        return fi * fo;
    }

    /// <summary>
    /// Test seam: each non-empty batch of the last <see cref="Assemble"/> (or emit, after its
    /// sort), keyed "texture|mode|sat|soft|z", with its blend mode.
    /// </summary>
    internal IEnumerable<(string Key, string Mode, List<(Vector3 Pos, Vector2 Uv, Color Col, Vector2 Off, Vector4 Motion)> Vertices)> AssembledBatches()
    {
        foreach (KeyValuePair<DrawKey, List<(Vector3 Pos, Vector2 Uv, Color Col, Vector2 Off, Vector4 Motion)>> batch in _batches)
        {
            if (batch.Value.Count == 0) continue;
            DrawKey k = batch.Key;
            yield return ($"{k.Texture}|{k.Mode}|{k.Sat}|{k.Soft.ToString("R", System.Globalization.CultureInfo.InvariantCulture)}|{k.ZOrder}", k.Mode, batch.Value);
        }
    }

    /// <summary>
    /// When true, particles and horizontal axis-aligned ground quads conform to the loaded landscape
    /// heightfield (and stay flat on elevated bridges) via <see cref="Engine_FxGroundConform"/>.
    /// </summary>
    public bool GroundConform { get; set; }

    /// <summary>The material names that could not be resolved — the texture or pass at fault.</summary>
    public static readonly System.Collections.Generic.HashSet<string> MissedNames = new();

    /// <summary>One surface from one batch: the arrays for a single crossing.</summary>
    private sealed class FlushArrays
    {
        public Vector3[] Positions = System.Array.Empty<Vector3>();
        public Vector2[] Uvs = System.Array.Empty<Vector2>();

        /// <summary>
        /// CUSTOM1, four 32-bit floats a vertex: unclamped linear HDR RGBA colour (bypassing Godot's
        /// 8-bit RGBA8 compression on <see cref="Mesh.ArrayType.Color"/>).
        /// </summary>
        public float[] Colours = System.Array.Empty<float>();
        public Vector2[] Offsets = System.Array.Empty<Vector2>();

        /// <summary>CUSTOM0, four floats a vertex: the last step's displacement and the rate class.</summary>
        public float[] Motion = System.Array.Empty<float>();
    }

    /// <summary>
    /// Keyed by length and shared by every system: Godot wants exact-length arrays, so a batch
    /// crossing a bucket boundary finds both sizes already built. `AddSurfaceFromArrays`
    /// marshals these into native memory before returning, so nothing holds a set past its own
    /// Flush; like the sort scratch above, this relies on geometry being emitted on the main
    /// thread only.
    /// </summary>
    private static readonly Dictionary<int, FlushArrays> FlushPool = new();

    /// <summary>
    /// The surfaces persist; only their bytes change. Building a surface goes through a
    /// `Godot.Collections.Array` of packed arrays, and every packed-array Variant registers a
    /// `WeakReference` in GodotSharp's DisposablesTracker, whose GC handle .NET frees inside the
    /// collection pause.
    ///
    /// So a batch that fits the surface already at its slot is written straight into the vertex
    /// and attribute buffers from a span (no Array, no Variant, no handle), and a surface is only
    /// rebuilt when a batch outgrows it. Capacities are 96 vertices times a power of two; the
    /// unused tail is degenerate.
    /// </summary>
    private sealed partial class SurfaceSlots
    {
        public readonly List<int> Capacity = new();
        public readonly List<int> LastWritten = new();

        /// <summary>Whether a surface has gone up whole since it was built, so its tail is zeros on the server too.</summary>
        public readonly List<bool> Uploaded = new();
        public readonly List<Material?> Material = new();
        public int Used;
        public Aabb Bounds;
        public bool HasBounds;

        /// <summary>The largest corner offset emitted this frame: how far a quad reaches from its centre.</summary>
        public float MaxOffset;

        /// <summary>The box last written to the mesh, so an unchanged one is not written again.</summary>
        public Aabb? StatedBox;

        /// <summary>Consecutive frames with trailing unused surfaces retained before trimming.</summary>
        public int ExcessFrames;
    }

    private const int TrimHysteresisFrames = 60;

    private readonly Dictionary<ArrayMesh, SurfaceSlots> _slots = new();

    private SurfaceSlots SlotsOf(ArrayMesh mesh)
    {
        if (!_slots.TryGetValue(mesh, out SurfaceSlots? slots))
        {
            slots = new SurfaceSlots();
            _slots[mesh] = slots;
        }

        return slots;
    }

    /// <summary>
    /// Returns true when an unused retained surface slot must be overwritten with an empty span:
    /// either non-empty geometry was written previously or an unuploaded empty clear is still pending.
    /// </summary>
    internal static bool NeedsSlotClear(int lastWritten, bool uploaded) => lastWritten > 0 || !uploaded;

    /// <summary>
    /// Returns true when <paramref name="mesh"/> currently holds at least one live emitted surface,
    /// ignoring empty slots held alive solely by trim hysteresis.
    /// </summary>
    internal bool HasUsedSurfaces(ArrayMesh? mesh) =>
        mesh is not null && (_slots.TryGetValue(mesh, out SurfaceSlots? slots) ? slots.Used > 0 : mesh.GetSurfaceCount() > 0);

    internal Aabb? StatedLocalBox(ArrayMesh? mesh) =>
        mesh is not null && _slots.TryGetValue(mesh, out SurfaceSlots? slots) ? slots.StatedBox : null;

    private static void TrimSurfaces(ArrayMesh mesh, SurfaceSlots slots, int keep)
    {
        slots.ExcessFrames = 0;
        for (int i = slots.Capacity.Count - 1; i >= keep; i--)
        {
            mesh.SurfaceRemove(i);
        }

        if (slots.Capacity.Count > keep)
        {
            int removeCount = slots.Capacity.Count - keep;
            slots.Capacity.RemoveRange(keep, removeCount);
            slots.LastWritten.RemoveRange(keep, removeCount);
            slots.Uploaded.RemoveRange(keep, removeCount);
            slots.Material.RemoveRange(keep, removeCount);
        }
    }

    /// <summary>The byte layout the in-place write needs, learned from the first surface built.</summary>
    private static class InPlaceLayout
    {
        /// <summary>False once a surface was built with a layout the writer does not know.</summary>
        public static bool Supported = true;

        public static bool Known;
        public static int AttributeStride;
        public static int UvOffset;
        public static int Uv2Offset;
        public static int Custom0Offset;
        public static int Custom1Offset;

        public static void Learn(ArrayMesh mesh, int surface, int capacity)
        {
            if (Known || !Supported)
            {
                return;
            }

            RenderingServer.ArrayFormat format = (RenderingServer.ArrayFormat)mesh.SurfaceGetFormat(surface);
            int vertexStride = (int)RenderingServer.MeshSurfaceGetFormatVertexStride(format, capacity);
            AttributeStride = (int)RenderingServer.MeshSurfaceGetFormatAttributeStride(format, capacity);
            UvOffset = (int)RenderingServer.MeshSurfaceGetFormatOffset(format, capacity, (int)Mesh.ArrayType.TexUV);
            Uv2Offset = (int)RenderingServer.MeshSurfaceGetFormatOffset(format, capacity, (int)Mesh.ArrayType.TexUV2);
            Custom0Offset = (int)RenderingServer.MeshSurfaceGetFormatOffset(format, capacity, (int)Mesh.ArrayType.Custom0);
            Custom1Offset = (int)RenderingServer.MeshSurfaceGetFormatOffset(format, capacity, (int)Mesh.ArrayType.Custom1);

            // Position as three floats, both UVs as two floats, CUSTOM0 (motion) and CUSTOM1
            // (unclamped linear HDR RGBA colour) as four 32-bit floats each.
            Supported = vertexStride == 12 &&
                Uv2Offset - UvOffset == 8 &&
                Custom0Offset - Uv2Offset == 8 &&
                Custom1Offset - Custom0Offset == 16 &&
                AttributeStride == Custom1Offset + 16;
            Known = true;
            GD.Print($"[fx] in-place surface writes {(Supported ? "ON" : "OFF")}: vertex stride {vertexStride}, " +
                $"attribute stride {AttributeStride}, uv +{UvOffset}, uv2 +{Uv2Offset}, custom0 +{Custom0Offset}, custom1(hdr-col) +{Custom1Offset}");
        }
    }

    [ThreadStatic]
    private static byte[]? s_writeVertexScratch;

    [ThreadStatic]
    private static byte[]? s_writeAttributeScratch;

    /// <summary>
    /// Made at the first flush rather than with the class: a static Godot object in an initializer
    /// would reach the engine on the first touch of any static here, and the tests assemble
    /// geometry with no engine running.
    /// </summary>
    private static Godot.Collections.Array? _surfaceArrays;

    /// <summary>
    /// CUSTOM0 and CUSTOM1 as four 32-bit floats each: CUSTOM0 holds sub-step motion, CUSTOM1
    /// holds unclamped linear HDR RGBA vertex colour.
    /// </summary>
    private static readonly Mesh.ArrayFormat SurfaceCustomFormat =
        (Mesh.ArrayFormat)(
            ((long)Mesh.ArrayCustomFormat.RgbaFloat << (int)Mesh.ArrayFormat.FormatCustom0Shift) |
            ((long)Mesh.ArrayCustomFormat.RgbaFloat << (int)Mesh.ArrayFormat.FormatCustom1Shift));

    /// <summary>Vertices per flush bucket: 16 quads.</summary>
    private const int FlushBucket = 96;

    private static Godot.Collections.Array MakeSurfaceArrays()
    {
        var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        return arrays;
    }

    private readonly Dictionary<DrawKey, List<(Vector3 Pos, Vector2 Uv, Color Col, Vector2 Off, Vector4 Motion)>> _batches = new();

    private readonly List<Vector3> _pts = new();

    private readonly List<float> _ages = new();

    /// <summary>Each ribbon control point's last-step motion and rate class, beside <see cref="_pts"/>.</summary>
    private readonly List<Vector4> _motions = new();

    private readonly List<DrawKey> _keys = new();

    private static readonly Comparison<DrawKey> ByZOrder = (l, r) => l.ZOrder.CompareTo(r.ZOrder);

    private static readonly Comparison<(float D, int Q)> FarthestFirst = (l, r) => r.D.CompareTo(l.D);

    /// <summary>Sort scratch, shared: geometry is emitted on the main thread only.</summary>
    private static readonly List<(float D, int Q)> _order = new();

    private static readonly List<(Vector3 Pos, Vector2 Uv, Color Col, Vector2 Off, Vector4 Motion)> _sorted = new();

    /// <summary>Retains the original particle distance ordering and per-vertex list copy.</summary>
    private static void SortQuadsBackToFront(List<(Vector3 Pos, Vector2 Uv, Color Col, Vector2 Off, Vector4 Motion)> verts, Vector3 eye)
    {
        int quads = verts.Count / 6;
        if (quads < 2) return;
        List<(float D, int Q)> order = _order;
        order.Clear();
        for (int q = 0; q < quads; q++)
        {
            Vector3 c = 0.5f * (verts[q * 6].Pos + verts[(q * 6) + 1].Pos);
            order.Add(((c - eye).LengthSquared(), q));
        }

        order.Sort(FarthestFirst);
        List<(Vector3 Pos, Vector2 Uv, Color Col, Vector2 Off, Vector4 Motion)> sorted = _sorted;
        sorted.Clear();
        foreach ((_, int q) in order) for (int k = 0; k < 6; k++) sorted.Add(verts[(q * 6) + k]);
        verts.Clear();
        verts.AddRange(sorted);
    }

    /// <summary>
    /// Converts a guest mesh-particle rotation matrix (<paramref name="drawn"/>, row-major 3x3) into a
    /// <see cref="FableFx"/> local-space <see cref="Basis"/> whose Column 2 is negated so
    /// <c>det(FxGuestIdentity * basis) &gt; 0</c> matches <c>EntityMesh</c> handedness without inside-out faces.
    /// </summary>
    public static Basis BuildMeshParticleBasis(ReadOnlySpan<float> drawn, float scale) =>
        new Basis(
            new Vector3(drawn[0], drawn[6], drawn[3]),
            new Vector3(drawn[2], drawn[8], drawn[5]),
            new Vector3(-drawn[1], -drawn[7], -drawn[4])).Scaled(new Vector3(scale, scale, scale));

    /// <summary>
    /// Fallback mesh-particle <see cref="Basis"/> when spinning about a single axis without a birth matrix,
    /// preserving <c>det(FxGuestIdentity * basis) &gt; 0</c> via <c>(s, s, -s)</c>.
    /// </summary>
    public static Basis BuildMeshParticleAxisBasis(Vector3 guestAxis, float rot, float scale)
    {
        Vector3 axis = guestAxis.LengthSquared() < 1e-6f ? Vector3.Up : guestAxis.Normalized();
        return new Basis(axis, rot).Scaled(new Vector3(scale, scale, -scale));
    }

    private readonly float[] _emitCol = new float[3];

    private readonly float[] _meshSpin = new float[9];

    private readonly float[] _meshInitial = new float[9];

    private readonly float[] _meshDrawn = new float[9];

    private System.Func<VisualRuntime, int, List<(Vector3, Vector2, Color, Vector2, Vector4)>>? _sink;

    /// <summary>The batch a visual's quads go in, created on first sight and pooled thereafter.</summary>
    private List<(Vector3, Vector2, Color, Vector2, Vector4)> SinkFor(VisualRuntime v, int z)
    {
        // Asked per particle and the key hashes two strings, so the visual keeps its answer: a
        // batch list stays with the system once made, and a visual's key fields do not change.
        if (v.Sink is { } kept && v.SinkZ == z)
        {
            return kept;
        }

        var key = new DrawKey(v.Texture, v.BlendMode, v.SatMask, v.SoftDepth, z);
        if (!_batches.TryGetValue(key, out List<(Vector3 Pos, Vector2 Uv, Color Col, Vector2 Off, Vector4 Motion)>? list))
        {
            list = new List<(Vector3 Pos, Vector2 Uv, Color Col, Vector2 Off, Vector4 Motion)>();
            _batches[key] = list;
        }

        v.Sink = list;
        v.SinkZ = z;
        return list;
    }

    private float[] _ribAttrW = System.Array.Empty<float>();

    private float[] _ribAttrA = System.Array.Empty<float>();

    private Vector3[] _ribAttrC = System.Array.Empty<Vector3>();

    private int[] _ribAttrTex = System.Array.Empty<int>();

    private Vector3[] _ribC = System.Array.Empty<Vector3>();

    private float[] _ribA = System.Array.Empty<float>();

    private int[] _ribTex = System.Array.Empty<int>();

    private Vector4[] _ribM = System.Array.Empty<Vector4>();

    private readonly List<Vector3> _ptsB = new();

    private readonly List<Vector4> _motionsB = new();

    private Vector3[] _ribEdgeA = System.Array.Empty<Vector3>();

    private Vector3[] _ribEdgeB = System.Array.Empty<Vector3>();

    private Vector4[] _ribMA = System.Array.Empty<Vector4>();

    private Vector4[] _ribMB = System.Array.Empty<Vector4>();

    private static float[] RentF(ref float[] slot, int n)
    {
        if (slot.Length < n) slot = new float[n];
        return slot;
    }

    private static int[] RentI(ref int[] slot, int n)
    {
        if (slot.Length < n) slot = new int[n];
        return slot;
    }

    private static Vector3[] RentV(ref Vector3[] slot, int n)
    {
        if (slot.Length < n) slot = new Vector3[n];
        return slot;
    }

    private static float GuestKeyTimeToAge(List<VisualRuntime> vis, float keyTime)
    {
        int nvis = vis.Count;
        if (nvis <= 1 || !float.IsFinite(keyTime))
        {
            return 0f;
        }

        float k = Math.Clamp(keyTime, 0f, nvis - 1);
        int k0 = Math.Min((int)k, nvis - 1);
        int k1 = Math.Min(k0 + 1, nvis - 1);
        float f = k - k0;
        return vis[k0].DelayFrames + ((vis[k1].DelayFrames - vis[k0].DelayFrames) * f);
    }

    private static Vector3 SlerpHalfSpan(Vector3 half0, float len0, Vector3 half1, float len1, float alpha)
    {
        Vector3 dir0 = half0 / len0;
        Vector3 dir1 = half1 / len1;
        float dot = Math.Clamp(dir0.Dot(dir1), -1f, 1f);
        float angle = MathF.Acos(dot);
        Vector3 dir;
        if (angle <= 1e-4f)
        {
            dir = dir0;
        }
        else
        {
            Vector3 axis = dir0.Cross(dir1);
            float axisLenSq = axis.LengthSquared();
            if (axisLenSq > 1e-8f)
            {
                Vector3 axisUnit = axis / MathF.Sqrt(axisLenSq);
                float rot = angle * alpha;
                dir = (dir0 * MathF.Cos(rot)) + (axisUnit.Cross(dir0) * MathF.Sin(rot));
            }
            else
            {
                // Exact 180-degree opposite spin: rotate smoothly around an arbitrary axis orthogonal to dir0.
                Vector3 ortho = MathF.Abs(dir0.Y) < 0.9f ? Vector3.Up : Vector3.Right;
                Vector3 axisUnit = dir0.Cross(ortho).Normalized();
                float rot = MathF.PI * alpha;
                dir = (dir0 * MathF.Cos(rot)) + (axisUnit.Cross(dir0) * MathF.Sin(rot));
            }
        }

        float halfLen = len0 + ((len1 - len0) * alpha);
        return dir * halfLen;
    }

    private static float LitBoostCompensation(string blendMode)
    {
        float boost = MathF.Max(Refii.Lighting.Engine_PostFxParams.EmissionBoost, 1f);
        if (boost <= 1.0001f)
        {
            return 1f;
        }

        if (blendMode == "add")
        {
            return 1f / boost;
        }

        if (blendMode == "addone")
        {
            return Engine_FxAdditiveLayer.Present ? 1f / (boost * boost) : 1f / boost;
        }

        return 1f;
    }

    private static void EvalCatmullRom(
        List<Vector3> pts, Vector3 pre, Vector3 post, int span, float sfrac, out Vector3 pos, out Vector3 tan)
    {
        int n = pts.Count;
        Vector3 Ctrl(int i) => i < 0 ? pre : i >= n ? post : pts[i];
        Vector3 p0 = Ctrl(span - 1), p1 = Ctrl(span), p2 = Ctrl(span + 1), p3 = Ctrl(span + 2);
        Vector3 c1 = 0.5f * (p2 - p0);
        Vector3 c2 = p0 - (2.5f * p1) + (2f * p2) - (0.5f * p3);
        Vector3 c3 = (-0.5f * p0) + (1.5f * p1) - (1.5f * p2) + (0.5f * p3);
        float s2 = sfrac * sfrac;
        pos = p1 + (c1 * sfrac) + (c2 * s2) + (c3 * s2 * sfrac);
        tan = c1 + (2f * c2 * sfrac) + (3f * c3 * s2);
    }

    /// <summary>Whether the guest has faded this effect's emitters out by distance.</summary>
    public static bool ShouldCullByFade(float lightFade) => lightFade <= 0.001f;

    /// <summary>Whether this effect is completely faded out by distance (`lightFade <= 0.001f`).</summary>
    public static bool ShouldRunLightsOnly(float lightFade) => ShouldCullByFade(lightFade);

    /// <summary>Whether `_addMesh` may be populated on this step (`hasAddMesh && additiveLayerPresent`).</summary>
    public static bool ShouldUseAdditiveMesh(bool hasAddMesh, bool additiveLayerPresent) =>
        hasAddMesh && additiveLayerPresent;

    /// <summary>
    /// Effective visibility for detached additive/displacement layers and FX lights: both the
    /// FX node's scene-tree visibility and its culling/freeze state must allow rendering.
    /// </summary>
    public static bool ComputeEffectiveLayerVisible(bool visibleInTree, bool renderHidden) =>
        visibleInTree && !renderHidden;

    public const string FreezeDistanceKey = "fx_freeze_distance";

    /// <summary>Near freeze distance used under Classic or when Modern lighting is inactive.</summary>
    public const float ClassicFreezeDistance = 50f;

    /// <summary>
    /// Extended in-frustum simulation reach default ceiling (adjustable via <see cref="FreezeDistanceKey"/>).
    /// </summary>
    public const float ModernFreezeDistance = 200f;

    private static float? _configuredFreezeDistance;

    private static bool _freezeDistanceHooked;

    internal static void ResetFreezeDistanceCacheForTests() => _configuredFreezeDistance = null;

    private static void MergeFxLocalBox(ref Aabb? merged, in Transform3D worldTransform, Aabb? localBox)
    {
        if (localBox is not { } box || box.Size.LengthSquared() <= 1e-6f)
        {
            return;
        }

        Aabb world = worldTransform * box;
        if (!world.Position.IsFinite() || !world.Size.IsFinite() || world.Size.LengthSquared() >= 1e6f)
        {
            return;
        }

        merged = merged.HasValue ? merged.Value.Merge(world) : world;
    }

    /// <summary>
    /// Builds <c>vs_g_FadeOutDistanceInfo</c> (<c>R+384</c> slots <c>f2, f3, f4</c>). When
    /// <paramref name="disableDistanceFade"/> is true (Modern renderer + Modern lighting, matching
    /// <c>Engine_FxSystem.FadeOut == false</c>), disables the Xbox 360 pre-50 m alpha ramp while
    /// preserving the emitter's intensity multiplier <paramref name="f4"/> in <c>.z</c>.
    /// </summary>
    public static Vector4 BuildGuestFadeOutInfo(float f2, float f3, float f4, bool disableDistanceFade) =>
        disableDistanceFade
            ? new Vector4(1e6f, 1f, f4, 0f)
            : new Vector4(f3, f3 > f2 ? 1f / (f3 - f2) : 1f, f4, 0f);

    /// <summary>
    /// Proper right-handed (<c>det = +1</c>) Godot entity-mesh basis corresponding to an unrotated
    /// guest world placement (<c>rows = I</c>). Safe for <see cref="Refii.Core.Engine_TickTimeline"/>
    /// quaternion slerp without losing handedness.
    /// </summary>
    public static Basis EntityGuestIdentity =>
        new(new Vector3(-1f, 0f, 0f), Vector3.Up, new Vector3(0f, 0f, -1f));

    /// <summary>
    /// Simulation (<c>FableFx</c>) basis corresponding to an unrotated guest world placement
    /// (<c>det = -1</c>, axis swap <c>(x, z, y)</c>).
    /// </summary>
    public static Basis FxGuestIdentity =>
        new(new Vector3(-1f, 0f, 0f), Vector3.Up, new Vector3(0f, 0f, 1f));

    /// <summary>
    /// Converts between <c>GameEntities</c> mesh space (<c>det = +1</c>) and <c>FableFx</c>
    /// simulation space (<c>det = -1</c>) by negating basis column 2 (self-inverse involution,
    /// matching <c>Engine_LevelFx.SimFromMesh = diag(1, 1, -1)</c>).
    /// </summary>
    public static Transform3D EntityMeshToFxTransform(Transform3D entityWorld) =>
        new(new Basis(entityWorld.Basis.Column0, entityWorld.Basis.Column1, -entityWorld.Basis.Column2), entityWorld.Origin);

    /// <summary>Converts a <c>FableFx</c> simulation transform (<c>det = -1</c>) into proper <c>SO(3)</c> entity-mesh space (<c>det = +1</c>).</summary>
    public static Transform3D FxToEntityMeshTransform(Transform3D fxWorld) =>
        EntityMeshToFxTransform(fxWorld);

    /// <summary>
    /// True when a 16-float row-major guest matrix (<c>R+320</c>) is bit-exact 4x4 identity at the
    /// world origin — the signature of a world-space emitter whose particle positions are already
    /// baked in guest world coordinates.
    /// </summary>
    public static bool IsExactGuestIdentity4x4(ReadOnlySpan<float> m) =>
        m.Length >= 16 &&
        m[0] == 1f && m[1] == 0f && m[2] == 0f && m[3] == 0f &&
        m[4] == 0f && m[5] == 1f && m[6] == 0f && m[7] == 0f &&
        m[8] == 0f && m[9] == 0f && m[10] == 1f && m[11] == 0f &&
        m[12] == 0f && m[13] == 0f && m[14] == 0f && m[15] == 1f;

    private static Vector3 SwapGuestGodot(Vector3 v) => Refii.Core.Engine_GuestCoords.GuestToGodot(v);

    /// <summary>
    /// Recomposes an orthonormal right-handed entity-mesh <see cref="Transform3D"/> and guest per-row
    /// scale back into the 3 transposed <c>vs_g_MatWorld</c> column vectors (<c>sub_82270CD0</c>).
    /// </summary>
    public static void ComposeGuestMatWorldColumns(
        Transform3D entityWorld,
        Vector3 guestScale,
        Span<Vector4> outColumns)
    {
        if (outColumns.Length < 3)
        {
            return;
        }

        Vector3 r0 = SwapGuestGodot(entityWorld.Basis.Column0) * guestScale.X;
        Vector3 r1 = SwapGuestGodot(-entityWorld.Basis.Column2) * guestScale.Y;
        Vector3 r2 = SwapGuestGodot(entityWorld.Basis.Column1) * guestScale.Z;
        Vector3 pos = SwapGuestGodot(entityWorld.Origin);

        outColumns[0] = new Vector4(r0.X, r1.X, r2.X, pos.X);
        outColumns[1] = new Vector4(r0.Y, r1.Y, r2.Y, pos.Y);
        outColumns[2] = new Vector4(r0.Z, r1.Z, r2.Z, pos.Z);
    }

}

public sealed class VisualBatchMaterial
{
    public required Material Material { get; init; }
}
