using System;
using System.Collections.Generic;
using Godot;

namespace Refii.Lighting;

/// <summary>
/// Which placed lights carry a live shadow map: the nearest few whose pools are on screen,
/// faded in and out rather than switched, so a lamp's occlusion never pops.
/// </summary>
/// <remarks>
/// Godot serves positional shadows from one fixed atlas and re-renders every map every frame, so
/// each shadowed fixture renders cubemap passes for dynamic casters inside its reach. A player
/// inspects a handful of pools at once, so the maps go to the fixtures whose pools are nearest
/// the eye and inside the view.
///
/// The set is STICKY and the change is a FADE: a fixture already casting keeps its map while it
/// still ranks within the budget plus <see cref="Slack"/>, and a map arriving or leaving ramps
/// ShadowOpacity over <see cref="FadeSeconds"/>. The fade reads linearly only because
/// <c>fable_attenuation</c> takes the shadow from the light table's distance rather than from an
/// attenuation the shadow is already multiplied into.
///
/// PANNING NEVER CHURNS THE NEAR SET. A fixture within <see cref="NearEligibleMetres"/> of the
/// eye, or whose pool reaches the eye, is in view whatever the frustum says; one that leaves the
/// frustum is held for <see cref="LightHoldMs"/> (its map for <see cref="ShadowHoldMs"/>) before
/// it fades; and a map is ranked from the PLAYER, not the eye, so a camera orbit around the hero
/// does not re-rank the lamps around them.
///
/// With <c>placed_light_shadows</c> off only fixtures whose data states CastShadows compete —
/// the 83 shipped spots — so the authored behaviour survives under the remaster switch. What
/// a map draws is the light's own mask: <see cref="Engine_LevelLights.CasterMaskOf"/>.
///
/// EACH VIEW HAS THE WHOLE BUDGET. On split screen every view (<see cref="Refii.Core.Engine_Views"/>)
/// ranks visibility and maps from its own eye with its own limits, and the union is applied: a
/// lamp in either player's view is in view, and neither player's share shrinks for the other's.
///
/// ONE PASS A FRAME, WHATEVER THE REGION COUNT. Every streamed region that spawned a light mounts
/// one of these, and the registry it walks is the whole level's, so the state is static and the
/// first node to run a frame does the frame's work. Nothing here allocates per pass: the
/// per-fixture facts a pass needs (reach, fade end, base energy, zone, metadata) are read once
/// into <see cref="Fixture"/> and re-read only when the light set or its stated values change.
/// </remarks>
public partial class Engine_LightShadowBudget : Node
{

	public const string NodeName = "LightShadowBudget";

	/// <summary>Shadowed placed lights at once (legacy compatibility; range-based culling is active).</summary>
	public static int Budget = 0;

	/// <summary>
	/// Placed lights kept VISIBLE at once, the nearest that can reach; 0 keeps every one within
	/// <c>placed_light_range</c>. <c>placed_light_limit</c>.
	/// </summary>
	/// <remarks>
	/// Every visible light is shaded on every pixel of every object it reaches, and a town at
	/// night has dozens in range. Measured at the Bowerstone Market save spot on the S25+ at dusk:
	/// the nearest 24 took 7% off the GPU's frame work, 16 took 12% and 6 17%, but 16 already
	/// left lit shop windows across the square dark. Hidden lights fade out and back in, as on
	/// leaving their range.
	/// </remarks>
	public static int LightBudget = ConfiguredLightBudget();

	private static int ConfiguredLightBudget() => Math.Max(0, Refii.Core.Engine_RefiiConfig.Int(
		Refii.Core.Engine_RefiiConfig.Read(out _), "placed_light_limit", 0));

	/// <summary>Max static world shadow lights at once (legacy compatibility).</summary>
	public static int MaxStaticWorldShadowLights = 0;

	/// <summary>Default maximum number of nearby dynamic cubemap shadow lights when unset.</summary>
	public const int DefaultShadowLimit = 2;

	/// <summary>Max dynamic entity shadow lights at once; <c>placed_shadow_limit</c>.</summary>
	public static int MaxDynamicEntityShadowLights = ConfiguredShadowLimit();

