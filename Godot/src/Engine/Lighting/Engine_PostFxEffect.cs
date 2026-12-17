using System;
using System.Collections.Generic;
using Godot;
using Godot.Collections;
using Refii.Core;

namespace Refii.Lighting;

/// <summary>Runs the compute post-effects chain only on compatible scene-color images.</summary>
[Tool]
public partial class Engine_PostFxEffect : CompositorEffect
{

    public const string ReduceShaderPath = "res://src/Engine/Lighting/fable_postfx_reduce.glsl";

    public const string HistogramShaderPath = "res://src/Engine/Lighting/fable_postfx_histogram.glsl";

    public const string Downscale4ShaderPath = "res://src/Engine/Lighting/fable_postfx_downscale4.glsl";

    public const string DofDownscaleShaderPath = "res://src/Engine/Lighting/fable_postfx_dof_downscale.glsl";

    public const string RadialShaderPath = "res://src/Engine/Lighting/fable_postfx_radial.glsl";

    public const string BrightcutShaderPath = "res://src/Engine/Lighting/fable_postfx_brightcut.glsl";

    public const string GaussShaderPath = "res://src/Engine/Lighting/fable_postfx_gauss.glsl";

    public const string CompositeShaderPath = "res://src/Engine/Lighting/fable_postfx_composite.glsl";

    public const string VolumetricUpsampleShaderPath = "res://src/Engine/Lighting/fable_postfx_volumetric_upsample.glsl";

    public const string GlobalExposureName = "fable_exposure_tex";

    /// <summary>
    /// Player two's exposure on split screen. Globals are one value per frame for every view, so
    /// each view's chain publishes its own and the readers pick by the second view's layer
    /// (<see cref="Refii.Models.Engine_ClassicViews.SecondViewLayer"/>); a single view never reads it.
    /// </summary>
    public const string GlobalExposureSecondName = "fable_exposure_tex_second";

    public const string GlobalExposureValidName = "fable_exposure_valid";

    public const float DisabledMaterialExposure = 1.0f;

    public const float ElementDepthBias = 0.000001f;

    public const int RequiredSettleFrames = 5;

    public const int HistogramBins = Engine_PostFxModel.Bins + 1;

    public const int HistogramBytes = HistogramBins * sizeof(uint);

    public const int StateBytes = Engine_PostFxState.Bytes;

    public const int ParamsFloats = 64;

    public const int ParamsBytes = ParamsFloats * sizeof(float);

    public const int SmallPushBytes = 16;

    public const int WidePushBytes = 32;

    public const int GaussPushBytes = 48;

    public const int HaloCapacity = 64;

    public const int HaloFloats = 12;

    public const int HaloBufferBytes = HaloCapacity * HaloFloats * sizeof(float);

    public const int ShaftBufferVec4s = 458;

    public const int ShaftBufferFloats = ShaftBufferVec4s * 4;

    public const int ShaftBufferBytes = ShaftBufferFloats * sizeof(float);

    public const int FarBufferVec4s = 10 + (Engine_VolumetricLightShafts.MaxFarLights * 4) + (Engine_VolumetricLightShafts.MaxMistVolumes * 4);

    public const int FarBufferFloats = FarBufferVec4s * 4;

    public const int FarBufferBytes = FarBufferFloats * sizeof(float);

    public const int MidBufferVec4s = ShaftBufferVec4s;

    public const int MidBufferFloats = MidBufferVec4s * 4;

    public const int MidBufferBytes = MidBufferFloats * sizeof(float);

    public const float BloomSigmaScale = 2.2f;

    public const float DofSigmaScale = 2.0f;

    public const float SigmaPerQuarterWidth = 0.003125f;

    public const float SigmaPerQuarterHeight = 0.0055556f;

    private static bool _globalsRegistered;

    private static ImageTexture? _placeholderTexture;

    private static readonly Engine_PostFxEffect?[] _publishers = new Engine_PostFxEffect?[2];

    /// <summary>Built for a split camera (GameSplitView); the window camera's chain claims no slot while split.</summary>
    public bool SplitCamera { get; set; }

    /// <summary>Whether this chain holds its view's slot (the exposure global, its layers' snapshots) now: the debug channel's per-view owner read.</summary>
    public bool HoldsViewSlot => View is >= 0 and < 2 && ReferenceEquals(System.Threading.Volatile.Read(ref _publishers[View]), this);

    // D3D12 / Intel Arc DXIL warning: never bind an uninitialized `new Texture2Drd()` (`TextureRdRid == default`)
    // to a global shader parameter. Shaders sample `fable_exposure_tex` before PostFX runs its first pass;
    // a null RID creates an unbound SRV descriptor on D3D12.
    private static ImageTexture GetOrCreateFallbackExposureTexture()
    {
        if (_placeholderTexture is null || !GodotObject.IsInstanceValid(_placeholderTexture))
        {
            Godot.Image image = Godot.Image.CreateEmpty(1, 1, false, Godot.Image.Format.Rgba8);
            image.Fill(Colors.White);
            _placeholderTexture = Refii.Textures.Engine_TextureUpload.CreateFromImageSafe(image);
        }

        return _placeholderTexture;
    }

    /// <summary>The exposure global this chain's view reads.</summary>
    private string ExposureGlobal => View == 0 ? GlobalExposureName : GlobalExposureSecondName;

    private readonly Engine_RenderBufferTelemetry _renderBuffers = new();

    /// <summary>Player one's world renderer-reported extents; null until its compositor has rendered.</summary>
    internal static Engine_RenderBufferTelemetry.Sample? RenderBuffers => _publishers[0]?._renderBuffers.Latest;

    private sealed class KeyedSet
    {
        private Rid _a;
        private Rid _b;
        private Rid _c;
        private Rid _d;
        private Rid _e;

