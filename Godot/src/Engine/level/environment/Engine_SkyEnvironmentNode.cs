using System;
using System.Collections.Generic;
using Godot;
using Refii.Lighting;
using Refii.Models;
using Refii.Host;

namespace Refii.Level;

[Tool]
public partial class Engine_SkyEnvironmentNode : WorldEnvironment
{

    // Shader parameter names as StringNames: a string literal converts to a fresh
    // finalizable StringName on every call.
    private static readonly NodePath Path_Clouds = "Clouds";

    private static readonly NodePath Path_SunDisc = "SunDisc";

    private static readonly NodePath Path_SunGlare = "SunGlare";

    private static readonly NodePath Path_MoonGlare = "MoonGlare";

    private static readonly NodePath Path_Water = Engine_LevelScene.WaterNodeName;

    private static readonly NodePath Path_Celestial = Engine_CelestialElements.NodeName;

    private static readonly NodePath Path_Precipitation = Engine_DynamicPrecipitation.NodeName;

    private static readonly NodePath Path_Weather = "Weather";

    private static readonly NodePath Path_Sun = Engine_LevelLighting.SunNodeName;

    private static readonly StringName Param_cloud_density = "cloud_density";

    private static readonly StringName Param_element_vis = "element_vis";

    private static readonly StringName Param_sun_engine = "sun_engine";

    private static readonly StringName Param_uv_scale_offset = "uv_scale_offset";

    private static readonly StringName Param_moon_phase = "moon_phase";

    private static readonly StringName Param_moon_dir_world = "moon_dir_world";

    private static readonly StringName Global_atmos_sun = "atmos_sun";

    private static readonly StringName Global_dynamic_sun_toward = "dynamic_sun_toward";

    private static readonly StringName Global_dynamic_sun_radiance = "dynamic_sun_radiance";

    private float _dayFraction = 0.5f;

    private float _guestDayFraction = 0.5f;

    private int _guestDay;

    private static float _thunderSfx = 1f;

    [Export(PropertyHint.Range, "0,24,0.05,suffix:h")]
    public float TimeOfDay
    {
        get => _dayFraction * 24f;
        set
        {
            _dayFraction = value / 24f;
            _guestDayFraction = _dayFraction;
            if (IsNodeReady())
            {
                Reevaluate();
            }
        }
    }

    [Export]
    public string LevelGdbPath { get; set; } = string.Empty;

    public SkyTheme? Theme { get; set; }

    public List<byte[]> LightingGdbs { get; } = new();

    public DirectionalLight3D? Sun { get; set; }

    /// <summary>
    /// The region's lighting for the current time of day, or null before the first evaluation.
    ///
    /// Everything in the region that has to be lit reads it from here — the prop streamer asks
    /// for it as each mesh arrives. One node owns the answer, so the editor and the game cannot
    /// end up with two.
    /// </summary>
    public LightingFrame? Lighting { get; private set; }

    /// <summary>The region's painted day sets, sampled at the hero; null when it paints none.</summary>
    public Refii.Lighting.Engine_PaintedDaySets? Painted { get; set; }

    public ToneMapTheme? ToneMap => _toneMapTheme;

    public WeatherTheme? CurrentWeather => _weatherTheme;

    public SkyFrame? Frame => _frame;

    private WeatherTheme? _weatherStepStart;

    private WeatherTheme? _weatherStepEnd;

    private WeatherTheme? _weatherTheme;

    private readonly WeatherTheme _weatherBlended = new();

    /// <summary>
    /// The environment node for the world currently standing, or null before one is loaded.
    ///
    /// Godot allows one environment per World3D and Refii loads one region at a time, so this
    /// mirrors a real singleton rather than inventing one. It exists because the things that
    /// need the lighting are not all INSIDE the region: <c>GameEntities</c> hangs beside the
    /// region under <c>GameWorld</c>, carrying the guest's live characters, and a sibling
    /// cannot reach the region's environment by walking its own parents.
    ///
    /// If a second region is ever mounted at the same time, this becomes the wrong answer for
    /// one of them and the lookup has to become per-World3D.
    /// </summary>
    public static Engine_SkyEnvironmentNode? Current { get; private set; }