	/// <summary>Parses and clamps <c>placed_shadow_limit</c> from a config dictionary (0 disables placed cube shadow maps).</summary>
	public static int ParseShadowLimit(IReadOnlyDictionary<string, string> values) =>
		Math.Clamp(Refii.Core.Engine_RefiiConfig.Int(values, "placed_shadow_limit", DefaultShadowLimit), 0, 16);

	private static int ConfiguredShadowLimit() =>
		ParseShadowLimit(Refii.Core.Engine_RefiiConfig.Read(out _));

	/// <summary>Metres from the eye to a light beyond which its shadow is culled; <c>placed_shadow_range</c>.</summary>
	public static float MaxShadowDistance = Engine_LevelLights.PlacedShadowRange();

	/// <summary>Metres from the eye to a light beyond which it is not kept visible; <c>placed_light_range</c>.</summary>
	public static float MaxLightDistance = Engine_LevelLights.PlacedLightRange();

	/// <summary>Max metres from eye for visible baked static lights; <c>baked_light_range</c>.</summary>
	public static float MaxBakedLightDistance = Engine_LevelLights.BakedLightRange();

	/// <summary>Max metres from eye for sampling <c>fable_static_shadow_atlas</c> on baked lights; <c>baked_shadow_range</c>.</summary>
	public static float MaxBakedShadowDistance = Engine_LevelLights.BakedShadowRange();

	/// <summary>Max Tier-2 quarter-res distant static volumetric shafts; <c>volumetric_far_shaft_limit</c>.</summary>
	public static int VolumetricFarShaftLimit = ConfiguredVolumetricFarShaftLimit();

	/// <summary>Parses and clamps <c>volumetric_far_shaft_limit</c> from a config dictionary (0..64).</summary>
	public static int ParseVolumetricFarShaftLimit(IReadOnlyDictionary<string, string> values) =>
		Math.Clamp(Refii.Core.Engine_RefiiConfig.Int(values, "volumetric_far_shaft_limit", 24), 0, Engine_VolumetricLightShafts.MaxFarLights);

	private static int ConfiguredVolumetricFarShaftLimit() =>
		ParseVolumetricFarShaftLimit(Refii.Core.Engine_RefiiConfig.Read(out _));

	/// <summary>Reloads lighting and shadow distance parameters from current config.</summary>
	public static void ReloadConfig()
	{
		MaxShadowDistance = Engine_LevelLights.PlacedShadowRange();
		MaxLightDistance = Engine_LevelLights.PlacedLightRange();
		MaxBakedLightDistance = Engine_LevelLights.BakedLightRange();
		MaxBakedShadowDistance = Engine_LevelLights.BakedShadowRange();
		LightBudget = ConfiguredLightBudget();
		MaxDynamicEntityShadowLights = ConfiguredShadowLimit();
		VolumetricFarShaftLimit = ConfiguredVolumetricFarShaftLimit();
	}

	/// <summary>Debug lever: false hides every placed light regardless of the budget.</summary>
	public static bool LightsEnabled = true;

	/// <summary>Lights holding or fading in a shadow map after the last pass.</summary>
	public static int Casting;

	/// <summary>Lights that competed for a map on the last pass.</summary>
	public static int Eligible;

	/// <summary>Seconds between reassignments. Throttled to keep CPU overhead negligible.</summary>
	private const double Interval = 0.15;

	/// <summary>How long a shadow map takes to arrive or leave, and a budget-evicted on-screen light to fade out.</summary>
	private const float FadeSeconds = 0.25f;

	/// <summary>Smooth perceptual transition durations when coupled dynamic shadows promote/demote.</summary>
	public const float CoupledFadeInSeconds = 0.75f;
	public const float CoupledFadeOutSeconds = 0.45f;

	/// <summary>Smooth volumetric shaft fade-in/out and brief Hi-Z occlusion grace durations.</summary>
	public const float ShaftFadeInSeconds = 0.25f;
	public const float ShaftFadeOutSeconds = 0.35f;
	public const float VolumetricOcclusionGraceSeconds = 0.20f;

	/// <summary>How long an on-screen light takes to ramp up when entering the camera frustum or light budget.</summary>
	private const float FadeInSeconds = 0.08f;

	/// <summary>Milliseconds a light stays in view after leaving the frustum (0: off-camera lights are culled immediately).</summary>
	public const ulong LightHoldMs = 0;