        public Rid Set { get; private set; }

        public bool Matches(RenderingDevice rd, Rid a, Rid b) => Matches(rd, a, b, default, default, default);

        public bool Matches(RenderingDevice rd, Rid a, Rid b, Rid c) => Matches(rd, a, b, c, default, default);

        public bool Matches(RenderingDevice rd, Rid a, Rid b, Rid c, Rid d, Rid e = default) =>
            Set.IsValid && a == _a && b == _b && c == _c && d == _d && e == _e && rd.UniformSetIsValid(Set);

        public void Replace(RenderingDevice rd, Rid a, Rid b, Rid shader, RDUniform[] uniforms) =>
            Replace(rd, a, b, default, default, default, shader, uniforms);

        public void Replace(RenderingDevice rd, Rid a, Rid b, Rid c, Rid shader, RDUniform[] uniforms) =>
            Replace(rd, a, b, c, default, default, shader, uniforms);

        public void Replace(RenderingDevice rd, Rid a, Rid b, Rid c, Rid d, Rid shader, RDUniform[] uniforms) =>
            Replace(rd, a, b, c, d, default, shader, uniforms);

        public void Replace(RenderingDevice rd, Rid a, Rid b, Rid c, Rid d, Rid e, Rid shader, RDUniform[] uniforms)
        {
            Release(rd);
            Set = rd.UniformSet(uniforms, shader, 0);
            _a = a;
            _b = b;
            _c = c;
            _d = d;
            _e = e;
        }

        public void Release(RenderingDevice rd)
        {
            if (Set.IsValid && rd.UniformSetIsValid(Set))
            {
                rd.FreeRid(Set);
            }

            Set = default;
            _a = default;
            _b = default;
            _c = default;
            _d = default;
            _e = default;
        }
    }

    private readonly int _dumpPeriod;

    private long _frameIndex;

    // Flicker trap (`postfx_flicker_trap`): the last TrapRingDepth composited frames kept
    // at quarter resolution on the GPU, written out as PNGs when the reduce pass sees the
    // scene's mean luminance jump by more than the stated ratio between consecutive frames,
    // or when the debug channel asks.
    private const int TrapRingDepth = 48;

    private static volatile bool _trapDumpRequested;

    private static volatile string _trapLastDump = string.Empty;

    private static volatile bool _trapArmed;

    private readonly float _trapRatio;

    private readonly Rid[] _trapRing = new Rid[TrapRingDepth];

    private readonly long[] _trapRingFrame = new long[TrapRingDepth];

    private readonly Rid[] _trapRingSets = new Rid[TrapRingDepth];

    private Rid _trapRingColour;

    private Rid _trapUnitState;

    private int _trapRingNext;

    private float _trapLastHitFrame;   // the seeded state holds 0, which is never a real frame

    /// <summary>Whether any post-fx instance was constructed with the flicker trap on.</summary>
    public static bool TrapArmed => _trapArmed;

    /// <summary>The directory the trap last wrote its ring to; empty until it has.</summary>
    public static string TrapLastDump => _trapLastDump;

    private RenderingDevice? _rd;

    private Texture2Drd? _exposureTexture;

    private Rid _reduceShader;

    private Rid _reducePipeline;

    private Rid _histogramShader;

    private Rid _histogramPipeline;

    private Rid _downscale4Shader;

    private Rid _downscale4Pipeline;

    private Rid _radialShader;

    private Rid _radialPipeline;

    private Rid _sunlayerShader;

    private Rid _sunlayerPipeline;

    private Rid _addlayerShader;

    private Rid _addlayerPipeline;

    private Rid _highlightShader;

    private Rid _highlightPipeline;

    private Rid _highlightPrepShader;

    private Rid _highlightPrepPipeline;

    private Rid _highlightCompositeShader;

    private Rid _highlightCompositePipeline;

    private Rid _highlightBuffer;

    private Rid _halolayerShader;

    private Rid _halolayerPipeline;

    private Rid _volShaftsShader;

    private Rid _volShaftsPipeline;

    private Rid _volFarShader;

    private Rid _volFarPipeline;

    private Rid _volUpsampleShader;

    private Rid _volUpsamplePipeline;

    private Rid _brightcutShader;

    private Rid _brightcutPipeline;

    private Rid _gaussShader;

    private Rid _dofDownscaleShader;

    private Rid _dofDownscalePipeline;

    private Rid _gaussPipeline;

    private Rid _compositeShader;

    private Rid _compositePipeline;

    private Rid _histogramBuffer;

    private Rid _stateBuffer;

    private Rid _paramsBuffer;

    private Rid _haloBuffer;

    private Rid _haloFallbackArray;

    private Rid _shaftBuffer;

    private Rid _midBuffer;

    private Rid _farBuffer;

    private Rid _farFallbackTex;

    private Rid _farFallbackDepthTex;

    private Rid _shadowFallbackArray;

    private Rid _mistNoiseTex;

    private Rid _linearSampler;

    private Rid _linearRepeatSampler;

    private Rid _nearestSampler;

    private Rid _exposureRd;

    private Engine_PostFxSaturationMask? _satMask;

    /// <summary>This frame composites with the saturation mask: masked entities are up and the theme states a masked pair.</summary>
    private bool _maskWanted;

    private Rid _quarter;

    private Rid _occl;

    private readonly Rid[] _rays = new Rid[2];

    private readonly Rid[] _bloom = new Rid[2];

    private readonly Rid[] _dof = new Rid[2];

    private readonly Rid[] _shaftHalf = new Rid[2];

    private readonly Rid[] _shaftDepthHalf = new Rid[2];

    private readonly Rid[] _midShaftHalf = new Rid[2];