    /// <summary>
    /// Evaluate as the region stands up, in the EDITOR as well as in the game.
    ///
    /// The scene is saved with the sun and the environment already correct, but nothing
    /// standing in it carries any lighting: props are packed meshless and their instance
    /// parameters cannot be serialised. So the first evaluation is not a refresh, it is the
    /// only time the region is lit at all.
    ///
    /// It RETRIES, because the editor can lose the race. The theme is read back out of the
    /// banks through <c>Engine_BnkMeshLoader</c>, the addon mounts them asynchronously, and a
    /// level scene reopened at editor start arrives first. One attempt then finds no GDB, gives
    /// up, and the region stays on its defaults for the rest of the session with nothing said —
    /// which is exactly the kind of silent editor-only difference this is meant to remove.
    /// </summary>
    public override void _Ready()
    {
        Current = this;
        Engine_DynamicSkyLighting.Reset();
        Refii.Fx.Engine_FxSystem.BindAmbientToScene();
        Refii.Core.Engine_RefiiConfig.OnConfigChanged += OnConfigChanged;

        try
        {
            System.Collections.Generic.IReadOnlyDictionary<string, string> config =
                Refii.Core.Engine_RefiiConfig.Read(out _);
            ApplyLightingDebugView(config);

            // ONE bake weight for every authored bake — terrain lightmap, vertex colours,
            // instance colours, interior textures — so the bridge, the rocks and the ground
            // they meet scale together instead of drifting into separate lighting worlds.
            float bakeWeight = System.Math.Clamp(
                Refii.Core.Engine_RefiiConfig.Float(config, "baked_light_weight", 0.45f),
                0.05f, 2.0f);
            Refii.Lighting.Engine_LevelBakedLighting.BakeWeight = bakeWeight;
            Refii.Lighting.Engine_LevelBakedLighting.DialProbeLitProps =
                Refii.Core.Engine_RefiiConfig.Bool(config, "prop_probe_bake_weight", false);
            RenderingServer.GlobalShaderParameterSet("fable_bake_weight", bakeWeight);
        }
        catch (System.Exception e)
        {
            GD.PrintErr($"[lighting] lighting cvars unreadable: {e.Message}");
        }

        Engine_PostFxEffect.RegisterGlobals();
        Engine_ScreenSpaceAoEffect.RegisterGlobals();
        if (!Refii.Core.Engine_RendererMode.ClassicActive && Engine_PostFxParams.SunSourcesRequested)
        {
            Engine_PostFxSunSources.Ensure(this);
        }

        Reevaluate();
    }

    private static void OnConfigChanged(string key, string value)
    {
        if (string.Equals(key, "lighting_debug_view", StringComparison.Ordinal))
        {
            ApplyLightingDebugView(Refii.Core.Engine_RefiiConfig.Read(out _));
            return;
        }

        if (IsFogConfigKey(key))
        {
            RefreshFogStateFromConfig();
        }
    }