	/// <summary>Milliseconds a map stays eligible after its light leaves the frustum (0: off-camera lights are culled immediately).</summary>
	public const ulong ShadowHoldMs = 0;

	/// <summary>Ranks past the shadow budget a fixture already casting may fall before its map is taken.</summary>
	public const int Slack = 4;

	/// <summary>Ranks past the light budget a visible fixture may fall before it is hidden.</summary>
	public const int LightSlack = 12;

	/// <summary>Metres from the eye within which a light was historically kept in view (0: frustum culling applies unconditionally).</summary>
	public const float NearEligibleMetres = 12.0f;

	/// <summary>Extra metres beyond range for legacy near-eye eligibility.</summary>
	public const float NearEligibleBeyondRange = 4.0f;

	/// <summary>A map whose pool reaches this far past the PLAYER stays eligible while the light itself is in the frustum.</summary>
	public const float ShadowNearPlayerBeyondRange = 10.0f;

	/// <summary>A map whose pool reaches this far past the eye stays eligible while the light itself is in the frustum.</summary>
	public const float ShadowNearEyeBeyondRange = 6.0f;

	/// <summary>Metres a light's sphere is grown by for the frustum test (0: strict sphere-frustum culling).</summary>
	private const float LightFrustumMargin = 0.0f;

	/// <summary>Metres a shadowed light's sphere is grown by for the frustum test.</summary>
	private const float ShadowFrustumMargin = 0.0f;

	/// <summary>Camera rotation cosine threshold (~1.1 degrees) triggering an immediate frustum re-cull.</summary>
	private const float CameraTurnCosineThreshold = 0.9998f;

	/// <summary>Squared camera translation threshold (0.1 m) triggering an immediate frustum re-cull.</summary>
	private const float CameraMoveDistanceSqThreshold = 0.01f;

	/// <summary>One placed fixture as the budget sees it: its stated values, read once, and its hold clocks.</summary>
	private struct Fixture
	{
		public Light3D Node;
		public bool Omni;

		/// <summary>Reach, metres — the node's OmniRange/SpotRange when last read.</summary>
		public float Range;

		/// <summary>Where the authored distance fade ends, or MaxValue without one.</summary>
		public float FadeEnd;

		/// <summary>The energy the light is lit at when fully visible (the base_energy meta).</summary>
		public float BaseEnergy;

		/// <summary>The unscaled (1.0x) Modern base energy before baked-GI dynamic scaling, for volumetric light shafts.</summary>
		public float UnscaledBaseEnergy;

		/// <summary>Whether the data states CastShadows.</summary>
		public bool Authored;

		/// <summary>Whether the guest considers the light active (<c>refii_runtime_active</c>), independent of baked-GI hiding.</summary>
		public bool GuestActive;

		/// <summary>Whether the light is eligible for runtime dynamic lighting (<c>GuestActive</c> and not hidden by baked GI).</summary>
		public bool RuntimeActive;

		/// <summary>The light zone the fixture was resolved into, 0 unresolved.</summary>
		public uint Zone;

		/// <summary>Whether the cull mask marks it an indoor light (bit 0 clear).</summary>
		public bool IndoorBit;

		/// <summary>Whether the cull mask marks it an outdoor-only light (bit 0 set, IndoorMask clear).</summary>
		public bool OutdoorBit;

		/// <summary>The shadow caster mask last stated to the node.</summary>
		public uint ShadowMask;

		/// <summary>Cached linear RGB tint of the light.</summary>
		public Vector3 LinearColor;

		/// <summary>Cached volumetric fog scattering multiplier for this fixture.</summary>
		public float VolumetricFogScale;

		/// <summary>Whether this light is an unattached floating ambient volume.</summary>
		public bool FloatingAmbient;

		/// <summary>Cached volumetric soft-core radius in metres (0 for physical fixtures).</summary>
		public float VolumetricSoftCore;

		/// <summary>World forward axis (-GlobalBasis.Z) for spotlights; zero for omni lights.</summary>
		public Vector3 SpotDir;

		/// <summary>Cosine of spotlight half-angle; -2.0f for omni lights.</summary>
		public float SpotCosHalfAngle;