    private readonly Rid[] _midShaftDepthHalf = new Rid[2];

    private readonly Rid[] _farShaftQuarter = new Rid[2];

    private readonly Rid[] _farShaftDepthQuarter = new Rid[2];

    /// <summary>The highlight blur's ping-pong, at the layer's own half resolution: the guest
    /// counts its blur width in texels of that buffer, so blurring at any other size would
    /// change the stated width.</summary>
    private readonly Rid[] _glow = new Rid[2];

    /// <summary>
    /// The size the glow ping-pong was last allocated at: the LAYER's, not the internal half.
    ///
    /// The layer is half the window because that is what the guest allocates (half of the
    /// extent it was told), while the internal size is the window times the player's render
    /// scale. At native the two agree; under FSR or any render scale below 100 they do not,
    /// and the prep pass fetched the layer by pixel into a buffer of the other size — the
    /// silhouette landed scaled and displaced, so the halo stood away from the character.
    /// </summary>
    private Vector2I _glowSize;

    private Rid _glowLayer;

    private Vector2I _fullSize;

    private Vector2I _quarterSize;

    private Vector2I _midSize;

    private Vector2I _halfSize;

    private Rid _reduceSet;

    private Rid _histogramSet;

    private Rid _brightcutSet;

    private readonly Rid[] _radialSets = new Rid[2];

    private Rid _gaussBloomHSet;

    private Rid _gaussBloomVSet;

    private Rid _gaussDofHSet;

    private Rid _gaussDofVSet;

    private readonly KeyedSet _downscale4Set = new();

    private readonly KeyedSet _dofDownscaleSet = new();

    private readonly KeyedSet _compositeSet = new();

    private readonly KeyedSet _sunlayerSet = new();

    private readonly KeyedSet _addlayerSet = new();
    private readonly KeyedSet _shaftAddSet = new();

    private readonly KeyedSet _halolayerSet = new();

    private readonly KeyedSet _glowHSet = new();

    private readonly KeyedSet _glowVSet = new();

    private readonly KeyedSet _highlightPrepSet = new();

    private Rid _highlightPrepDepth;

    private readonly KeyedSet _highlightCompositeSet = new();

    private Rid _highlightCompositeDepth;

    private readonly KeyedSet[] _volShaftsSets = { new(), new() };

    private readonly KeyedSet[] _volMidSets = { new(), new() };

    private readonly KeyedSet[] _volFarSets = { new(), new() };

    private readonly KeyedSet[] _volUpsampleSets = { new(), new(), new(), new(), new(), new(), new(), new() };

    private readonly byte[] _pushSmall = new byte[SmallPushBytes];

    private readonly byte[] _pushWide = new byte[WidePushBytes];

    private readonly byte[] _pushGauss = new byte[GaussPushBytes];

    private readonly byte[] _pushSun = new byte[112];

    private readonly byte[] _pushHalo = new byte[48];

    private readonly byte[] _pushShafts = new byte[64];

    private readonly byte[] _pushFarShafts = new byte[64];

    private readonly byte[] _pushShaftUpsample = new byte[80];

    private VolumetricShaftQuality _shaftQuality = new(2, 0, 10, 6, 4, 0.80f, 0.60f, 0.020f, false);

    private readonly float[] _shaftScratch = new float[ShaftBufferFloats];

    private readonly byte[] _shaftBytes = new byte[ShaftBufferBytes];

    private readonly float[] _midScratch = new float[MidBufferFloats];

    private readonly byte[] _midBytes = new byte[MidBufferBytes];

    private readonly float[] _farScratch = new float[FarBufferFloats];

    private readonly byte[] _farBytes = new byte[FarBufferBytes];

    private readonly Engine_VolumetricLightShafts.ShaftLightInput[] _shaftLightScratch =
        new Engine_VolumetricLightShafts.ShaftLightInput[Engine_VolumetricLightShafts.MaxShaftLights];

    private readonly Engine_VolumetricLightShafts.ShaftLightInput[] _midLightScratch =
        new Engine_VolumetricLightShafts.ShaftLightInput[Engine_VolumetricLightShafts.MaxMidLights];

    private readonly Engine_VolumetricLightShafts.VolumetricCapsule[] _midCapsuleScratch =
        new Engine_VolumetricLightShafts.VolumetricCapsule[Engine_VolumetricLightShafts.MaxCapsules];

    private readonly Engine_VolumetricLightShafts.FarVolumetricLightGpu[] _farLightScratch =
        new Engine_VolumetricLightShafts.FarVolumetricLightGpu[Engine_VolumetricLightShafts.MaxFarLights];

    private readonly Engine_VolumetricLightShafts.MistVolumeSnapshot[] _shaftMistScratch =
        new Engine_VolumetricLightShafts.MistVolumeSnapshot[Engine_VolumetricLightShafts.MaxMistVolumes];

    private readonly Engine_VolumetricLightShafts.MistVolumeSnapshot[] _farMistScratch =
        new Engine_VolumetricLightShafts.MistVolumeSnapshot[Engine_VolumetricLightShafts.MaxMistVolumes];

    private readonly Engine_VolumetricLightShafts.VolumetricCapsule[] _shaftCapsuleScratch =
        new Engine_VolumetricLightShafts.VolumetricCapsule[Engine_VolumetricLightShafts.MaxCapsules];

    private int _shaftPingPong;

    private int _midShaftPingPong;

    private int _farShaftPingPong;

    private bool _shaftHistoryValid;

    private bool _midShaftHistoryValid;

    private bool _farShaftHistoryValid;

    private long _midShaftFrame = -1;

    private float _midMaxRangeCached = Engine_VolumetricLightShafts.DefaultMidRangeMetres;