    internal static bool IsFogConfigKey(string? key) =>
        string.IsNullOrEmpty(key) ||
        string.Equals(key, "volumetric_fog", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(key, "outdoor_fog_scale", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(key, "interior_fog_scale", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(key, "outdoor_volumetric_shaft_scale", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(key, "interior_volumetric_shaft_scale", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(key, "volumetric_fog_quality", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(key, "graphics_preset", StringComparison.OrdinalIgnoreCase);

    private static void RefreshFogStateFromConfig()
    {
        void Apply() => Current?.RefreshFogState();
        if (Refii.Core.Engine_ServerSyncs.OnMainThread)
        {
            Apply();
        }
        else
        {
            Callable.From(Apply).CallDeferred();
        }
    }

    private static void ApplyLightingDebugView(System.Collections.Generic.IReadOnlyDictionary<string, string> config)
    {
        int mode = Math.Clamp(Refii.Core.Engine_RefiiConfig.Int(config, "lighting_debug_view", 0), 0, 11);
        Refii.Models.Engine_ShaderSpecialisation.ApplyDebugViewMode(mode);

        void Publish() => RenderingServer.GlobalShaderParameterSet("fable_light_debug", mode);
        if (Refii.Core.Engine_ServerSyncs.OnMainThread)
        {
            Publish();
        }
        else
        {
            Callable.From(Publish).CallDeferred();
        }
    }

    /// <summary>
    /// Rebinds this node as the active world environment after being remounted from the region park.
    /// </summary>
    public void RebindActiveEnvironment()
    {
        Current = this;
        Engine_DynamicSkyLighting.Reset();
        Refii.Fx.Engine_FxSystem.BindAmbientToScene();
        Refii.Core.Engine_RefiiConfig.OnConfigChanged -= OnConfigChanged;
        Refii.Core.Engine_RefiiConfig.OnConfigChanged += OnConfigChanged;
        ApplyLightingDebugView(Refii.Core.Engine_RefiiConfig.Read(out _));
        Reevaluate();
    }

    public override void _ExitTree()
    {
        Refii.Core.Engine_RefiiConfig.OnConfigChanged -= OnConfigChanged;
        Engine_WeatherShelter.Reset();
        if (Current == this)
        {
            Current = null;
            Engine_DynamicSkyLighting.Reset();
            Engine_DynamicSurfaceWeather.Reset();
            RenderingServer.GlobalShaderParameterSet("dynamic_cloud_projection", Vector4.Zero);
        }

        DetachEditorCompositor();
        ClearNodeCaches();
    }

    private Node? _frameParent;

    private Camera3D? _frameCamera;

    private Node3D? _waterNode;

    private Node3D? _cloudsNode;

    private Node3D? _celestialNode;

    private Engine_DynamicPrecipitation? _precipitationNode;

    private MeshInstance3D? _moonGlareMesh;

    private MeshInstance3D? _sunGlareMesh;

    private struct CloudLayerEntry
    {
        public MeshInstance3D Mesh;
        public ShaderMaterial Material;
        public float UvScaleX;
        public float UvScaleY;
        public int LayerIndex;
        public bool IsClassic;
    }

    private CloudLayerEntry[] _cloudLayerCache = Array.Empty<CloudLayerEntry>();

    private Node3D? _cloudCacheOwner;

    private int _cloudCacheChildCount = -1;

    private void ClearNodeCaches()
    {
        _frameParent = null;
        _frameCamera = null;
        _waterNode = null;
        _cloudsNode = null;
        _celestialNode = null;
        _precipitationNode = null;
        _moonGlareMesh = null;
        _sunGlareMesh = null;
        _lastGuestThemeFrame = uint.MaxValue;
        _hasGuestThemeLayers = false;
        _cloudLayerCache = Array.Empty<CloudLayerEntry>();
        _cloudCacheOwner = null;
        _cloudCacheChildCount = -1;
    }

    private static T? ResolveChildCached<T>(Node? parent, ref T? cached, NodePath path) where T : Node
    {
        if (parent is null)
        {
            return null;
        }

        if (cached is not null && IsInstanceValid(cached) && ReferenceEquals(cached.GetParent(), parent))
        {
            return cached;
        }

        cached = parent.GetNodeOrNull<T>(path);
        return cached;
    }

    private Node3D? ResolveWaterNode() =>
        ResolveChildCached(_frameParent ?? GetParent(), ref _waterNode, Path_Water);

    private Node3D? ResolveCloudsNode() =>
        ResolveChildCached(_frameParent ?? GetParent(), ref _cloudsNode, Path_Clouds);

    private Node3D? ResolveCelestialNode() =>
        ResolveChildCached(_frameParent ?? GetParent(), ref _celestialNode, Path_Celestial);

    /// <summary>
    /// TWO JOBS SHARE THE FRAME, and they have opposite lifetimes.
    ///
    /// The mount RETRY above runs until the theme arrives and then never again. The sky's
    /// ANIMATION — cloud layers drifting on their authored velocities, and the sun and moon
    /// glare occluding against them — runs for as long as the region stands. Processing used to
    /// be switched off the moment the retry was satisfied, so wiring the animation into the same
    /// callback without this split would stop the clouds on the frame the region finished
    /// lighting itself.
    /// </summary>
    public override void _Process(double delta)
    {
    	using var _framePhase = Refii.Core.Engine_FramePhases.Measure("skyenvironmentnode");
        _frameParent = GetParent();
        Camera3D? activeCamera = ResolveCamera();
        Camera3D? primaryCamera = Refii.Core.Engine_Views.Primary(activeCamera);
        _frameCamera = primaryCamera;
        try
        {
            float world = (float)Refii.Core.Engine_DrawAdvance.Seconds(delta);
            if (Refii.Core.Engine_RendererMode.ClassicActive)
            {
                ProcessClassic(world);
                return;
            }

            ProcessModern(delta, world, primaryCamera);
        }
        finally
        {
            _frameCamera = null;
            _frameParent = null;
        }
    }

    /// <summary>
    /// Frozen means the guest is not advancing time, so neither do we.
    /// </summary>
    private float _lastEvaluated = float.NegativeInfinity;

    private readonly HashSet<uint> _paintedUnresolved = new();

    /// <summary>Main-thread time a frame may spend on a queued re-light (Engine_LevelBakedLighting.PumpRefresh).</summary>
    private const double RelightBudgetMs = 1.5;

    /// <summary>Report a re-evaluation that costs more than a frame at 144 Hz.</summary>
    private const double ReevaluateWarnMs = 6.9;

    /// <summary>
    /// How far the day moves between theme extracts: five game minutes.
    /// </summary>
    /// <remarks>
    /// The extract walks the GDB chain for the sky, cloud, water, tone and lighting themes at both
    /// ends of the step. Nothing on screen holds for the step: the sun and the lighting are
    /// interpolated between the two ends every frame (<see cref="TrackBodies"/>), the atmosphere
    /// at the guest's 15 Hz (<see cref="TickAtmosphere"/>). The blend between day-set entries is
    /// linear in time, so the interpolation is exact except where an entry boundary falls inside
    /// a step.
    /// </remarks>
    private const float ReevaluateStep = 5.0f / 1440.0f;

    /// <summary>
    /// Drives the region's time of day from the guest's own world clock.
    /// </summary>
    /// <remarks>
    /// UNTIL THIS EXISTED THE WHOLE ENVIRONMENT WAS FROZEN. `Reevaluate` ran only while
    /// <c>Lighting</c> was null, so the first success was the last: the sun, the sky, the ambient,
    /// the fog and the cloud tint were all pinned to whichever day-set entry happened to be
    /// selected at level load, and the day advanced underneath with no effect whatsoever.
    ///
    /// A HOST-SIDE CLOCK WOULD NOT DO. The value has to be the guest's, because the guest is the
    /// thing that decides what time it is — it fast-forwards for sleep, it stops for cutscenes,
    /// and script sets it outright. Ticking our own would drift within one night's sleep.
    /// </remarks>
    private LightingTheme? _lightingTheme;

    /// <summary>
    /// THE THEMES AT BOTH ENDS OF THE CURRENT STEP; see <see cref="ReevaluateStep"/>.
    /// </summary>
    private SkyTheme? _skyStepStart;

    private SkyTheme? _skyStepEnd;

    private LightingTheme? _lightingStepEnd;

    private WaterTheme? _waterStepStart;

    private WaterTheme? _waterStepEnd;

    private readonly WaterTheme _waterBlended = new();

    private CloudTheme? _cloudStepStart;

    private CloudTheme? _cloudStepEnd;

    private readonly CloudTheme _cloudBlended = new();

    private ToneMapTheme? _toneMapStepStart;

    private ToneMapTheme? _toneMapStepEnd;

    private readonly ToneMapTheme _toneMapBlended = new();

    private float _stepStart = float.NaN;

    /// <summary>
    /// How often the atmosphere follows the clock between steps: the guest's own tick rate
    /// (`sub_8218EAF8` runs every 15 Hz tick). The dome, fog, water, clouds and tone curve used
    /// to hold for the whole five-minute step and then jump.
    /// </summary>
    private const float AtmosphereHz = 15f;

    private float _atmosphereClock;

    private ImageTexture? _domeLut;

    /// <summary>The per-instance bake dial the region was last lit with; NaN until it has been.</summary>
    private float _instanceDial = float.NaN;

    /// <summary>
    /// THE PER-FRAME SKY IS WRITTEN INTO KEPT INSTANCES, three of each in turn, rather than made
    /// anew every frame: the blended theme, the sky frame and the lighting frame
    /// <see cref="TrackBodies"/> publishes. A reader holds what it read for the frame it read
    /// it on, so the one published and the one before stay whole while the third is written.
    /// The readers that keep one longer copy it (the queued re-light) or key on its revision
    /// as well as the reference (the celestial element cache, the post-FX sun sources).
    /// </summary>
    private const int PublishedRing = 3;

    private readonly SkyTheme[] _themeRing = { new(), new(), new() };

    private readonly SkyFrame[] _frameRing = { new(), new(), new() };

    private readonly LightingFrame[] _lightingRing = { new(), new(), new() };

    private int _themeSlot;

    private int _frameSlot;

    private int _lightingSlot;

    /// <summary>The step's lighting blend, read only within the frame it is made on.</summary>
    private readonly LightingTheme _lightingBlend = new();

    private static T NextSlot<T>(T[] ring, ref int slot)
    {
        slot = (slot + 1) % PublishedRing;
        return ring[slot];
    }

    private static float WrapForward(float from, float to)
    {
        float d = to - from;
        if (d < -0.5f)
        {
            d += 1f;
        }

        return d;
    }

    private float StepWeight() =>
        float.IsNaN(_stepStart)
            ? 0f
            : Mathf.Clamp(WrapForward(_stepStart, _dayFraction) / ReevaluateStep, 0f, 1f);

    private WeatherTheme WeatherNow(float w)
    {
        WeatherTheme now = _weatherStepStart is { } start
            ? (_weatherStepEnd is { } end && w > 0f
                ? Engine_ThemeTimeline.BlendWeatherInto(start, end, w, _weatherBlended)
                : start)
            : (_weatherTheme ?? new WeatherTheme());
        return WithGuestWeather(now);
    }

    /// <summary>
    /// Re-lights the region when the one per-instance value that is not the theme's — the
    /// prop bake dial — has changed, and once when the region first stands: packed props
    /// carry no instance parameters until something writes them.
    /// </summary>
    private void RelightIfDialMoved(LightingFrame lighting)
    {
        float dial = Engine_LevelBakedLighting.DialProbeLitProps
            ? Engine_LevelBakedLighting.AuthoredBakeWeight
            : 1f;
        if (dial == _instanceDial || GetParent() is not Node region)
        {
            return;
        }

        _instanceDial = dial;
        Engine_LevelBakedLighting.QueueRefreshInstanceLighting(region.GetParent() ?? region, lighting);
    }

    private SunClockInterpolator _sunClock;

    private bool _hasGuestClock;

    private float _statedDayFraction;

    private bool _guestClockFrozen;

    private bool _optionSlidersPolled;

    private int _lastOptionSlidersSwitchGen = int.MinValue;

    private int _moonPhaseIndex = Refii.Level.Engine_CelestialElements.DefaultMoonPhase;

    internal void RefreshFogState()
    {
        if (Environment is not null && Lighting is not null)
        {
            Engine_LevelLighting.ConfigureEnvironment(Environment, Lighting);
        }
    }

    private bool _reportedSunAgreement;

    private double _msTheme;

    private double _msDome;

    private double _msCelestial;

    private double _msInstances;

    private static double SinceMs(ref ulong mark)
    {
        ulong now = Time.GetTicksUsec();
        double ms = (now - mark) / 1000.0;
        mark = now;
        return ms;
    }

    /// <summary>Frames to keep asking for the theme. Generous — a cold bank mount is slow.</summary>
    private const int MountAttempts = 600;

    private int _attempts;

    public void Initialise(SkyTheme theme, float dayFraction, string levelGdbPath)
    {
        Theme = theme;
        _dayFraction = dayFraction;
        _guestDayFraction = dayFraction;
        LevelGdbPath = levelGdbPath;
    }

    /// <summary>
    /// The moon phase the guest states (0..7, a frame of the eight-frame moon atlas), or the host
    /// default when it has not been read. Updated when the guest frame steps.
    /// </summary>
    private int MoonPhaseNow => _moonPhaseIndex;

    private CloudTheme? _cloudTheme;

    private SkyFrame? _frame;

    private ToneMapTheme? _toneMapTheme;

    private Engine_DynamicSkyDriver? _dynamicSky;

    public Engine_LandscapeGround? InteractionGround { get; set; }

    /// <summary>
    /// Samples the active level's bilinear landscape heightfield at <paramref name="worldPos"/>
    /// (in Godot world coordinates). Returns false when no heightfield covers the point.
    /// </summary>
    public bool TrySampleGroundHeight(Vector3 worldPos, out float groundY)
    {
        groundY = 0f;
        if (InteractionGround is not { GridCount: > 0 } ground || !worldPos.IsFinite())
        {
            return false;
        }

        Node? parentNode = _frameParent ?? GetParent();
        Transform3D worldFromGround = parentNode is Node3D root && GodotObject.IsInstanceValid(root)
            ? root.GlobalTransform
            : Transform3D.Identity;
        Vector3 local = worldFromGround.AffineInverse() * worldPos;
        if (!ground.TryHeight(local.X, local.Z, out float h) || !float.IsFinite(h))
        {
            return false;
        }

        groundY = (worldFromGround * new Vector3(local.X, h, local.Z)).Y;
        return float.IsFinite(groundY);
    }

    private Engine_DynamicSurfaceInteractions? _surfaceInteractions;

    private Engine_DynamicThunder? _dynamicThunder;

    private Engine_DynamicCloudShadows? _dynamicCloudShadowCaster;

    private Engine_DynamicSunOcclusion? _dynamicSunOcclusion;

    private Vector3 _lastMoon = new(float.NaN, 0, 0);

    /// <summary>The sky material `sun_engine` was last written to per frame, and the value; null
    /// to write on the next frame whatever it holds.</summary>
    private ShaderMaterial? _sunEngineMaterial;

    private Vector3 _sunEngine;

    /// <summary>The same for the dynamic sky's `moon_phase`.</summary>
    private ShaderMaterial? _moonPhaseMaterial;

    private float _moonPhase = float.NaN;

    private bool SkyIsDynamic =>
        Environment?.Sky?.SkyMaterial is ShaderMaterial { Shader: { } shader } &&
        shader.ResourcePath == Engine_DynamicSky.ShaderPath;

    private bool _dynamicSkyLightingWasActive;

    private readonly float[] _cloudUvX = new float[4];

    private readonly float[] _cloudUvY = new float[4];

    private readonly Dictionary<int, (byte[] Alpha, int W, int H)> _cloudAlpha = new();

    private Godot.Compositor? _editorCompositor;

    private Camera3D? _editorCamera;

    private void PublishPostFx()
    {
        ToneMapTheme? live = LiveToneMap();
        Engine_PostFxParams.Publish(WithGuestThemes(live ?? _toneMapTheme, live is not null), Theme, _frame, ResolveCamera());
        Engine_PostFxParams.PublishViews(ViewThemes(live ?? _toneMapTheme, live is not null));
    }

    private sealed class GuestThemeBundle
    {
        public int DayStep = -1;
        public ToneMapTheme? ToneMap;
        public SkyTheme? Sky;
        public LightingTheme? Lighting;
        public WaterTheme? Water;
        public CloudTheme? Clouds;
        public WeatherTheme? Weather;
    }

    private readonly System.Collections.Generic.List<Refii.Host.HostBridge.GuestThemeLayer> _guestBlendLayers = new();

    private readonly System.Collections.Generic.List<Refii.Host.HostBridge.GuestThemeLayer> _guestStackLayers = new();

    private bool _hasGuestThemeLayers;

    private bool _guestIsEnvThemes;

    private readonly System.Collections.Generic.Dictionary<uint, GuestThemeBundle?> _guestBundles = new();

    private readonly System.Collections.Generic.Dictionary<uint, Engine_EnvThemeFile?> _guestLayerFiles = new();

    private ToneMapTheme? _guestBlend;

    private ToneMapTheme? _guestScripted;

    private SkyTheme? _guestSkyBlend;

    private SkyTheme? _guestSkyScripted;

    private LightingTheme? _guestLightingBlend;

    private LightingTheme? _guestLightingScripted;

    private WaterTheme? _guestWaterBlend;

    private WaterTheme? _guestWaterScripted;

    private CloudTheme? _guestCloudBlend;

    private CloudTheme? _guestCloudScripted;

    private WeatherTheme? _guestWeatherBlend;

    private WeatherTheme? _guestWeatherScripted;

    /// <summary>
    /// The host's tone map with the themes the guest has PUSHED blended over it at the guest's
    /// own weights — Time Control's `EnvThemeSlowTime2` (Saturation -0.70, Brightness 0.25, its
    /// own Exposure and Contrast), spell charging, the banshee. The stack is the data point: the
    /// guest states each theme by name and the weight it is at this tick (in over 0.5 s, out
    /// over the spell's last 0.5 s for Time Control), and `sub_8218EAF8` composes them exactly
    /// so — the stack as one layer at `clamp(Σw, 0, 1)`, each theme at its share of Σw, each
    /// STATED slot lerped over the base. An empty stack returns the base untouched, so the
    /// picture at rest is unchanged. Fields a theme inherits through `parent` are not blended;
    /// only what the record and its sub-records state is.
    ///
    /// THE SCRIPT BLENDS GO FIRST, as their own layer: `sub_8218EAF8` folds the list
    /// `EnvironmentTheme.BlendToEnvironmentTheme` fills (`mgr+148`) after the day set and painted
    /// layers and before the stack (`mgr+164`), each list one group at `clamp(Σw)`. That list is
    /// the quests' looks — the Cursed Snowglobe's `PastMonochromeNoon` (Saturation -1,
    /// SaturationMasked +1), combat failure, XP, the balverine poison.
    ///
    /// THE CLASSIC BASE TAKES NEITHER. It is the render scene's theme block (scene+16), the copy
    /// of the record `sub_8218EAF8` folds — script list and stack included (read live in the
    /// Cursed Snowglobe: scene slot 44 = -1, the same as the record). Composing either again
    /// applied it twice.
    /// </summary>
    private ToneMapTheme? _liveToneMap;

    /// <summary>
    /// Under the classic renderer with the guest's theme block up: its tone-mapping parameters
    /// as the base, after the guest's own day-set blending: ToneMapParam 0..31 are theme indices
    /// 21..52 (exposure through radial blur) and the six depth-of-field ones 86..91. The pushed
    /// themes still compose over it in <see cref="WithGuestThemes"/>.
    /// </summary>
    private ToneMapTheme? LiveToneMap()
    {
        if (!Refii.Models.Engine_ClassicMaterial.Active || !Refii.Models.Engine_ClassicTheme.Live)
        {
            return null;
        }
        _liveToneMap ??= new ToneMapTheme { HasAny = true };
        for (int field = 0; field < ToneMapTheme.ParamCount; field++)
        {
            _liveToneMap.V[field] = Refii.Models.Engine_ClassicTheme.Param(field < 32 ? 21 + field : 86 + field - 32);
            _liveToneMap.Present[field] = true;
        }
        return _liveToneMap;
    }

    private uint _lastGuestThemeFrame = uint.MaxValue;

    private void RefreshGuestLayers()
    {
        _guestIsEnvThemes = Engine_EnvironmentTheme.CarriesEnvThemes(LightingGdbs);
        uint guestFrame = Refii.Core.Engine_GuestFrame.Frame;
        if (_hasGuestThemeLayers && _lastGuestThemeFrame == guestFrame)
        {
            return;
        }

        _hasGuestThemeLayers = true;
        _lastGuestThemeFrame = guestFrame;
        if (_guestIsEnvThemes)
        {
            _guestBlendLayers.Clear();
            Refii.Host.HostBridge.ThemeStack(_guestStackLayers);
        }
        else
        {
            Refii.Host.HostBridge.ThemeBlends(_guestBlendLayers);
            Refii.Host.HostBridge.ThemeStack(_guestStackLayers);
        }
    }

    private bool GuestOverrideActive =>
        !Engine.IsEditorHint() && Refii.Host.HostBridge.IsInGame;

    private static void NormalizeGuestLayers(
        System.Collections.Generic.List<Refii.Host.HostBridge.GuestThemeLayer> layers,
        bool envThemes, out float totalWeight)
    {
        totalWeight = 0f;
        foreach (Refii.Host.HostBridge.GuestThemeLayer layer in layers)
        {
            if (layer.Weight <= 0f) continue;
            if (envThemes && Engine_EnvThemeFile.IsLevelStackTheme(layer.RecordHash)) continue;
            totalWeight += layer.Weight;
        }
    }

    private SkyTheme WithGuestSky(SkyTheme baseTheme)
    {
        if (!GuestOverrideActive || Refii.Core.Engine_RendererMode.ClassicActive)
        {
            return baseTheme;
        }

        RefreshGuestLayers();
        if (_guestBlendLayers.Count == 0 && _guestStackLayers.Count == 0)
        {
            return baseTheme;
        }

        _guestSkyScripted ??= new SkyTheme();
        _guestSkyBlend ??= new SkyTheme();
        if (_guestIsEnvThemes)
        {
            return FoldGuestSky(baseTheme, _guestStackLayers, envThemes: true, _guestSkyBlend);
        }

        SkyTheme mid = FoldGuestSky(baseTheme, _guestBlendLayers, envThemes: false, _guestSkyScripted);
        return FoldGuestSky(mid, _guestStackLayers, envThemes: false, _guestSkyBlend);
    }

    private LightingTheme WithGuestLighting(LightingTheme baseTheme)
    {
        if (!GuestOverrideActive || Refii.Core.Engine_RendererMode.ClassicActive)
        {
            return baseTheme;
        }

        RefreshGuestLayers();
        if (_guestBlendLayers.Count == 0 && _guestStackLayers.Count == 0)
        {
            return baseTheme;
        }

        _guestLightingScripted ??= new LightingTheme();
        _guestLightingBlend ??= new LightingTheme();
        if (_guestIsEnvThemes)
        {
            return FoldGuestLighting(baseTheme, _guestStackLayers, envThemes: true, _guestLightingBlend);
        }

        LightingTheme mid = FoldGuestLighting(baseTheme, _guestBlendLayers, envThemes: false, _guestLightingScripted);
        return FoldGuestLighting(mid, _guestStackLayers, envThemes: false, _guestLightingBlend);
    }

    private CloudTheme WithGuestClouds(CloudTheme baseTheme)
    {
        if (!GuestOverrideActive || Refii.Core.Engine_RendererMode.ClassicActive)
        {
            return baseTheme;
        }

        RefreshGuestLayers();
        if (_guestBlendLayers.Count == 0 && _guestStackLayers.Count == 0)
        {
            return baseTheme;
        }

        _guestCloudScripted ??= new CloudTheme();
        _guestCloudBlend ??= new CloudTheme();
        if (_guestIsEnvThemes)
        {
            return FoldGuestClouds(baseTheme, _guestStackLayers, envThemes: true, _guestCloudBlend);
        }

        CloudTheme mid = FoldGuestClouds(baseTheme, _guestBlendLayers, envThemes: false, _guestCloudScripted);
        return FoldGuestClouds(mid, _guestStackLayers, envThemes: false, _guestCloudBlend);
    }

    private void DetachEditorCompositor()
    {
        if (_editorCamera is not null &&
            GodotObject.IsInstanceValid(_editorCamera) &&
            _editorCamera.Compositor == _editorCompositor)
        {
            _editorCamera.Compositor = null;
        }

        _editorCamera = null;
        _editorCompositor = null;
    }

    private Camera3D? ResolveCamera()
    {
        if (_frameCamera is { } cached && IsInstanceValid(cached))
        {
            return cached;
        }

        Camera3D? camera = GetViewport()?.GetCamera3D();
#if TOOLS
        if (camera is null && Engine.IsEditorHint())
        {
            camera = EditorInterface.Singleton.GetEditorViewport3D(0).GetCamera3D();
        }
#endif
        return camera;
    }

    private float _moonGlareVis;

    private ShaderMaterial? _sunGlareVisMaterial;

    private float _sunGlareVis;

    private static float WrapUnit(float value)
    {
        value -= Mathf.Floor(value);
        return float.IsFinite(value) ? value : 0f;
    }

    private DirectionalLight3D? ResolveSun()
    {
        if (Sun is not null && IsInstanceValid(Sun))
        {
            return Sun;
        }

        Sun = GetParent()?.GetNodeOrNull<DirectionalLight3D>(Path_Sun);
        return Sun;
    }

}

/// <summary>
/// Monotonic display-rate interpolator for the guest's 15/30 Hz <c>TimeOfDay.Fraction</c> clock.
/// Smooths sub-tick sun and moon movement across high-refresh frames, holds steady immediately when
/// frozen or paused, wraps seamlessly across midnight (<c>0.999 -&gt; 0.001</c>), and snaps cleanly
/// on sleep / fast-travel / scripted time jumps.
/// </summary>
public struct SunClockInterpolator
{
    /// <summary>Jump threshold (~28.8 game minutes) above which time-of-day snaps immediately instead of interpolating.</summary>
    public const float SnapThreshold = 0.02f;

    private bool _initialized;
    private bool _hasFirstTick;
    private float _lastRawFraction;
    private float _smoothedFraction;
    private float _ratePerSecond;
    private float _smoothedVelocity;
    private float _elapsedSinceRaw;

    /// <summary>Advances and returns the smoothed day fraction in <c>[0, 1)</c> for one display frame.</summary>
    public float Step(float rawFraction, bool frozen, float worldDelta)
    {
        if (!float.IsFinite(rawFraction))
        {
            return _smoothedFraction;
        }

        float raw = Wrap01(rawFraction);
        if (!_initialized)
        {
            _initialized = true;
            _hasFirstTick = false;
            _lastRawFraction = raw;
            _smoothedFraction = raw;
            _ratePerSecond = 0.0f;
            _smoothedVelocity = 0.0f;
            _elapsedSinceRaw = 0.0f;
            return raw;
        }

        float rawDelta = ShortestSignedDelta(_lastRawFraction, raw);
        if (MathF.Abs(rawDelta) > SnapThreshold || rawDelta < -1e-6f)
        {
            _hasFirstTick = false;
            _lastRawFraction = raw;
            _smoothedFraction = raw;
            _ratePerSecond = 0.0f;
            _smoothedVelocity = 0.0f;
            _elapsedSinceRaw = 0.0f;
            return raw;
        }

        if (frozen || worldDelta <= 0.0f)
        {
            if (MathF.Abs(rawDelta) > 1e-7f)
            {
                _hasFirstTick = false;
                _lastRawFraction = raw;
                _smoothedFraction = raw;
                _ratePerSecond = 0.0f;
                _elapsedSinceRaw = 0.0f;
            }

            _smoothedVelocity = 0.0f;
            return _smoothedFraction;
        }

        _elapsedSinceRaw += worldDelta;
        if (rawDelta > 1e-7f)
        {
            float dtRaw = _hasFirstTick
                ? MathF.Max(_elapsedSinceRaw, 0.01f)
                : MathF.Max(_elapsedSinceRaw, 1.0f / 15.0f);
            _hasFirstTick = true;
            float instRate = Math.Clamp(rawDelta / dtRaw, 0.0f, 0.25f);
            _ratePerSecond = _ratePerSecond <= 1e-8f
                ? instRate
                : (_ratePerSecond * 0.75f) + (instRate * 0.25f);
            _lastRawFraction = raw;
            _elapsedSinceRaw = 0.0f;
        }
        else if (_elapsedSinceRaw > 0.30f)
        {
            _ratePerSecond *= MathF.Exp(-8.0f * worldDelta);
        }

        float bufferLag = (1.0f / 15.0f) - MathF.Min(worldDelta, 1.0f / 30.0f);
        float predictedOffset = (MathF.Min(_elapsedSinceRaw, 0.12f) - bufferLag) * _ratePerSecond;
        float target = Wrap01(_lastRawFraction + predictedOffset);
        float signedErr = ShortestSignedDelta(_smoothedFraction, target);
        float desiredVelocity = MathF.Max(0.0f, _ratePerSecond + (signedErr * 2.5f));
        float velBlend = 1.0f - MathF.Exp(-16.0f * worldDelta);
        _smoothedVelocity = _smoothedVelocity <= 1e-8f
            ? desiredVelocity
            : _smoothedVelocity + ((desiredVelocity - _smoothedVelocity) * velBlend);
        float maxHeadroom = MathF.Max(0.0f, ShortestSignedDelta(_smoothedFraction, _lastRawFraction) + (_ratePerSecond * 0.05f));
        float advance = MathF.Min(_smoothedVelocity * worldDelta, maxHeadroom);
        _smoothedFraction = Wrap01(_smoothedFraction + advance);
        return _smoothedFraction;
    }

    private static float Wrap01(float v)
    {
        float r = v - MathF.Floor(v);
        return r < 0.0f ? r + 1.0f : (r >= 1.0f ? 0.0f : r);
    }

    private static float ShortestSignedDelta(float from, float to)
    {
        float d = to - from;
        if (d > 0.5f)
        {
            d -= 1.0f;
        }
        else if (d < -0.5f)
        {
            d += 1.0f;
        }

        return d;
    }
}