		/// <summary>Visibility oracle slot tracking this light's influence sphere, or -1 if unregistered.</summary>
		public int VisibilitySlot;

		/// <summary>Visibility oracle slot tracking this light's volumetric fog envelope under <c>VisibilityCategory.Volumetric</c>.</summary>
		public int VolumetricSlot;

		/// <summary>Deterministic 64-bit light key and its matching slot in <see cref="Engine_BakedLightTable"/> (-1 if FullyDynamic).</summary>
		public ulong LightKey;
		public int BakedSlot;
		public int TableSlot;
		public float LastBakedEnergy;
		public float LastBakedShadowFade;
		public Vector4 LastAtlasRect;
		public float LastStatedRange;
		public float LastGodotEnergy;
		public float LastGodotShadowOpacity;

		/// <summary>Energy-conserving crossfade share in [0, 1] between baked direct (0.0) and live Godot Light3D (1.0).</summary>
		public float DynamicProgress;
		public float DynamicShare;
		public float DynamicTarget;
		public bool BakedVisible;
		public float EyeDist;
		public float SoftCoreRadius;
		public float ZoneMaskFloat;
		public float LastLightOracleFar;
		public bool MidShaftActive;
		public bool FarShaftActive;
		public float NearShaftFade;
		public float MidShaftFade;
		public float FarShaftFade;
		public float VolumetricOccludedTime;

		// This pass.
		public bool InTree;
		public Vector3 At;
		public bool OracleSynced;
		public float LastFogFar;
		public bool Shown;
		public bool Casting;
		public byte InFrustumBy;
		public byte VisibleBy;
		public byte WantedBy;
		public byte ScoredBy;
		public bool ShaftActive;

		// Per view: when the fixture was last inside the frustum, 0 never.
		public ulong LightSeen0, LightSeen1, ShadowSeen0, ShadowSeen1;
	}

	private static StaticLightingContainer? _lastBakedContainer;
	private static int _lastBakedTableCount = -1;

	/// <summary>Live lighting telemetry counters exposed to diagnostics.</summary>
	public static int ActiveBakedLightCount { get; private set; }
	public static int ShadowSkippedBakedLightCount { get; private set; }
	public static int CoupledDynamicLightCount { get; private set; }
	public static int ActiveNearShaftCount { get; private set; }
	public static int ActiveMidShaftCount { get; private set; }
	public static int ActiveFarShaftCount { get; private set; }

	private struct Candidate
	{
		public int Fixture;
		public float Key;
	}

	private sealed class CandidateOrder : IComparer<Candidate>
	{
		public static readonly CandidateOrder Instance = new();

		public int Compare(Candidate a, Candidate b) => a.Key.CompareTo(b.Key);
	}

	private static readonly List<Light3D> _lights = new();

	private static Fixture[] _fixtures = new Fixture[64];

	private static Fixture[] _spare = new Fixture[64];

	private static int _count;

	private static readonly Dictionary<Light3D, int> _index = new();

	private static Candidate[] _candidates = new Candidate[64];

	private static readonly Candidate[] _shaftCandidates = new Candidate[256];

	private static readonly Candidate[] _midShaftCandidates = new Candidate[256];

	private static readonly Candidate[] _farShaftCandidates = new Candidate[256];

	private static readonly Engine_VolumetricLightShafts.ShaftLightInput[] _shaftInputs =
		new Engine_VolumetricLightShafts.ShaftLightInput[Engine_VolumetricLightShafts.MaxShaftLights];

	private static readonly Engine_VolumetricLightShafts.FarVolumetricLightGpu[] _midShaftInputs =
		new Engine_VolumetricLightShafts.FarVolumetricLightGpu[Engine_VolumetricLightShafts.MaxMidLights];

	private static readonly Engine_VolumetricLightShafts.FarVolumetricLightGpu[] _farShaftInputs =
		new Engine_VolumetricLightShafts.FarVolumetricLightGpu[Engine_VolumetricLightShafts.MaxFarLights];

	private static readonly Engine_VolumetricLightShafts.FarVolumetricLightGpu[] _combinedFarShaftInputs =
		new Engine_VolumetricLightShafts.FarVolumetricLightGpu[Engine_VolumetricLightShafts.MaxFarLights];