    private Vector3 _prevMidCamOrigin;

    private Vector3 _prevMidForward;

    private Vector3 _prevMidRight;

    private Vector3 _prevMidUp;

    private float _prevMidPx;

    private float _prevMidPy;

    private long _farShaftFrame = -1;

    private float _farMaxRangeCached = Engine_VolumetricLightShafts.MaxFarVolumetricRangeMetres;

    private Vector3 _prevFarCamOrigin;

    private Vector3 _prevFarForward;

    private Vector3 _prevFarRight;

    private Vector3 _prevFarUp;

    private float _prevFarPx;

    private float _prevFarPy;

    /// <summary>
    /// The frame (Engine.GetFramesDrawn) this effect last marched its shafts, or -1. A view that was not
    /// drawn in between (the window under a split screen, a half under a shared one) has no previous frame:
    /// its history is the picture from before the gap, under the camera it had then.
    /// </summary>
    private long _shaftFrame = -1;
    private Vector3 _prevShaftCamOrigin;

    private Vector3 _prevShaftForward;

    private Vector3 _prevShaftRight;

    private Vector3 _prevShaftUp;

    private float _prevShaftPx;

    private float _prevShaftPy;

    private readonly float[] _bloomWeightsH = new float[Engine_PostFxModel.GaussianTaps];

    private readonly float[] _bloomWeightsV = new float[Engine_PostFxModel.GaussianTaps];

    private readonly float[] _dofWeightsH = new float[Engine_PostFxModel.GaussianTaps];

    private readonly float[] _dofWeightsV = new float[Engine_PostFxModel.GaussianTaps];

    private readonly float[] _paramsScratch = new float[ParamsFloats];

    private readonly byte[] _paramsBytes = new byte[ParamsBytes];

    private readonly byte[] _lastParamsBytes = new byte[ParamsBytes];

    private bool _paramsUploaded;

    private readonly float[] _haloScratch = new float[HaloCapacity * HaloFloats];

    private readonly byte[] _haloBytes = new byte[HaloBufferBytes];

    private readonly System.Collections.Generic.List<Refii.Fx.Engine_PostFxHalos.WorldHalo> _haloSnapshot = new();

    private readonly Engine_PostFxModel.Derived _derived = new();

    private volatile bool _ready;

    private bool _disposed;

    private bool _firstFrame = true;

    /// <summary>
    /// THE TITLE RESETS ITS TONE HISTORY WHILE A LEVEL LOADS. `sub_82181B68`, run every frame
    /// from the scene tick, clears T+0x4190 for as long as the scene is streaming, so the first
    /// frame drawn after the load snaps the smoothed min/avg/max and the CDF to that frame
    /// (`sub_822767E0`: blend 1 with no history). A theme stating EXPOSURE_SPEED 0, as the caves
    /// do, then holds them: the room is levelled to its own first picture, not to the region
    /// the player came from. The world calls this when its load hold releases; each effect
    /// snaps on its next frame.
    /// </summary>
    public static void ResetHistory() => System.Threading.Interlocked.Increment(ref _historyResetGeneration);

    private static int _historyResetGeneration;

    private int _historyResetSeen;

    /// <summary>
    /// ONE SCREEN'S TONE HISTORY ACROSS A CO-OP SPLIT OR MERGE. The title has one tone history for its one
    /// screen; each co-op view's chain keeps its own. A view that starts drawing again continues the picture
    /// of the view it replaces (the halves the window's at a split, the window player one's half at a merge
    /// or when player two leaves), so it takes that chain's state and histogram instead of its own stale
    /// ones or a snap to its first frame: under a theme holding its exposure (EXPOSURE_SPEED 0, the caves)
    /// every view keeps the level the room took at its load, and the brightness does not step.
    /// Main thread; the copy runs on the render thread ahead of the frame and of any release queued after
    /// it (GameSplitView asks before it frees the halves).
    /// </summary>
    public static void Continue(Camera3D? from, Camera3D? to)
    {
        if (Of(from) is not { } source || Of(to) is not { } target || ReferenceEquals(source, target))
        {
            return;
        }

        RenderingServer.CallOnRenderThread(Callable.From(() => target.TakeStateOf(source)));
    }

    private static Engine_PostFxEffect? Of(Camera3D? camera)
    {
        if (camera is null || !GodotObject.IsInstanceValid(camera) ||
            camera.Compositor is not { } compositor || !GodotObject.IsInstanceValid(compositor))
        {
            return null;
        }

        foreach (CompositorEffect effect in compositor.CompositorEffects)
        {
            if (effect is Engine_PostFxEffect postFx)
            {
                return postFx;
            }
        }

        return null;
    }

    /// <summary>Render thread: this chain's state and histogram become <paramref name="source"/>'s.</summary>
    private void TakeStateOf(Engine_PostFxEffect source)
    {
        if (_disposed || !_ready || _rd is null || !ReferenceEquals(_rd, source._rd) || source._firstFrame ||
            !_stateBuffer.IsValid || !source._stateBuffer.IsValid ||
            !_histogramBuffer.IsValid || !source._histogramBuffer.IsValid)
        {
            return;
        }

        _rd.BufferCopy(source._stateBuffer, _stateBuffer, 0u, 0u, (uint)Engine_PostFxState.ToneBytes);
        _rd.BufferCopy(source._histogramBuffer, _histogramBuffer, 0u, 0u, (uint)HistogramBytes);
        _firstFrame = false;
        _histogramValid = source._histogramValid;
        _historyResetSeen = source._historyResetSeen;
    }
    private bool _histogramValid;

    private bool _measuredAny;

    private bool _materialDisabledWritten;

    private double _lastFrameSeconds;

    private float _meterDt;

    private Engine_PostFxModel.ColourRoute _colourRoute = Engine_PostFxModel.ColourRoute.Unusable;

    /// <summary>Owned full-size storage image for MSAA resolve and post-effects copy-back.</summary>
    private Rid _staging;

    public static void RegisterGlobals()
    {
        if (_globalsRegistered)
        {
            return;
        }

        _globalsRegistered = true;
        ImageTexture fallback = GetOrCreateFallbackExposureTexture();
        RenderingServer.GlobalShaderParameterSet(GlobalExposureName, fallback);
        RenderingServer.GlobalShaderParameterSet(GlobalExposureSecondName, fallback);
        RenderingServer.GlobalShaderParameterSet(GlobalExposureValidName, 0.0f);
    }

    public Engine_PostFxEffect()
    {
        EffectCallbackType = EffectCallbackTypeEnum.PostTransparent;
        AccessResolvedDepth = true;

        int period = 0;
        float trap = 0f;
        try
        {
            System.Collections.Generic.IReadOnlyDictionary<string, string> config =
                Refii.Core.Engine_RefiiConfig.Read(out _);
            period = Refii.Core.Engine_RefiiConfig.Int(config, "postfx_dump_period", 0);
            trap = Refii.Core.Engine_RefiiConfig.Float(config, "postfx_flicker_trap", 0f);
        }
        catch (System.Exception e)
        {
            GD.PrintErr($"[postfx] could not read the post-fx diagnostics settings: {e.Message}");
        }

        if (int.TryParse(OS.GetEnvironment("REFII_EXPOSURE_DUMP"), out int envPeriod) && envPeriod > 0)
        {
            period = envPeriod;
        }

        if (float.TryParse(OS.GetEnvironment("REFII_FLICKER_TRAP"),
                System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out float envTrap) && envTrap > 0f)
        {
            trap = envTrap;
        }

        if (period > 0)
        {
            _dumpPeriod = period;
            GD.Print($"[postfx] dumping the histogram and state every {period} frame(s); " +
                "this reads back from the GPU and stalls the device");
        }

        // A ratio of 1 or less can never trip, so it is the same as off.
        _trapRatio = float.IsFinite(trap) && trap > 1f ? trap : 0f;
        if (_trapRatio > 0f)
        {
            _trapArmed = true;
            GD.Print($"[postfx] flicker trap armed at x{_trapRatio:0.##}: the last {TrapRingDepth} " +
                $"frames are kept and written under user://flicker on a hit or on `flicker`");
        }

        RegisterGlobals();
        RenderingServer.CallOnRenderThread(Callable.From(Initialise));
    }

    private bool TryBuild(string path, out Rid shader, out Rid pipeline)
    {
        shader = default;
        pipeline = default;

        var file = GD.Load<RDShaderFile>(path);
        if (file is null)
        {
            GD.PrintErr($"[postfx] could not load {path}");
            return false;
        }

        RDShaderSpirV spirv = file.GetSpirV();
        if (spirv.CompileErrorCompute.Length != 0)
        {
            GD.PrintErr($"[postfx] {path} failed to compile: {spirv.CompileErrorCompute}");
            return false;
        }

        shader = _rd!.Shader(spirv);
        if (!shader.IsValid)
        {
            GD.PrintErr($"[postfx] {path}: shader creation failed; chain disabled");
            return false;
        }

        pipeline = _rd!.ComputePipeline(shader);
        if (!pipeline.IsValid)
        {
            GD.PrintErr($"[postfx] {path}: compute pipeline creation failed; chain disabled");
            return false;
        }

        return true;
    }

    private Rid CreateTexture(
        int width, int height, RenderingDevice.DataFormat format, byte[]? initial = null,
        bool readable = false)
    {
        if (Refii.Core.Engine_RdHealth.IsDeviceLost)
        {
            return default;
        }

        var textureFormat = new RDTextureFormat
        {
            Width = (uint)width,
            Height = (uint)height,
            Format = format,
            TextureType = RenderingDevice.TextureType.Type2D,
            UsageBits = RenderingDevice.TextureUsageBits.SamplingBit |
                RenderingDevice.TextureUsageBits.StorageBit |
                RenderingDevice.TextureUsageBits.CanUpdateBit |
                RenderingDevice.TextureUsageBits.CanCopyToBit |
                (readable ? RenderingDevice.TextureUsageBits.CanCopyFromBit : 0),
        };

        Rid rid = _rd!.Texture(textureFormat, new RDTextureView(), initial);
        if (!Refii.Core.Engine_RdHealth.CheckRdValid(rid, "Engine_PostFxEffect.CreateTexture"))
        {
            return default;
        }
        if (initial is null)
        {
            EndBatch();
            _rd!.TextureClear(rid, new Color(0.0f, 0.0f, 0.0f, 0.0f), 0, 1, 0, 1);
        }

        return rid;
    }

    private long _batchList = -1;

    private bool _batchHasDispatch;

    private bool _raysZeroCleared;

    private bool _occlZeroCleared;

    private bool _bloomZeroCleared;

    /// <summary>
    /// Multi-pass compute command list batching across UAV-to-SRV transitions is enabled on Vulkan
    /// and disabled on Direct3D 12, where RenderingDeviceDriverD3D12 resolves UAV/SRV resource state
    /// transitions at ComputeListBegin/ComputeListEnd boundaries.
    /// </summary>
    public static bool ShouldBatchComputeLists(bool isD3D12Driver) => !isD3D12Driver;

    private void BeginBatch()
    {
        if (_batchList >= 0 || ClassicPost || Refii.Core.Engine_RdHealth.IsDeviceLost ||
            !ShouldBatchComputeLists(Refii.Textures.Engine_TextureUpload.IsD3D12Driver))
        {
            return;
        }

        _batchList = _rd!.ComputeListBegin();
        _batchHasDispatch = false;
    }