	private static readonly Engine_VolumetricLightShafts.MistVolumeSnapshot[] _mistInputs =
		new Engine_VolumetricLightShafts.MistVolumeSnapshot[Engine_VolumetricLightShafts.MaxMistVolumes];

	private static readonly Engine_VolumetricLightShafts.VolumetricCapsule[] _capsuleInputs =
		new Engine_VolumetricLightShafts.VolumetricCapsule[Engine_VolumetricLightShafts.MaxCapsules];

	private static int _registryGeneration = -1;
	private static int _lastSnapshotRegistryGen = -1;

	private static int _metaGeneration = -1;

	private static int _zoneGeneration = -1;

	private static int _shaftMediumGen = -1;

	private static int _shaftAtlasGen = -1;

	private static readonly int[] _cachedShaftFixtures = new int[Engine_VolumetricLightShafts.MaxShaftLights];

	private static int _cachedShaftCount;

	private static readonly int[] _cachedMidShaftFixtures = new int[Engine_VolumetricLightShafts.MaxMidLights];

	private static int _cachedMidShaftCount;

	private static readonly int[] _cachedFarShaftFixtures = new int[Engine_VolumetricLightShafts.MaxFarLights];

	private static int _cachedFarShaftCount;

	private static int _cachedFullHiZCulledVolumetricShafts;

	private static bool _cachedShaftValid;

	private static int _cachedShaftMax = -1;

	private static float _cachedCloseRange = -1.0f;

	private static float _cachedMidRange = -1.0f;

	private static float _cachedFarRange = -1.0f;

	private static bool _cachedUltraMidHalfRes;

	private static int _cachedShaftFixtureCount = -1;

	private static int _cachedShaftMetaGen = -1;

	private static int _cachedShaftZoneGen = -1;

	private static bool _cachedShaftInterior;

	private static uint _cachedShaftHeroZone;

	private static readonly Dictionary<Light3D, float> _fading = new();

	private static readonly Dictionary<Light3D, float> _visibilityTarget = new();

	private static readonly Dictionary<Light3D, float> VisibilityLevel = new();

	private static readonly List<Light3D> _settled = new();

	private static readonly Camera3D[] _views = new Camera3D[2];

	private static int _viewsLast;

	private static int _wantedCount;

	private static double _since = double.MaxValue;

	private static readonly Vector3[] _lastCameraPos =
	{
		new(float.MaxValue, float.MaxValue, float.MaxValue), new(float.MaxValue, float.MaxValue, float.MaxValue),
	};

	private static readonly Vector3[] _lastCameraDir = new Vector3[2];

	private static readonly Plane[] _emptyFrustum = Array.Empty<Plane>();

	private static ulong _tableFrame = ulong.MaxValue;

	private static ulong _passFrame = ulong.MaxValue;

	private const string AuthoredShadowName = Engine_LevelLights.AuthoredShadowMeta;

	private const string BaseEnergyName = Engine_LevelLights.BaseEnergyMeta;

	private const string VolumetricFogScaleName = Engine_LevelLights.VolumetricFogScaleMeta;

	private const string RuntimeActiveName = Engine_LevelLights.RuntimeActiveMeta;

	private static StringName? _authoredShadowSn;
	private static StringName? _baseEnergySn;
	private static StringName? _volumetricFogScaleSn;
	private static StringName? _runtimeActiveSn;

	private static bool HasMetaCached(Node node, string name, ref StringName? cache)
	{
		if (Refii.Core.Engine_AppRoot.IsTestHost)
		{
			return node.HasMeta(name);
		}
		cache ??= new StringName(name);
		return node.HasMeta(cache);
	}

	private static Variant GetMetaCached(Node node, string name, ref StringName? cache)
	{
		if (Refii.Core.Engine_AppRoot.IsTestHost)
		{
			return node.GetMeta(name);
		}
		cache ??= new StringName(name);
		return node.GetMeta(cache);
	}

	/// <summary>Current smooth visibility fade factor in [0, 1] for <paramref name="light"/>.</summary>
	public static float VisibilityFactorOf(Light3D light)
	{
		if (Engine_LevelStaticLighting.HasActiveBakedLights &&
		    _index.TryGetValue(light, out int i) && (uint)i < (uint)_count && _fixtures[i].BakedSlot >= 0)
		{
			return _fixtures[i].DynamicShare;
		}

		return VisibilityLevel.TryGetValue(light, out float level) ? level : (light.Visible ? 1.0f : 0.0f);
	}