    private void EndBatch()
    {
        if (_batchList < 0)
        {
            return;
        }

        _rd!.ComputeListEnd();
        _batchList = -1;
        _batchHasDispatch = false;
    }

    private void ClearRaysIfDirty()
    {
        if (_raysZeroCleared)
        {
            return;
        }

        Clear(_rays[0]);
        _raysZeroCleared = true;
    }

    private void ClearOcclIfDirty()
    {
        if (_occlZeroCleared)
        {
            return;
        }

        Clear(_occl);
        _occlZeroCleared = true;
    }

    private void ClearBloomIfDirty()
    {
        if (_bloomZeroCleared)
        {
            return;
        }

        Clear(_bloom[0]);
        _bloomZeroCleared = true;
    }

    private bool EnsureShaftTargets()
    {
        if (Refii.Core.Engine_RdHealth.IsDeviceLost || _rd is null)
        {
            return false;
        }

        if (_shaftHalf[0].IsValid && _shaftHalf[1].IsValid &&
            _shaftDepthHalf[0].IsValid && _shaftDepthHalf[1].IsValid)
        {
            return true;
        }

        for (int i = 0; i < 2; i++)
        {
            _volShaftsSets[i].Release(_rd);
            FreeTexture(ref _shaftHalf[i]);
            FreeTexture(ref _shaftDepthHalf[i]);
            _shaftHalf[i] = CreateTexture(_halfSize.X, _halfSize.Y, RenderingDevice.DataFormat.R16G16B16A16Sfloat);
            _shaftDepthHalf[i] = CreateTexture(_halfSize.X, _halfSize.Y, RenderingDevice.DataFormat.R16Sfloat);
            if (!Refii.Core.Engine_RdHealth.CheckRdValid(_shaftHalf[i], "Engine_PostFxEffect.EnsureShaftTargets.half") ||
                !Refii.Core.Engine_RdHealth.CheckRdValid(_shaftDepthHalf[i], "Engine_PostFxEffect.EnsureShaftTargets.depth"))
            {
                _shaftHistoryValid = false;
                return false;
            }
        }
        for (int i = 0; i < _volUpsampleSets.Length; i++)
        {
            _volUpsampleSets[i].Release(_rd);
        }

        _shaftHistoryValid = false;
        _farShaftHistoryValid = false;
        return _shaftHalf[0].IsValid && _shaftHalf[1].IsValid &&
            _shaftDepthHalf[0].IsValid && _shaftDepthHalf[1].IsValid;
    }

    private bool EnsureFarShaftTargets()
    {
        if (Refii.Core.Engine_RdHealth.IsDeviceLost || _rd is null)
        {
            return false;
        }

        if (_farShaftQuarter[0].IsValid && _farShaftQuarter[1].IsValid &&
            _farShaftDepthQuarter[0].IsValid && _farShaftDepthQuarter[1].IsValid)
        {
            return true;
        }

        for (int i = 0; i < 2; i++)
        {
            _volFarSets[i].Release(_rd);
            FreeTexture(ref _farShaftQuarter[i]);
            FreeTexture(ref _farShaftDepthQuarter[i]);
            _farShaftQuarter[i] = CreateTexture(_quarterSize.X, _quarterSize.Y, RenderingDevice.DataFormat.R16G16B16A16Sfloat);
            _farShaftDepthQuarter[i] = CreateTexture(_quarterSize.X, _quarterSize.Y, RenderingDevice.DataFormat.R16Sfloat);
            if (!Refii.Core.Engine_RdHealth.CheckRdValid(_farShaftQuarter[i], "Engine_PostFxEffect.EnsureFarShaftTargets.quarter") ||
                !Refii.Core.Engine_RdHealth.CheckRdValid(_farShaftDepthQuarter[i], "Engine_PostFxEffect.EnsureFarShaftTargets.depth"))
            {
                _farShaftHistoryValid = false;
                return false;
            }
        }
        if (_rd.TextureIsValid(_farShaftQuarter[0]))
        {
            _rd.TextureClear(_farShaftQuarter[0], new Color(0.0f, 0.0f, 0.0f, 1.0f), 0, 1, 0, 1);
        }
        if (_rd.TextureIsValid(_farShaftQuarter[1]))
        {
            _rd.TextureClear(_farShaftQuarter[1], new Color(0.0f, 0.0f, 0.0f, 1.0f), 0, 1, 0, 1);
        }
        for (int i = 0; i < _volUpsampleSets.Length; i++)
        {
            _volUpsampleSets[i].Release(_rd);
        }

        _farShaftHistoryValid = false;
        return _farShaftQuarter[0].IsValid && _farShaftQuarter[1].IsValid &&
            _farShaftDepthQuarter[0].IsValid && _farShaftDepthQuarter[1].IsValid;
    }

    private bool EnsureMidShaftTargets()
    {
        if (Refii.Core.Engine_RdHealth.IsDeviceLost || _rd is null)
        {
            return false;
        }

        if (_midShaftHalf[0].IsValid && _midShaftHalf[1].IsValid &&
            _midShaftDepthHalf[0].IsValid && _midShaftDepthHalf[1].IsValid)
        {
            return true;
        }

        for (int i = 0; i < 2; i++)
        {
            _volMidSets[i].Release(_rd);
            FreeTexture(ref _midShaftHalf[i]);
            FreeTexture(ref _midShaftDepthHalf[i]);
            _midShaftHalf[i] = CreateTexture(_midSize.X, _midSize.Y, RenderingDevice.DataFormat.R16G16B16A16Sfloat);
            _midShaftDepthHalf[i] = CreateTexture(_midSize.X, _midSize.Y, RenderingDevice.DataFormat.R16Sfloat);
            if (!Refii.Core.Engine_RdHealth.CheckRdValid(_midShaftHalf[i], "Engine_PostFxEffect.EnsureMidShaftTargets.half") ||
                !Refii.Core.Engine_RdHealth.CheckRdValid(_midShaftDepthHalf[i], "Engine_PostFxEffect.EnsureMidShaftTargets.depth"))
            {
                _midShaftHistoryValid = false;
                return false;
            }
        }
        for (int i = 0; i < _volUpsampleSets.Length; i++)
        {
            _volUpsampleSets[i].Release(_rd);
        }

        _midShaftHistoryValid = false;
        return _midShaftHalf[0].IsValid && _midShaftHalf[1].IsValid &&
            _midShaftDepthHalf[0].IsValid && _midShaftDepthHalf[1].IsValid;
    }

    private Rid GaussSet(Rid src, Rid dst) => _rd!.UniformSet(new RDUniform[]
    {
        Sampler(_linearSampler, src, 0),
        Image(dst, 1),
    }, _gaussShader, 0);

    private bool _immediateFree;

    private void FreeSet(ref Rid set)
    {
        if (set.IsValid)
        {
            if (!_immediateFree)
            {
                Engine_RdRetire.RetireBuffer(set);
                set = default;
                return;
            }
            if (_rd is not null && _rd.UniformSetIsValid(set))
            {
                _rd.FreeRid(set);
            }
        }

        set = default;
    }

    private void FreeTexture(ref Rid rid)
    {
        if (rid.IsValid)
        {
            if (!_immediateFree)
            {
                Engine_RdRetire.Retire(rid);
                rid = default;
                return;
            }
            if (_rd is not null && _rd.TextureIsValid(rid))
            {
                _rd.FreeRid(rid);
            }
        }

        rid = default;
    }

    private void Free(ref Rid rid)
    {
        if (rid.IsValid && _rd is not null)
        {
            _rd.FreeRid(rid);
        }

        rid = default;
    }

    /// <summary>The route and bounded diagnostic for a newly inspected scene-color image.</summary>
    /// <param name="Route">Direct storage, MSAA staging, or neutral-exposure fallback.</param>
    /// <param name="ReportRefusal">This effect has not yet reported an incompatible image.</param>
    internal readonly record struct ColourLayerDecision(Engine_PostFxModel.ColourRoute Route, bool ReportRefusal)
    {
        /// <summary>Whether either direct dispatch or the MSAA staging path is permitted.</summary>
        internal bool Usable => Route != Engine_PostFxModel.ColourRoute.Unusable;
    }

    /// <summary>View 0's route, for the layers only this chain brings to the screen
    /// (<see cref="Engine_PostFxRoute"/>).</summary>
    private void PublishRoute()
    {
        if (View == 0)
        {
            Engine_PostFxRoute.Publish(this, _colourRoute);
        }
    }

    /// <summary>
    /// True only when the sun is IN FRONT of the camera. ProjectSun's failure value is the
    /// screen centre, so an unguarded caller paints a behind-the-camera sun mid-frame.
    /// </summary>
    private static bool TrySunScreenUv(
        Vector3 direction, Basis basis, Projection projection, out Vector2 uv)
    {
        float px = MathF.Abs(projection.X.X);
        float py = MathF.Abs(projection.Y.Y);
        float tanHalfX = px > 1e-8f ? 1.0f / px : 0.0f;
        float tanHalfY = py > 1e-8f ? 1.0f / py : 0.0f;
        return Engine_PostFxParams.ProjectSun(
            direction, -basis.Z, basis.X, basis.Y, tanHalfX, tanHalfY, out uv, out _);
    }

    private void WriteDisabledMaterialExposure()
    {
        if (_materialDisabledWritten)
        {
            return;
        }

        _materialDisabledWritten = true;
        _rd!.TextureUpdate(_exposureRd, 0, BitConverter.GetBytes(DisabledMaterialExposure));
    }

    private float Elapsed()
    {
        double now = Time.GetTicksUsec() / 1_000_000.0;
        float dt = _measuredAny ? (float)(now - _lastFrameSeconds) : 0.0f;
        _lastFrameSeconds = now;
        _measuredAny = true;
        return dt;
    }

    private static void Set(float[] p, int slot, float x, float y, float z, float w)
    {
        int at = slot * 4;
        p[at] = x;
        p[at + 1] = y;
        p[at + 2] = z;
        p[at + 3] = w;
    }

    private void Gauss(Rid set, Vector2I direction, float[] weights)
    {
        Gauss(set, _quarter, _dof[0], direction, weights);
    }

    private void Clear(Rid texture)
    {
        EndBatch();
        _rd!.TextureClear(texture, new Color(0.0f, 0.0f, 0.0f, 0.0f), 0, 1, 0, 1);
    }

    private void Dump(Vector2I size, float dt)
    {
        byte[] histogram = _rd!.BufferGetData(_histogramBuffer, 0, HistogramBytes);
        byte[] stateBytes = _rd.BufferGetData(_stateBuffer, 0, StateBytes);
        if (histogram.Length < HistogramBytes || stateBytes.Length < StateBytes)
        {
            GD.PrintErr($"[postfx] readback short: {histogram.Length}/{HistogramBytes} bytes of " +
                $"histogram, {stateBytes.Length}/{StateBytes} of state");
            return;
        }

        var bins = new uint[HistogramBins];
        System.Buffer.BlockCopy(histogram, 0, bins, 0, HistogramBytes);
        var state = new float[Engine_PostFxState.Floats];
        System.Buffer.BlockCopy(stateBytes, 0, state, 0, StateBytes);
        GD.Print(Engine_PostFxReport.Format(bins, state, size.X, size.Y, dt, _frameIndex));
    }