	/// <summary>Returns true when <paramref name="light"/> is currently illuminated via <see cref="Engine_BakedLightTable"/>.</summary>
	public static bool IsBakedFixtureVisible(Light3D light) =>
		Engine_LevelStaticLighting.HasActiveBakedLights &&
		_index.TryGetValue(light, out int i) &&
		(uint)i < (uint)_count &&
		_fixtures[i].BakedSlot >= 0 &&
		_fixtures[i].BakedVisible;

	private static float BaseEnergyOf(Light3D light)
	{
		if (_index.TryGetValue(light, out int i))
		{
			return _fixtures[i].BaseEnergy;
		}

		return ReadBaseEnergy(light);
	}

	private static float ReadBaseEnergy(Light3D light) =>
		HasMetaCached(light, BaseEnergyName, ref _baseEnergySn)
			? (float)GetMetaCached(light, BaseEnergyName, ref _baseEnergySn).AsDouble()
			: light.LightEnergy;

	public override void _Ready() => ProcessPriority = 550;

	/// <summary>Gets or resets live volumetric shaft Hi-Z culling counts for telemetry.</summary>
	public static int ActiveVolumetricShafts { get; private set; }

	public static int HiZCulledVolumetricShafts { get; private set; }

	private static void EnsurePositionalAtlasAllocated(Viewport? vp)
	{
		if (vp is not null && GodotObject.IsInstanceValid(vp) && vp.PositionalShadowAtlasSize == 0)
		{
			vp.PositionalShadowAtlasSize = Refii.Game.GameWindowSettings.DefaultPositionalShadowAtlasSize;
		}
	}

	/// <summary>The light zone view <paramref name="view"/>'s player stands in.</summary>
	private static uint ZoneOfView(int view) =>
		view == 0 ? Engine_LightZones.HeroZone : Refii.Game.GameEntities.SecondViewZone;

	/// <summary>
	/// Strict camera frustum gate for placed lights: a placed light is eligible to turn on ONLY when
	/// its light sphere <c>(position, range)</c> intersects the active camera frustum.
	/// </summary>
	public static bool IsPlacedLightEligibleForView(Plane[] frustum, int planeCount, Vector3 position, float range) =>
		SphereInView(frustum, planeCount, position, MathF.Max(0f, range));

	private static float TargetOf(Light3D light) => _fading.TryGetValue(light, out float target) ? target : 1.0f;

	private static void ApplyMode(Light3D light, bool omni)
	{
		if (light.DistanceFadeShadow <= 0f || light.DistanceFadeShadow > MaxShadowDistance)
		{
			light.DistanceFadeShadow = MaxShadowDistance;
		}

		if (!omni)
		{
			return;
		}

		var omniLight = (OmniLight3D)light;
		if (omniLight.OmniShadowMode != OmniLight3D.ShadowMode.Cube)
		{
			omniLight.OmniShadowMode = OmniLight3D.ShadowMode.Cube;
		}
	}

	private static float RangeOf(Light3D light) =>
		light is OmniLight3D omni ? omni.OmniRange : light is SpotLight3D spot ? spot.SpotRange : 0f;

	private static ref ulong LightSeenOf(ref Fixture f, int view) =>
		ref (view == 0 ? ref f.LightSeen0 : ref f.LightSeen1);

	private static ref ulong ShadowSeenOf(ref Fixture f, int view) =>
		ref (view == 0 ? ref f.ShadowSeen0 : ref f.ShadowSeen1);

	/// <summary>
	/// Computes tight physical Hi-Z probe half-extents and AABB-surface near-guard for a placed light
	/// without arbitrary indoor/outdoor restrictions (lights behind open windows/doorways pass Hi-Z,
	/// while lights behind solid windowless walls stay occluded even when near the exterior wall). Pure.
	/// </summary>
	public static (float ProbeHalfExtent, float NearGuardMetres) ComputeLightHiZProbe(float range)
	{
		float probeHalf = Math.Clamp(MathF.Max(0.5f, range) * 0.30f, 0.65f, 2.25f);
		return (probeHalf, 0.75f);
	}