    private static RDUniform Image(Rid texture, int binding)
    {
        var uniform = new RDUniform
        {
            UniformType = RenderingDevice.UniformType.Image,
            Binding = binding,
        };
        uniform.AddId(texture);
        return uniform;
    }

    private static RDUniform Buffer(Rid buffer, int binding)
    {
        var uniform = new RDUniform
        {
            UniformType = RenderingDevice.UniformType.StorageBuffer,
            Binding = binding,
        };
        uniform.AddId(buffer);
        return uniform;
    }

    private static RDUniform UniformBlock(Rid buffer, int binding)
    {
        var uniform = new RDUniform
        {
            UniformType = RenderingDevice.UniformType.UniformBuffer,
            Binding = binding,
        };
        uniform.AddId(buffer);
        return uniform;
    }

    private static RDUniform Sampler(Rid sampler, Rid texture, int binding)
    {
        var uniform = new RDUniform
        {
            UniformType = RenderingDevice.UniformType.SamplerWithTexture,
            Binding = binding,
        };
        uniform.AddId(sampler);
        uniform.AddId(texture);
        return uniform;
    }

    private byte[] PushSizeFloats(Vector2I size, float a, float b)
    {
        byte[] bytes = _pushSmall;
        BitConverter.TryWriteBytes(bytes.AsSpan(0), size.X);
        BitConverter.TryWriteBytes(bytes.AsSpan(4), size.Y);
        BitConverter.TryWriteBytes(bytes.AsSpan(8), a);
        BitConverter.TryWriteBytes(bytes.AsSpan(12), b);
        return bytes;
    }

    private byte[] PushSizes(Vector2I a, Vector2I b)
    {
        byte[] bytes = _pushSmall;
        BitConverter.TryWriteBytes(bytes.AsSpan(0), a.X);
        BitConverter.TryWriteBytes(bytes.AsSpan(4), a.Y);
        BitConverter.TryWriteBytes(bytes.AsSpan(8), b.X);
        BitConverter.TryWriteBytes(bytes.AsSpan(12), b.Y);
        return bytes;
    }

    /// <summary>The quarter pass's push: the two sizes, then whether the scene is already exposed.</summary>
    private byte[] PushDownscale(Vector2I full, Vector2I quarter, bool sceneExposed)
    {
        byte[] bytes = _pushWide;
        BitConverter.TryWriteBytes(bytes.AsSpan(0), full.X);
        BitConverter.TryWriteBytes(bytes.AsSpan(4), full.Y);
        BitConverter.TryWriteBytes(bytes.AsSpan(8), quarter.X);
        BitConverter.TryWriteBytes(bytes.AsSpan(12), quarter.Y);
        BitConverter.TryWriteBytes(bytes.AsSpan(16), sceneExposed ? 1.0f : 0.0f);
        BitConverter.TryWriteBytes(bytes.AsSpan(20), 0.0f);
        BitConverter.TryWriteBytes(bytes.AsSpan(24), 0.0f);
        BitConverter.TryWriteBytes(bytes.AsSpan(28), 0.0f);
        return bytes;
    }

    private byte[] PushSizeVector(Vector2I size, Vector2 v)
    {
        byte[] bytes = _pushWide;
        BitConverter.TryWriteBytes(bytes.AsSpan(0), size.X);
        BitConverter.TryWriteBytes(bytes.AsSpan(4), size.Y);
        BitConverter.TryWriteBytes(bytes.AsSpan(8), 0.0f);
        BitConverter.TryWriteBytes(bytes.AsSpan(12), 0.0f);
        BitConverter.TryWriteBytes(bytes.AsSpan(16), v.X);
        BitConverter.TryWriteBytes(bytes.AsSpan(20), v.Y);
        BitConverter.TryWriteBytes(bytes.AsSpan(24), 0.0f);
        BitConverter.TryWriteBytes(bytes.AsSpan(28), 0.0f);
        return bytes;
    }

    private byte[] PushSizeDepth(Vector2I size, Projection inverse)
    {
        byte[] bytes = _pushWide;
        BitConverter.TryWriteBytes(bytes.AsSpan(0), size.X);
        BitConverter.TryWriteBytes(bytes.AsSpan(4), size.Y);
        BitConverter.TryWriteBytes(bytes.AsSpan(8), 0.0f);
        BitConverter.TryWriteBytes(bytes.AsSpan(12), 0.0f);
        BitConverter.TryWriteBytes(bytes.AsSpan(16), inverse.Z.Z);
        BitConverter.TryWriteBytes(bytes.AsSpan(20), inverse.W.Z);
        BitConverter.TryWriteBytes(bytes.AsSpan(24), inverse.Z.W);
        BitConverter.TryWriteBytes(bytes.AsSpan(28), inverse.W.W);
        return bytes;
    }

    private byte[] PushGauss(Vector2I size, Vector2I direction, float[] weights)
    {
        byte[] bytes = _pushGauss;
        BitConverter.TryWriteBytes(bytes.AsSpan(0), size.X);
        BitConverter.TryWriteBytes(bytes.AsSpan(4), size.Y);
        BitConverter.TryWriteBytes(bytes.AsSpan(8), direction.X);
        BitConverter.TryWriteBytes(bytes.AsSpan(12), direction.Y);
        for (int i = 0; i < Engine_PostFxModel.GaussianTaps; i++)
        {
            BitConverter.TryWriteBytes(bytes.AsSpan(16 + (i * 4)), weights[i]);
        }

        BitConverter.TryWriteBytes(bytes.AsSpan(44), 0.0f);
        return bytes;
    }

}