	/// <summary>
	/// Computes the Hi-Z bounding-box probe half-extent and near-camera bypass guard for a
	/// volumetric light shaft source under <see cref="Refii.Core.Engine_VisibilityOracle.VisibilityCategory.Volumetric"/>.
	/// Intentionally inflated relative to surface point probes with a generous near guard so
	/// scattering spheres cannot flicker when walking past doorframes, pillars, or corners. Pure.
	/// </summary>
	public static (float ProbeHalfExtent, float NearGuardMetres) ComputeVolumetricHiZProbe(float range)
	{
		float safeRange = MathF.Max(1.0f, range);
		float probeHalf = Math.Clamp(safeRange * 0.70f, 2.0f, 7.0f);
		float nearGuard = Math.Clamp(safeRange * 0.40f, 2.5f, 6.0f);
		return (probeHalf, nearGuard);
	}

	/// <summary>Returns true when a fixture's light core probe is confirmed behind solid walls by the Hi-Z oracle.</summary>
	public static bool IsFixtureOccludedByOracle(int visibilitySlot) =>
		visibilitySlot >= 0 &&
		Refii.Core.Engine_VisibilityOracle.Query(visibilitySlot) ==
		Refii.Core.Engine_VisibilityOracle.VisibilityTier.Occluded;

	/// <summary>
	/// Prevents self-occlusion when the camera stands inside or adjacent to a fixture's active
	/// illumination sphere (<c>distance &lt;= range * 0.90</c>), while preserving full GPU Hi-Z occlusion
	/// for lights beyond that radius. Pure helper for headless tests.
	/// </summary>
	public static bool ShouldCullLightByHiZ(float distance, float range, bool oracleOccluded) =>
		oracleOccluded && distance > range * 0.90f;

	private static int SaturatingAdd(int a, int b) => a > int.MaxValue - b ? int.MaxValue : a + b;

	/// <summary>Whether a light <paramref name="distance"/> metres from the eye with reach <paramref name="range"/> is in view whatever the frustum says.</summary>
	public static bool NearEligible(float distance, float range) =>
		distance <= NearEligibleMetres || distance <= range + NearEligibleBeyondRange;

	/// <summary>Whether a map stays eligible whatever the frustum says: its pool reaches near the player or the eye.</summary>
	public static bool ShadowNearEligible(float playerDistance, float eyeDistance, float range) =>
		playerDistance <= range + ShadowNearPlayerBeyondRange || eyeDistance <= range + ShadowNearEyeBeyondRange;

	/// <summary>Whether something last seen at <paramref name="seenMs"/> (0 never) is still held at <paramref name="nowMs"/>.</summary>
	public static bool Held(ulong seenMs, ulong nowMs, ulong holdMs) =>
		seenMs != 0 && nowMs - seenMs <= holdMs;

	/// <summary>
	/// Whether any part of the sphere is inside the camera's planes.
	/// In Godot 4, Camera3D frustum plane normals face OUTWARD.
	/// If the centre is more than radius in front of any plane (<c>DistanceTo(centre) &gt; radius</c>),
	/// the entire sphere is strictly outside the frustum.
	/// </summary>
	public static bool SphereInView(Plane[] frustum, int planeCount, Vector3 centre, float radius) =>
		Refii.Core.Engine_VisibilityOracle.IsSphereInFrustum(frustum, planeCount, centre, radius);

	/// <summary>Convenience overload for array slice or test suites.</summary>
	public static bool SphereInView(Plane[] frustum, Vector3 centre, float radius) =>
		SphereInView(frustum, frustum.Length, centre, radius);

	/// <summary>Drops region-scoped light budget lists and fading state on region unload.</summary>
	public static void ClearRegionCaches()
	{
		_lights.Clear();
		_index.Clear();
		_count = 0;
		_fading.Clear();
		_visibilityTarget.Clear();
		VisibilityLevel.Clear();
		_settled.Clear();
		Array.Clear(_views);
		_viewsLast = 0;
		_wantedCount = 0;
		_cachedShaftCount = 0;
		_cachedFarShaftCount = 0;
		_cachedShaftValid = false;
	}

}
