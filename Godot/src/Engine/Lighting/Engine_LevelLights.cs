using System;
using System.Collections.Generic;
using Godot;
using Refii.Gdb;
using Refii.Host;
using Refii.Level;

namespace Refii.Lighting;

/// <summary>
/// The region's PLACED lights — every torch, brazier, lantern and fixture the level states.
///
/// Until this landed a region was lit by exactly two things: the theme's one directional sun and
/// the offline bake. That is correct at noon in an open street and wrong everywhere else — a lit
/// torch threw no light on the wall behind it, and an interior with no sun reaching it was lit
/// only by whatever the bake happened to hold. The guest places 772 light components across the
/// shipped levels; we placed none.
///
/// A placed light is an ENTITY COMPONENT, not a level-owned array. It arrives through the same
/// entity/layer/placement chain as props and particle effects, which is why this reads it the way
/// <see cref="Engine_LevelFx"/> reads emitters — through the cross-file parent walk — rather than
/// looking for a light table that does not exist.
/// </summary>
public static partial class Engine_LevelLights
{
	private static StringName? _stationaryHeroSn;
	private static StringName? _unscaledBaseEnergySn;
	private static StringName? _baseEnergySn;
	private static StringName? _rawIntensitySn;
	private static StringName? _rawRangeSn;
	private static StringName? _floatingAmbientSn;
	private static StringName? _surfaceSoftCoreSn;
	private static StringName? _volumetricSoftCoreSn;
	private static StringName? _runtimeActiveSn;
	private static StringName? _initialActiveSn;

	private static StringName CachedSn(string key, ref StringName? cache) =>
		cache ??= new StringName(key);

	private static bool HasMetaCached(GodotObject node, string key, ref StringName? cache) =>
		node.HasMeta(CachedSn(key, ref cache));

	private static Variant GetMetaCached(GodotObject node, string key, ref StringName? cache) =>
		node.GetMeta(CachedSn(key, ref cache));

	private static void SetMetaCached(GodotObject node, string key, ref StringName? cache, Variant value) =>
		node.SetMeta(CachedSn(key, ref cache), value);

	/// <summary>
	/// FNV-1 of "GraphicAppearanceLightComponent" — the property an entity states to carry a light.
	///
	/// The guest never spells this hash out; it builds the name at runtime. <c>sub_8263C388</c>
	/// registers the type from the string "CECGraphicAppearanceLight" (0x820C57B0), and
	/// <c>sub_826302C0</c> turns a type name into a property name by stripping the leading "CEC"
	/// (<c>sub_8222CED0(&amp;v5, (_BYTE *)(a2 + 3))</c>) and appending "Component"
	/// (<c>sub_821DA9C0(v6, "Component")</c>). The intern it goes through, <c>sub_822078A0</c>,
	/// only allocates and copies — there is no case folding — so the property name is exactly
	/// "GraphicAppearanceLightComponent".
	///
	/// The hash is therefore COMPUTED rather than quoted, and it was checked the only way a
	/// computed hash can be: against a value this project already had proven. Our FNV-1 reproduces
	/// ParticleEmitter = 0x4EDC9083 from its own name, and the same function gives 0xBB61B654 here.
	/// The shipped data agrees — 772 occurrences of this word across levels.bnk, alongside 436
	/// HalfAngleDegrees, 606 FadeRange and 408 FlickeringRate.
	/// </summary>
	public const uint GraphicAppearanceLightComponent = 0xBB61B654;

	// The component's own fields, read by `sub_825C0CC0` (0x825C0CC0). Every offset below is
	// measured from the COMPONENT BASE — r28 in that function, which is its first argument — and
	// was read out of the disassembly rather than taken from a summary.
	public const uint Colour = 0xB76325F5;

	public const uint Red = 0x3A232172;

	public const uint Green = 0x608C9792;

	public const uint Blue = 0xB1911CC9;

	public const uint Intensity = 0x8F89F9D4;

	public const uint Range = 0xF21E235C;

	public const uint LightType = 0x141A09CB;

	public const uint HalfAngleDegrees = 0x25ECC30E;

	public const uint FadeDistance = 0x38B010EA;

	public const uint FadeRange = 0x7505C7FA;

	public const uint CastShadows = 0x63200437;

	public const uint InitialActive = 0xFA11F9CD;

	public const uint AttachToEntityPosition = 0x84886409;

	public const uint IgnoreZoning = 0x59732763;

	public const uint FlickeringBrightnessRange = 0xB6EE59FF;

	public const uint FlickeringRadiusRange = 0x553EE81A;

	public const uint FlickeringRate = 0x5CD3FCE3;

	// Fable 3 GraphicAppearanceLightComponent additions (IDA 0x827CE880):
	public const uint SpriteOnly = 0x3B248FE0;

	public const uint LightPoint1 = 0x38535D04;

	public const uint LightPoint2 = 0x38535D07;

	/// <summary>
	/// The dummy a light hangs on, and the reason a lamp lights its own head rather than its foot.
	///
	/// <c>sub_821E44F0</c> resolves a light's position in a strict order, and the middle case is
	/// the ordinary one: unless <c>AttachToEntityPosition</c> is set, it interns
	/// "Prop.Layout.Light" (the string is at 0x820D2470, interned into <c>dword_8349B808</c> by
	/// <c>sub_83266628</c>), asks the model for how many such dummies it has via
	/// <c>sub_825727B0</c>, and emits ONE PRIMITIVE PER DUMMY —
	/// <c>821E4A24 sub_825C2108(v5 - 12, v46, a2, a3)</c> inside the loop.
	///
	/// So a model with two of these carries two lights, and this is a count rather than a lookup.
	/// <see cref="Engine_LevelFx.DummyBoneName"/> already maps this spelling onto the rig's own —
	/// "Layout_Light_DummyObject" — which the lamp models demonstrably carry beside their
	/// FX_Particle_DummyObject.
	/// </summary>
	public const string LightDummy = "Prop.Layout.Light";

	/// <summary>
	/// Maximum horizontal distance (in meters) within which compatible point lights of the same type
	/// and chromaticity (candle stands, multi-candle tables, candelabras, chandeliers) are clustered
	/// into a single point light placed at the cluster centroid, preventing multi-candle groups from
	/// emitting duplicate overlapping lights while keeping distinct fixtures separate.
	/// </summary>
	public const float FlameClusterRadius = 1.35f;

	public const float FlameClusterRadiusSq = FlameClusterRadius * FlameClusterRadius;

	/// <summary>
	/// Maximum vertical distance (in meters) for same-type point light clustering, preventing lights on
	/// different building floors or vertical tiers from being merged.
	/// </summary>
	public const float FlameClusterMaxVertical = 0.75f;

	/// <summary>The GDB null hash — an empty reference, not a missing one.</summary>
	public const uint NullHash = 0x811C9DC5;

	/// <summary>
	/// Intensity when the entity does not state one: <b>16.0</b>, from the constructor
	/// <c>sub_826310D0</c>.
	///
	/// This is not a neutral default and it cannot be treated as one. <c>Intensity</c> is one of
	/// the GATED reads in <c>sub_825C0CC0</c> — it happens only when
	/// <c>GDBEntry_GetPropTyped(entry, hash, 8)</c> reports the property exists — so an entity
	/// that states no Intensity keeps whatever the constructor put there, and the constructor put
	/// 16. Defaulting to 1.0 instead would under-light every such fixture by a factor of sixteen.
	/// </summary>
	public const float DefaultIntensity = 16.0f;

	/// <summary>
	/// Fallback intensity in Modern lighting mode when a light component omits an explicit
	/// <c>Intensity</c> property, calibrated to match authored street lamps (<c>1.05</c>).
	/// </summary>
	public const float DefaultModernIntensity = 1.05f;

	/// <summary>
	/// Base intensity multiplier applied to all placed lights in Modern mode while keeping the
	/// user-facing <c>placed_light_scale</c> CVar default at <c>1.0</c>. Leaves light range untouched.
	/// </summary>
	public const float ModernBaseEnergyScale = 3.5f;

	/// <summary>
	/// Title-specific Modern energy multiplier for Fable 3, compensating for its systematically
	/// lower authored GDB <c>Intensity</c> values (<c>0.40..0.90</c> vs Fable 2's <c>1.0..1.5</c>)
	/// under Godot's built-in <c>1/d</c> light falloff (safe without wall blowout thanks to the 1.65x
	/// source-radius diffuse near-field cap in <c>fable_lighting.gdshaderinc</c>).
	/// </summary>
	public const float Fable3ModernEnergyScale = 2.50f;

	/// <summary>
	/// Title-specific Modern reach multiplier for Fable 3 placed lights so default <c>1.0x</c>
	/// room fill matches Fable 2 parity.
	/// </summary>
	public const float Fable3ModernReachScale = 1.35f;

	/// <summary>
	/// Minimum authored raw intensity floor for active Fable 3 fixtures in Modern mode
	/// (lifts ultra-dim <c>0.10</c> chandeliers into natural room illumination).
	/// </summary>
	public const float Fable3MinFixtureIntensity = 0.45f;

	/// <summary>Returns the title-specific Modern energy multiplier (<c>1.0</c> for Fable 2, <c>2.50</c> for Fable 3).</summary>
	public static float ComputeTitleModernEnergyMultiplier(bool isFable3) =>
		isFable3 ? Fable3ModernEnergyScale : 1.0f;

	/// <summary>Returns the title-specific Modern reach multiplier (<c>1.0</c> for Fable 2, <c>1.35</c> for Fable 3).</summary>
	public static float ComputeTitleModernReachMultiplier(bool isFable3) =>
		isFable3 ? Fable3ModernReachScale : 1.0f;

	/// <summary>How a placed light participates in hybrid GPU-BVH static GI (<c>.lgi</c>).</summary>
	public enum LightBakeRole
	{
		StaticBaked = 0,
		StationaryHero = 1,
		FullyDynamic = 2,
	}

	/// <summary>Metadata key marking whether a spawned placed light is 100% covered by baked static GI (<c>.lgi</c>).</summary>
	public const string StaticBakedMeta = "refii_static_baked";

	/// <summary>Metadata key marking whether a spawned placed light is a hybrid <see cref="LightBakeRole.StationaryHero"/> fixture.</summary>
	public const string StationaryHeroMeta = "refii_stationary_hero";

	/// <summary>Metadata key marking whether a spawned light belongs to an always-on flame/brazier/torch fixture.</summary>
	public const string SyntheticFlameMeta = "refii_synthetic_flame";

	/// <summary>Fraction of direct radiance from <see cref="LightBakeRole.StationaryHero"/> fixtures baked into <c>.lgi</c> so static world surfaces receive 100% full-brightness illumination with zero pop-in at any distance.</summary>
	public const float StationaryBakedDirectShare = 1.0f;

	/// <summary>
	/// Returns true when flicker amplitude is prominent enough to warrant keeping the fixture live
	/// as <see cref="LightBakeRole.StationaryHero"/> instead of folding 100% into static baked GI. Pure.
	/// </summary>
	public static bool IsProminentFlicker(float brightnessRange, float radiusRange, float rate) =>
		rate > 1e-4f && (brightnessRange >= 0.12f || radiusRange >= 0.25f);

	/// <summary>Returns the runtime dynamic energy scale for a placed light (always 1.0x physical energy; crossfade handles baked/dynamic balance). Pure.</summary>
	public static float ComputeBakedGiDynamicEnergyScale(bool isStationaryHero, bool bakedGiActive) => 1.0f;

	/// <summary>
	/// Returns true when a light's entity or fixture name represents an always-burning flame
	/// source (torch, brazier, campfire, candle, hearth) that stays active during daytime. Pure.
	/// </summary>
	public static bool IsAlwaysOnFlameFixture(string? nameOrPath)
	{
		if (string.IsNullOrEmpty(nameOrPath))
		{
			return false;
		}

		return nameOrPath.Contains("torch", StringComparison.OrdinalIgnoreCase) ||
		       nameOrPath.Contains("brazier", StringComparison.OrdinalIgnoreCase) ||
		       nameOrPath.Contains("campfire", StringComparison.OrdinalIgnoreCase) ||
		       nameOrPath.Contains("bonfire", StringComparison.OrdinalIgnoreCase) ||
		       nameOrPath.Contains("firegrate", StringComparison.OrdinalIgnoreCase) ||
		       nameOrPath.Contains("fireplace", StringComparison.OrdinalIgnoreCase) ||
		       nameOrPath.Contains("candle", StringComparison.OrdinalIgnoreCase) ||
		       nameOrPath.Contains("candelabra", StringComparison.OrdinalIgnoreCase) ||
		       nameOrPath.Contains("hearth", StringComparison.OrdinalIgnoreCase) ||
		       nameOrPath.Contains("flame", StringComparison.OrdinalIgnoreCase);
	}

	/// <summary>
	/// Returns true when a baked light belongs in the Always-On (<c>IndoorRgb9E5</c>) channel rather
	/// than the dusk/night channel: indoor fixtures and always-burning flames/braziers/torches
	/// remain visible in baked GI at midday, while outdoor streetlamps route to Night. Pure.
	/// </summary>
	public static bool IsBakedAlwaysOnChannel(
		bool isIndoorLight,
		bool isSyntheticFlame,
		bool isFlameFixture,
		bool initialActive = true) =>
		isIndoorLight || isSyntheticFlame || (initialActive && isFlameFixture);

	/// <summary>Returns whether <paramref name="node"/> is marked as a <see cref="LightBakeRole.StationaryHero"/> fixture.</summary>
	/// <summary>Returns whether <paramref name="node"/> is marked as a <see cref="LightBakeRole.StationaryHero"/> fixture.</summary>
	public static bool IsStationaryHero(Light3D node) =>
		HasMetaCached(node, StationaryHeroMeta, ref _stationaryHeroSn) &&
		GetMetaCached(node, StationaryHeroMeta, ref _stationaryHeroSn).AsBool();

	/// <summary>Metadata key holding the unscaled Modern base energy for volumetric light shafts.</summary>
	public const string UnscaledBaseEnergyMeta = "unscaled_base_energy";

	/// <summary>Reads the unscaled (<c>1.0x</c>) Modern base energy of <paramref name="node"/> for volumetric light shafts.</summary>
	public static float ReadUnscaledBaseEnergy(Light3D node)
	{
		if (HasMetaCached(node, UnscaledBaseEnergyMeta, ref _unscaledBaseEnergySn))
		{
			return (float)GetMetaCached(node, UnscaledBaseEnergyMeta, ref _unscaledBaseEnergySn).AsDouble();
		}

		float baseEnergy = HasMetaCached(node, BaseEnergyMeta, ref _baseEnergySn)
			? (float)GetMetaCached(node, BaseEnergyMeta, ref _baseEnergySn).AsDouble()
			: node.LightEnergy;
		float scale = ComputeBakedGiDynamicEnergyScale(IsStationaryHero(node), Engine_LevelStaticLighting.HasActiveVolume);
		return scale > 1e-4f ? baseEnergy / scale : baseEnergy;
	}

	/// <summary>
	/// Classifies a placed light into <see cref="LightBakeRole.StaticBaked"/> (100% baked into <c>.lgi</c>
	/// and hidden at runtime when baked GI is active), <see cref="LightBakeRole.StationaryHero"/>
	/// (partial direct + indirect bounce baked, dynamic hero direct/specular + shadow/flicker live), or
	/// <see cref="LightBakeRole.FullyDynamic"/> (excluded from static direct bake).
	/// </summary>
	public static LightBakeRole ClassifyLightBakeRole(
		bool initialActive,
		bool hasFlicker,
		bool castShadows,
		bool isSpot,
		bool isFloatingAmbient,
		bool isDynamicTarget)
	{
		if (!initialActive || isDynamicTarget)
		{
			return LightBakeRole.FullyDynamic;
		}

		if (!isFloatingAmbient && (castShadows || hasFlicker || isSpot))
		{
			return LightBakeRole.StationaryHero;
		}

		return LightBakeRole.StaticBaked;
	}

	/// <summary>Normalizes positive authored intensity on Fable 3 in Modern mode so dim fixtures match Fable 2 radiance.</summary>
	public static float NormalizeRawIntensityForTitle(float rawIntensity, bool isFable3, bool modernModel) =>
		(isFable3 && modernModel && rawIntensity > 0.0f)
			? MathF.Max(rawIntensity, Fable3MinFixtureIntensity)
			: rawIntensity;

	/// <summary>
	/// Base reach multiplier (+50%) applied to all placed lights in Modern mode while keeping the
	/// user-facing <c>placed_light_reach_scale</c> CVar default at <c>1.0</c>.
	/// </summary>
	public const float ModernBaseReachScale = 1.5f;

	/// <summary>
	/// Default volumetric scattering flux multiplier for placed and synthetic lights in Modern mode.
	/// </summary>
	public const float DefaultVolumetricFogScale = 5.0f;

	/// <summary>
	/// Soft shadow filter blur applied to floating ambient lights when casting dynamic entity shadows.
	/// </summary>
	public const float FloatingShadowBlur = 2.5f;

	/// <summary>
	/// Soft-core radius fraction of effective range for floating omni volumetric scattering.
	/// </summary>
	public const float FloatingVolumetricCoreFraction = 0.48f;

	/// <summary>
	/// Soft-core radius fraction of effective range for floating spot volumetric scattering.
	/// </summary>
	public const float FloatingSpotCoreFraction = 0.30f;

	/// <summary>
	/// Soft-core radius fraction of effective range for floating omni surface illumination.
	/// </summary>
	public const float FloatingSurfaceCoreFraction = 0.35f;

	/// <summary>
	/// Energy-preserving surface normalization gain for soft-core ambient lights.
	/// </summary>
	public const float FloatingSurfaceCoreGain = 1.35f;

	/// <summary>The guest's <c>LightType</c> values. NOT the render-primitive enum.</summary>
	/// <remarks>
	/// There are two light enumerations in this engine and they disagree. <c>sub_825C2108</c>
	/// branches on the GDB field at component+28 — <c>lwz r11, 0x1C(r31)</c> then
	/// <c>cmpwi cr6, r11, 2</c>, taking the POINT path when it equals 2 and falling through to the
	/// spot path otherwise — so the authored values are 1 = spot, 2 = point.
	///
	/// The render primitives are numbered differently (PointLight = 8, SpotLight = 9,
	/// DirLight = 10, in the table at 0x8331AE50), and reading an authored LightType against that
	/// table would silently produce the wrong kind of light for every fixture in the game.
	///
	/// <c>LightType == 0</c> is the constructor default and builds NO primitive. That it might
	/// name a directional light is not established — there is no Directional or Omni string
	/// anywhere in this path — so it is treated as "no light", which is what the guest does with it.
	/// </remarks>
	public const int LightTypeSpot = 1;

	public const int LightTypePoint = 2;

	/// <summary>One light an entity states, with where on the entity it hangs.</summary>
	/// <param name="ColourLinear">
	/// The light's colour, already divided by 255 and NOT gamma-decoded.
	///
	/// <c>sub_825C2108</c> loads the three bytes at component+18/+17/+16, converts each with
	/// <c>fcfid</c>/<c>frsp</c> and multiplies by <c>flt_833216C8</c> = 0x3B808081 = 1/255
	/// (<c>825c222c fmuls f6, f8, f13</c>). There is no <c>pow</c> and no squaring on this path —
	/// unlike the colour TEXTURE decode, which squares. Treating a light colour as if it needed
	/// the texture transfer would darken every warm fixture toward red.
	/// </param>
	/// <param name="Intensity">
	/// The scalar the guest premultiplies into that colour, together with the fade multiplier:
	/// <c>825c2180 fmuls f0, f0, f13</c> with f0 = component+60 (the fade) and f13 = component+20
	/// (Intensity). It is separate from the colour in the data and combined before the renderer
	/// ever sees it, so it belongs on the light's ENERGY rather than in its tint.
	/// </param>
	/// <param name="Range">
	/// The light's reach in raw guest world units — <c>stfs f1, 0x18(r28)</c>, with no scaling
	/// applied anywhere between the GDB read and the render primitive (where it lands at +144).
	/// </param>
	/// <param name="HalfAngleRadians">
	/// The spot cone's half angle, ALREADY IN RADIANS. The field is authored in DEGREES and
	/// converted on the way in: <c>825c0d8c fmuls f0, f1, f0</c> with f0 = flt_82100ED4 =
	/// 0x3C8EFA35 = 0.017453292, then <c>825c0d90 stfs f0, 0x20(r28)</c>. The save-game serializer
	/// names the same offset "HalfAngleRadians", which confirms the stored unit.
	/// </param>
	/// <param name="Dummy">
	/// The rig attachment this light hangs on, empty when the entity states
	/// <c>AttachToEntityPosition</c> and the light belongs at the entity's own origin.
	/// </param>
	/// <param name="FlickerRate">
	/// How fast the flicker walk moves, and the GATE on the whole effect — at zero the walk never
	/// leaves its starting value and neither range does anything. See <see cref="Engine_LightFlicker"/>.
	/// </param>
	public readonly record struct LightPlacement(
		Vector3 ColourLinear,
		float Intensity,
		float Range,
		int Type,
		float HalfAngleRadians,
		float FadeDistance,
		float FadeRange,
		bool CastShadows,
		bool Active,
		string Dummy,
		float FlickerRate,
		float FlickerBrightnessRange,
		float FlickerRadiusRange,
		bool IgnoreZoning = false,
		bool IsSyntheticFlame = false,
		bool IsFloatingAmbient = false,
		string? LightPoint1 = null,
		string? LightPoint2 = null);

	/// <summary>
	/// Builds the region's placed lights under <paramref name="container"/>, and returns how many.
	/// </summary>
	/// <remarks>
	/// ONE LIGHT PER DUMMY, not one per placement. <c>sub_821E44F0</c> asks the model how many
	/// <c>Prop.Layout.Light</c> attachment points it carries and loops over them, indexing the
	/// component's own light vector by the dummy's index — so a twin-headed lamp post is two
	/// lights, and collapsing it to one loses half of them.
	/// </remarks>
	/// <summary>
	/// Every placed light, for the FX system's lit term. The guest's particle vertex shader
	/// lights a particle as `ambient + Σ point lights` (blob 0038, slots 1..N of
	/// `g_GlobalLightParamsVS`) — smoke beside a torch is torch-coloured. Registered at spawn,
	/// validated at query, because a level change frees the nodes without telling anyone.
	/// </summary>
	private static readonly List<Light3D> FxRegistry = new();

	private static readonly HashSet<string> RelevantConfigKeys = new(StringComparer.OrdinalIgnoreCase)
	{
		"placed_light_scale",
		"placed_light_range",
		"placed_light_fade",
		"placed_light_limit",
		"placed_light_shadows",
		"placed_shadow_limit",
		"placed_shadow_range",
		"baked_light_range",
		"baked_shadow_range",
		"volumetric_fog",
		"volumetric_close_range",
		"volumetric_mid_range",
		"volumetric_far_range",
		"volumetric_shaft_limit",
		"volumetric_far_shaft_limit",
		"volumetric_fog_quality",
		"outdoor_volumetric_shaft_scale",
		"interior_volumetric_shaft_scale",
		"outdoor_fog_scale",
		"interior_fog_scale",
		"building_interior_light_scale",
		"floating_light_softness",
		"ambient_light_scale",
		"interior_ambient_scale",
		"building_interior_ambient_scale",
		"screen_space_ao",
		"ssao_quality",
		"baked_ao_strength",
		"ao_light_affect",
		"sun_shadow_distance",
		"sun_shadow_splits",
		"sun_shadow_map",
		"gi_half_resolution",
		"sdfgi_enabled",
		Refii.Models.Engine_ShaderSpecialisation.ShadowlessKey,
	};

	// Live presets publish each setting separately. Rechecking a missing atlas for
	// every draw-distance or light-count change cancels and restarts the same bake.
	private static readonly HashSet<string> BakeConfigKeys = new(StringComparer.OrdinalIgnoreCase)
	{
		"graphics_preset",
		"placed_light_reach_scale",
		"building_interior_reach_scale",
		"baked_ao_enabled",
		"terrain_ao_resolution",
		"static_shadow_resolution",
		Engine_BakePolicy.Key,
	};

	/// <summary>Distinguishes live light changes from changes to the static bake inputs.</summary>
	/// <param name="key">Changed setting, or an empty key for a full reload.</param>
	/// <param name="reloadBakes">Whether to recheck the active scenario's shadow and AO caches.</param>
	/// <returns>Whether to refresh lighting settings.</returns>
	internal static bool ShouldReloadConfig(string key, out bool reloadBakes)
	{
		reloadBakes = string.IsNullOrEmpty(key) || BakeConfigKeys.Contains(key);
		return reloadBakes || RelevantConfigKeys.Contains(key);
	}

	static Engine_LevelLights()
	{
		Refii.Core.Engine_RefiiConfig.OnConfigChanged += (key, _) =>
		{
			if (ShouldReloadConfig(key, out bool reloadBakes))
			{
				ReloadConfig(reloadBakes);
			}
		};
	}

	/// <summary>The fixture's reach as BUILT, before any live scaling, kept so a sweep can be
	/// relative to the authored value rather than to whatever the last sweep left.</summary>
	public const string AuthoredRangeMeta = "refii_authored_range";

	public const string RawIntensityMeta = "raw_intensity";

	public const string RawRangeMeta = "raw_range";

	public const string RawFadeDistanceMeta = "raw_fade_distance";

	public const string RawFadeRangeMeta = "raw_fade_range";

	public const string FloatingAmbientMeta = "floating_ambient";

	public const string SurfaceSoftCoreMeta = "surface_soft_core";

	public const string VolumetricSoftCoreMeta = "volumetric_soft_core";

	/// <summary>
	/// A live multiplier on every placed fixture's reach, for measuring what `placed_light_range`
	/// costs WITHOUT a level reload. 1.0 is whatever the level was built with.
	/// </summary>
	/// <remarks>
	/// Godot re-pairs a light against every geometry instance its AABB touches, so pairing cost
	/// tracks the volume each fixture covers, the cube of its range. Scaling live costs one
	/// re-pair pass; `placed_light_range` itself is read at light CREATION and needs a reload.
	/// </remarks>
	public static float RangeScale = 1.0f;

	[Obsolete("Unattached light scaling has been removed. Use the overload without isUnattached.")]
	public static void ComputeEffectiveLightValues(
		float rawIntensity,
		float rawRange,
		bool isIndoorLight,
		bool isUnattached,
		out float baseEnergy,
		out float authoredRange)
	{
		_ = isUnattached;
		ComputeEffectiveLightValues(rawIntensity, rawRange, isIndoorLight, out baseEnergy, out authoredRange);
	}

	public static void ComputeEffectiveLightValues(Light3D node, out float baseEnergy, out float authoredRange) =>
		ComputeEffectiveLightValues(node, out _, out baseEnergy, out authoredRange);

	internal static void ComputeEffectiveLightValues(
		Light3D node,
		out float unscaledBaseEnergy,
		out float baseEnergy,
		out float authoredRange)
	{
		float rawIntensity = HasMetaCached(node, RawIntensityMeta, ref _rawIntensitySn)
			? (float)GetMetaCached(node, RawIntensityMeta, ref _rawIntensitySn).AsDouble()
			: DefaultIntensity;
		float rawRange = HasMetaCached(node, RawRangeMeta, ref _rawRangeSn)
			? (float)GetMetaCached(node, RawRangeMeta, ref _rawRangeSn).AsDouble()
			: 8.0f;
		ComputeEffectiveLightValues(
			rawIntensity,
			rawRange,
			Engine_LightZones.IsIndoorLight(node),
			out unscaledBaseEnergy,
			out authoredRange);
		baseEnergy = unscaledBaseEnergy * ComputeBakedGiDynamicEnergyScale(IsStationaryHero(node), Engine_LevelStaticLighting.HasActiveVolume);
	}

	/// <summary>Refreshes all lighting settings and rechecks the active scenario's bake caches.</summary>
	public static void ReloadConfig() => ReloadConfig(reloadBakes: true);

	private static void ReloadConfig(bool reloadBakes)
	{
		_placedScale = null;
		_placedRange = null;
		_buildingInteriorLightScale = null;
		_buildingInteriorReachScale = null;
		_floatingLightSoftness = null;
		_placedShadows = null;
		_placedFade = null;

		Engine_LightShadowBudget.ReloadConfig();
		Engine_BakePackResolver.ReloadConfig();
		Engine_LevelBakedLighting.ReloadConfig();
		Engine_LevelLighting.ReloadConfig();
		Engine_LevelShadowMaps.ReloadConfig();
		Engine_LevelStaticLighting.ReloadConfig();
		if (reloadBakes)
		{
			Engine_LevelShadowPrebuild.OnLightingConfigReloaded();
		}

		RefreshAllLightScales();
		Refii.Models.Engine_ShaderSpecialisation.SettingsChanged();
		Engine_ScreenSpaceAoEffect.SyncEnabledState(Engine_LevelLighting.ShouldRunCustomScreenSpaceAo());
	}

	/// <summary>Copies the live placed lights into <paramref name="into"/>, pruning dead ones.</summary>
	public static void SnapshotLights(List<Light3D> into)
	{
		into.Clear();
		lock (FxRegistry)
		{
			for (int i = FxRegistry.Count - 1; i >= 0; i--)
			{
				if (!GodotObject.IsInstanceValid(FxRegistry[i]))
				{
					FxRegistry.RemoveAt(i);
					LightRegistryGeneration++;
					continue;
				}

				into.Add(FxRegistry[i]);
			}
		}
	}

	private readonly struct FxLightSample
	{
		public readonly Vector3 Position;
		public readonly float Range;
		public readonly float RangeSq;
		public readonly float SurfaceSoftCore;
		public readonly Vector3 ColorTimesEnergy;

		public FxLightSample(Vector3 position, float range, float rangeSq, float surfaceSoftCore, Vector3 colorTimesEnergy)
		{
			Position = position;
			Range = range;
			RangeSq = rangeSq;
			SurfaceSoftCore = surfaceSoftCore;
			ColorTimesEnergy = colorTimesEnergy;
		}
	}

	private static FxLightSample[] _fxLightSamples = new FxLightSample[256];

	private static int _fxLightCacheCount;

	private static ulong _fxLightCacheFrame = ulong.MaxValue;

	public static bool IsBuildingRoomModelPath(string? modelPath) =>
		modelPath is { Length: > 0 } && (
			modelPath.Contains("building", StringComparison.OrdinalIgnoreCase) ||
			modelPath.Contains("interior", StringComparison.OrdinalIgnoreCase) ||
			modelPath.Contains("chamber", StringComparison.OrdinalIgnoreCase));

	public static bool IsExplicitAmbientLightName(string? entityName) =>
		entityName is { Length: > 0 } && (
			entityName.Contains("PlaceableLight", StringComparison.OrdinalIgnoreCase) ||
			entityName.Contains("AmbientLight", StringComparison.OrdinalIgnoreCase) ||
			entityName.Contains("FillLight", StringComparison.OrdinalIgnoreCase));

	public static bool IsPhysicalFixtureNameOrModel(string? entityName, string? modelPath) =>
		(entityName is { Length: > 0 } && (
			entityName.Contains("Lamp", StringComparison.OrdinalIgnoreCase) ||
			entityName.Contains("Lantern", StringComparison.OrdinalIgnoreCase) ||
			entityName.Contains("Torch", StringComparison.OrdinalIgnoreCase) ||
			entityName.Contains("Candle", StringComparison.OrdinalIgnoreCase) ||
			entityName.Contains("Flame", StringComparison.OrdinalIgnoreCase) ||
			entityName.Contains("Fire", StringComparison.OrdinalIgnoreCase) ||
			entityName.Contains("Brazier", StringComparison.OrdinalIgnoreCase) ||
			entityName.Contains("Chandelier", StringComparison.OrdinalIgnoreCase) ||
			entityName.Contains("Sconce", StringComparison.OrdinalIgnoreCase) ||
			entityName.Contains("Streetlight", StringComparison.OrdinalIgnoreCase) ||
			entityName.Contains("Light_Ceiling", StringComparison.OrdinalIgnoreCase) ||
			entityName.Contains("Statue", StringComparison.OrdinalIgnoreCase))) ||
		(modelPath is { Length: > 0 } && (
			modelPath.Contains("Lamp", StringComparison.OrdinalIgnoreCase) ||
			modelPath.Contains("Lantern", StringComparison.OrdinalIgnoreCase) ||
			modelPath.Contains("Torch", StringComparison.OrdinalIgnoreCase) ||
			modelPath.Contains("Candle", StringComparison.OrdinalIgnoreCase) ||
			modelPath.Contains("Flame", StringComparison.OrdinalIgnoreCase) ||
			modelPath.Contains("Fire", StringComparison.OrdinalIgnoreCase) ||
			modelPath.Contains("Brazier", StringComparison.OrdinalIgnoreCase) ||
			modelPath.Contains("Chandelier", StringComparison.OrdinalIgnoreCase) ||
			modelPath.Contains("Sconce", StringComparison.OrdinalIgnoreCase) ||
			modelPath.Contains("Lights_Town", StringComparison.OrdinalIgnoreCase) ||
			modelPath.Contains("Light_Ceiling", StringComparison.OrdinalIgnoreCase) ||
			modelPath.Contains("Statue", StringComparison.OrdinalIgnoreCase)));

	/// <summary>
	/// Determines whether an authored light placement represents an unattached floating ambient volume
	/// (such as <c>PlaceableLight_*</c> mood fills in Wraithmarsh houses and clearings, or room-shell fill
	/// lights) rather than a physical lamp, torch, candle, brazier, or FX-bearing fixture.
	/// </summary>
	public static bool IsFloatingAmbientPlacement(
		bool hasModel,
		bool isBuildingRoomModel,
		bool hasVisualFx,
		bool matchedRigAttachment,
		string? entityName,
		string? modelPath,
		bool isZeroDrawDistance = false,
		bool isSpot = false)
	{
		if (isSpot)
		{
			return false;
		}

		if (hasVisualFx)
		{
			return false;
		}

		if (isZeroDrawDistance)
		{
			return true;
		}

		if (IsExplicitAmbientLightName(entityName))
		{
			return true;
		}

		if (IsPhysicalFixtureNameOrModel(entityName, modelPath))
		{
			return false;
		}

		if (!hasModel || isBuildingRoomModel)
		{
			return true;
		}

		return !matchedRigAttachment;
	}

	public static bool IsFlameDummy(string dummy) =>
		dummy.Length != 0 &&
		(dummy.Contains("Flame", StringComparison.OrdinalIgnoreCase) ||
		 dummy.Contains("Fire", StringComparison.OrdinalIgnoreCase) ||
		 dummy.Contains("Torch", StringComparison.OrdinalIgnoreCase) ||
		 dummy.Contains("Lamp", StringComparison.OrdinalIgnoreCase) ||
		 dummy.Contains("Lantern", StringComparison.OrdinalIgnoreCase) ||
		 dummy.Contains("Brazier", StringComparison.OrdinalIgnoreCase));

	/// <summary>
	/// Aligns a fixture's <c>Prop.Layout.Light</c> dummy height to its flame emitter height when the
	/// light dummy was authored above the suspended lamp/flame (e.g. up on the chandelier chain in
	/// <c>BS_Light_Ceiling.mdl</c> at Y=0.698 vs. the lamp ring at Y=0.394, or inside the top cap of
	/// <c>BS_Lights_Town.mdl</c> at Y=3.397 vs. the globe flame at Y=3.214). Prefers coaxial flames
	/// on the same arm/head so multi-head lampposts do not cross-pull between heads, while falling
	/// back to a centered chandelier ring only when no coaxial flame exists. Leaves floor grates and
	/// campfires (<c>flameY &lt;= 0.35f</c>) untouched.
	/// </summary>
	public static Transform3D AlignLightDummyToFlame(Transform3D lightDummy, IReadOnlyList<Vector3> flameOrigins)
	{
		const float coaxialRadiusSq = 0.30f * 0.30f;
		const float ringRadiusSq = 0.90f * 0.90f;

		bool hasCoaxial = false;
		float bestCoaxialY = float.NegativeInfinity;
		float bestRingY = float.NegativeInfinity;

		for (int i = 0; i < flameOrigins.Count; i++)
		{
			Vector3 flame = flameOrigins[i];
			float fy = flame.Y;
			if (fy <= 0.35f)
			{
				continue;
			}

			float dx = flame.X - lightDummy.Origin.X;
			float dz = flame.Z - lightDummy.Origin.Z;
			float horizSq = (dx * dx) + (dz * dz);

			if (horizSq <= coaxialRadiusSq)
			{
				hasCoaxial = true;
				if (fy < lightDummy.Origin.Y - 0.02f && fy > bestCoaxialY)
				{
					bestCoaxialY = fy;
				}
			}
			else if (!hasCoaxial && horizSq <= ringRadiusSq &&
			         fy < lightDummy.Origin.Y - 0.02f && fy > bestRingY)
			{
				bestRingY = fy;
			}
		}

		float bestFlameY = hasCoaxial ? bestCoaxialY : bestRingY;
		if (float.IsFinite(bestFlameY))
		{
			lightDummy.Origin = new Vector3(lightDummy.Origin.X, bestFlameY, lightDummy.Origin.Z);
		}

		return lightDummy;
	}

	private static bool HasFlameFxAttachment(uint entity, List<GdbView> views)
	{
		List<Engine_LevelFx.FxAttachment> fxList = Engine_LevelFx.HuntFxAttachments(entity, views);
		for (int i = 0; i < fxList.Count; i++)
		{
			if (fxList[i].InitialActive && IsFlameDummy(fxList[i].Dummy))
			{
				return true;
			}
		}

		return false;
	}

	/// <summary>The placements carrying an active light — kept as nodes of their own by the prop builder.</summary>
	public static HashSet<uint> LightBearing(
		GdbView levelView, List<GdbView> supplementalViews, List<GdbPlacement> placements)
	{
		var views = new List<GdbView>(supplementalViews.Count + 1) { levelView };
		views.AddRange(supplementalViews);
		var bearing = new HashSet<uint>();
		foreach (GdbPlacement placement in placements)
		{
			if (Refii.Gdb.Engine_GdbDrawSettings.IsZeroDrawDistance(views, placement.Hash))
			{
				continue;
			}

			if ((TryRead(placement.Hash, views, out LightPlacement light) && light.Active) ||
			    HasFlameFxAttachment(placement.Hash, views))
			{
				bearing.Add(placement.Hash);
			}
		}

		return bearing;
	}

	/// <summary>One resolved static light instance in region-local space, shared by runtime spawning and offline shadow baking.</summary>
	public readonly record struct ResolvedLightInstance(
		uint Entity,
		int Index,
		ulong LightKey,
		LightPlacement Light,
		Transform3D Transform,
		string? EntityName,
		uint[]? MemberEntities = null);

	private readonly record struct SyntheticFlameCandidate(
		uint PlacementHash,
		string? EntityName,
		LightPlacement Light,
		Transform3D Transform);

	/// <summary>Composes the deterministic 64-bit key identifying a placed light by its placement record and attachment dummy index.</summary>
	public static ulong ComposeLightKey(uint entity, int index) =>
		((ulong)entity << 32) | (uint)index;

	/// <summary>Placement records that carry a placed light on their own model, across regions.</summary>
	private static readonly HashSet<uint> HostRecords = new();

	/// <summary>
	/// Whether a placement record hosts a placed light. A guest-driven entity carries the same
	/// record as its static twin, and most town fixtures are drawn as the entity, so the feed
	/// asks this to keep a lantern out of its own lamp's shadow map.
	/// </summary>
	public static bool IsLampHost(uint record)
	{
		lock (HostRecords)
		{
			return HostRecords.Contains(record);
		}
	}

	/// <summary>Captures and clears active region lamp-host records for parking.</summary>
	public static object? ParkHostRecords()
	{
		lock (HostRecords)
		{
			if (HostRecords.Count == 0)
			{
				return null;
			}

			var snap = new HashSet<uint>(HostRecords);
			HostRecords.Clear();
			return snap;
		}
	}

	/// <summary>Restores previously parked lamp-host records.</summary>
	public static void RestoreHostRecords(object? parked)
	{
		if (parked is not HashSet<uint> snap)
		{
			return;
		}

		lock (HostRecords)
		{
			foreach (uint r in snap)
			{
				HostRecords.Add(r);
			}
		}
	}

	/// <summary>Clears region lamp-host and FX-light registries on region unload.</summary>
	public static void ClearHostRecords()
	{
		lock (HostRecords)
		{
			HostRecords.Clear();
		}
		lock (FxRegistry)
		{
			FxRegistry.Clear();
			_fxLightCacheFrame = ulong.MaxValue;
			LightRegistryGeneration++;
		}
	}

	/// <summary>What a guest-driven entity draws on: a lamp host follows <see cref="MarkHosts"/>.</summary>
	public static uint EntityLayersOf(uint record, bool includeDynamicCaster = true) =>
		IsLampHost(record)
			? LampHostLayerMask
			: (includeDynamicCaster ? (1u | EntityCasterLayerMask) : (1u | Refii.Fx.Engine_ModernDecals.StaticDecalReceiverLayerMask));

	/// <summary>Moves the prop nodes of <paramref name="hosts"/> onto <see cref="LampHostLayer"/>.</summary>
	private static void MarkHosts(Node container, HashSet<uint> hosts)
	{
		foreach (Node child in container.GetChildren())
		{
			if (child is GeometryInstance3D instance &&
				instance.HasMeta(Engine_PropStreamer.RecordMeta) &&
				hosts.Contains((uint)instance.GetMeta(Engine_PropStreamer.RecordMeta).AsInt64()))
			{
				// The reflected bit stays: a lamp is part of the world the water shows.
				instance.Layers = LampHostLayerMask | Refii.Level.Engine_ReflectionLayer.Mask;
			}
		}
	}

	/// <summary>How many same-named attachment points to look for before giving up.</summary>
	private const int DummyScanLimit = 8;

	/// <summary>Meta key on a placed light holding the data's own CastShadows flag.</summary>
	public const string AuthoredShadowMeta = "authored_shadow";

	/// <summary>Meta key on a placed omni light holding its volumetric fog scattering scale.</summary>
	public const string VolumetricFogScaleMeta = "volumetric_fog_scale";

	/// <summary>
	/// The render layer a light-bearing prop is moved to, and the one bit every placed light's
	/// ShadowCasterMask leaves out. A fixture must not shadow itself: its light hangs on the
	/// model's own Prop.Layout.Light dummy, inside the housing. The prop is still drawn and lit;
	/// only its shadow into placed lights is gone, and the sun's mask keeps it. Layers 20 and
	/// 21 are the FX passes', 18 the highlight's, 17 the entity casters' and 2 the water's.
	/// </summary>
	public const int LampHostLayer = 19;

	public const uint LampHostLayerMask = 1u << (LampHostLayer - 1);

	private static float? _placedScale;

	private static float? _placedRange;

	private static float? _buildingInteriorLightScale;

	private static float? _buildingInteriorReachScale;

	private static float? _floatingLightSoftness;

	/// <summary>`floating_light_softness`: soft-core volume radius multiplier for unattached floating ambient lights; 1.0 default (0.0 = point source).</summary>
	public static float FloatingLightSoftness
	{
		get
		{
			if (_floatingLightSoftness is null)
			{
				try
				{
					_floatingLightSoftness = Math.Clamp(
						Refii.Core.Engine_RefiiConfig.Float(
							Refii.Core.Engine_RefiiConfig.Read(out _),
							"floating_light_softness", 1.0f),
						0.0f, 3.0f);
				}
				catch (Exception)
				{
					_floatingLightSoftness = 1.0f;
				}
			}

			return _floatingLightSoftness.Value;
		}
	}

	public static bool IsFloatingAmbient(Light3D node) =>
		HasMetaCached(node, FloatingAmbientMeta, ref _floatingAmbientSn) &&
		GetMetaCached(node, FloatingAmbientMeta, ref _floatingAmbientSn).AsBool();

	public static float SurfaceSoftCoreOf(Light3D node) =>
		HasMetaCached(node, SurfaceSoftCoreMeta, ref _surfaceSoftCoreSn)
			? (float)GetMetaCached(node, SurfaceSoftCoreMeta, ref _surfaceSoftCoreSn).AsDouble()
			: 0.0f;

	public static float VolumetricSoftCoreOf(Light3D node) =>
		HasMetaCached(node, VolumetricSoftCoreMeta, ref _volumetricSoftCoreSn)
			? (float)GetMetaCached(node, VolumetricSoftCoreMeta, ref _volumetricSoftCoreSn).AsDouble()
			: 0.0f;

	/// <summary>`building_interior_light_scale`: multiplier on placed light intensity inside town buildings in outdoor levels; 1.0 default.</summary>
	public static float BuildingInteriorLightScale
	{
		get
		{
			if (_buildingInteriorLightScale is null)
			{
				try
				{
					_buildingInteriorLightScale = Math.Clamp(
						Refii.Core.Engine_RefiiConfig.Float(
							Refii.Core.Engine_RefiiConfig.Read(out _),
							"building_interior_light_scale", 1.0f),
						0.0f, 4.0f);
				}
				catch (Exception)
				{
					_buildingInteriorLightScale = 1.0f;
				}
			}

			return _buildingInteriorLightScale.Value;
		}
	}

	/// <summary>`building_interior_reach_scale`: multiplier on placed light reach inside town buildings in outdoor levels; 1.0 default.</summary>
	public static float BuildingInteriorReachScale
	{
		get
		{
			if (_buildingInteriorReachScale is null)
			{
				try
				{
					_buildingInteriorReachScale = Math.Clamp(
						Refii.Core.Engine_RefiiConfig.Float(
							Refii.Core.Engine_RefiiConfig.Read(out _),
							"building_interior_reach_scale", 1.0f),
						0.25f, 4.0f);
				}
				catch (Exception)
				{
					_buildingInteriorReachScale = 1.0f;
				}
			}

			return _buildingInteriorReachScale.Value;
		}
	}

	/// <summary>`placed_light_range`: metres from eye to fixture beyond which fixtures fade and cull; 65.0 default.</summary>
	public static float PlacedLightRange()
	{
		try
		{
			return Math.Clamp(Refii.Core.Engine_RefiiConfig.Float(
				Refii.Core.Engine_RefiiConfig.Read(out _), "placed_light_range", 65.0f), 10.0f, 300.0f);
		}
		catch (Exception)
		{
			return 65.0f;
		}
	}

	public static float PlacedScale
	{
		get
		{
			if (_placedScale is null)
			{
				try
				{
					_placedScale = Math.Clamp(
						Refii.Core.Engine_RefiiConfig.Float(
							Refii.Core.Engine_RefiiConfig.Read(out _),
							"placed_light_scale", 1.0f),
						0.0f, 4.0f);
				}
				catch (Exception)
				{
					_placedScale = 1.0f;
				}
			}

			return _placedScale.Value;
		}
	}

	private static bool? _placedShadows;

	private static bool? _placedFade;

	/// <summary>`placed_light_fade`: whether fixtures fade and cull by distance in the modern model.</summary>
	public static bool PlacedFadeEnabled
	{
		get
		{
			if (_placedFade is null)
			{
				try
				{
					_placedFade = Refii.Core.Engine_RefiiConfig.Bool(
						Refii.Core.Engine_RefiiConfig.Read(out _), "placed_light_fade", true);
				}
				catch (Exception)
				{
					_placedFade = true;
				}
			}

			return _placedFade.Value;
		}
	}

	/// <summary>`placed_shadow_range`: metres from eye to light sphere beyond which shadows fade; 50.0 default.</summary>
	public static float PlacedShadowRange()
	{
		try
		{
			return Math.Clamp(Refii.Core.Engine_RefiiConfig.Float(
				Refii.Core.Engine_RefiiConfig.Read(out _), "placed_shadow_range", 50.0f), 5.0f, 200.0f);
		}
		catch (Exception)
		{
			return 50.0f;
		}
	}

	/// <summary>`baked_light_range`: max metres from the eye for visible baked static lights; 150.0 default.</summary>
	public static float BakedLightRange()
	{
		try
		{
			return Math.Clamp(Refii.Core.Engine_RefiiConfig.Float(
				Refii.Core.Engine_RefiiConfig.Read(out _), "baked_light_range", 150.0f), 20.0f, 500.0f);
		}
		catch (Exception)
		{
			return 150.0f;
		}
	}

	/// <summary>`baked_shadow_range`: max metres from the eye for sampling the static shadow atlas on baked lights; 60.0 default (0 = disabled).</summary>
	public static float BakedShadowRange()
	{
		try
		{
			return Math.Clamp(Refii.Core.Engine_RefiiConfig.Float(
				Refii.Core.Engine_RefiiConfig.Read(out _), "baked_shadow_range", 60.0f), 0.0f, 300.0f);
		}
		catch (Exception)
		{
			return 60.0f;
		}
	}

	/// <summary>
	/// `placed_light_shadows`, ON by default: every fixture competes for one of the
	/// <see cref="Engine_LightShadowBudget.Budget"/> maps. OFF leaves only a spot whose
	/// component states CastShadows, the 360's own set of 83.
	/// </summary>
	public static bool PlacedShadowsEnabled => PlacedShadows;

	/// <summary>
	/// The render layer every guest-driven entity carries beside layer 1, and the only one a
	/// fixture WITHOUT the authored CastShadows flag draws into its map: a character's shadow
	/// under every torch for a handful of draws, where the static world is six passes over
	/// everything in reach. `placed_light_shadows_world` widens the mask to the world.
	/// </summary>
	public const int EntityCasterLayer = 17;

	public const uint EntityCasterLayerMask = 1u << (EntityCasterLayer - 1);

	/// <summary>
	/// Render layer 11: indoor dynamic character shadow-caster stand-in for <see cref="EntityCasterLayerMask"/>.
	/// Paired with <see cref="Engine_LightZones.IndoorMask"/> on indoor character shadow proxies and excluded from
	/// outdoor light cull masks so <c>RendererSceneCull</c> pairs indoor movers with indoor lights (dirtying their
	/// shadow maps on every step) without leaking character shadows through building walls in either direction.
	/// </summary>
	public const int IndoorEntityCasterLayer = 11;

	public const uint IndoorEntityCasterMask = 1u << (IndoorEntityCasterLayer - 1);

	public const string BaseEnergyMeta = "base_energy";

	public const string RuntimeActiveMeta = "refii_runtime_active";

	public const string InitialActiveMeta = "refii_initial_active";

	internal sealed class ClusterActiveState
	{
		public readonly Dictionary<uint, bool> MemberActive = new();

		public bool SetMemberActive(uint memberHash, bool active)
		{
			MemberActive[memberHash] = active;
			foreach (bool memberOn in MemberActive.Values)
			{
				if (memberOn)
				{
					return true;
				}
			}
			return false;
		}
	}

	private readonly record struct RuntimeLightTarget(
		Light3D Node,
		uint MemberRecordHash,
		ClusterActiveState? Cluster);

	private static readonly Dictionary<uint, List<RuntimeLightTarget>> RuntimeLightsByRecord = new();

	private static readonly HostBridge.LightStateChangeEvent[] LightDrainBuffer =
		new HostBridge.LightStateChangeEvent[64];

	/// <summary>Clears the runtime placed-light toggle index across region teardown.</summary>
	public static void ResetRuntimeLightIndex() => RuntimeLightsByRecord.Clear();

	/// <summary>Captures and clears the runtime placed-light index when parking a region.</summary>
	public static object? ParkRuntimeLightIndex()
	{
		if (RuntimeLightsByRecord.Count == 0)
		{
			return null;
		}

		var snap = new Dictionary<uint, List<RuntimeLightTarget>>(RuntimeLightsByRecord.Count);
		foreach ((uint key, List<RuntimeLightTarget> list) in RuntimeLightsByRecord)
		{
			snap[key] = new List<RuntimeLightTarget>(list);
		}

		RuntimeLightsByRecord.Clear();
		return snap;
	}

	/// <summary>Restores a previously parked runtime placed-light index.</summary>
	public static void RestoreRuntimeLightIndex(object? parked)
	{
		RuntimeLightsByRecord.Clear();
		if (parked is Dictionary<uint, List<RuntimeLightTarget>> snap)
		{
			foreach ((uint key, List<RuntimeLightTarget> list) in snap)
			{
				var valid = new List<RuntimeLightTarget>(list.Count);
				for (int i = 0; i < list.Count; i++)
				{
					if (GodotObject.IsInstanceValid(list[i].Node))
					{
						valid.Add(list[i]);
					}
				}

				if (valid.Count > 0)
				{
					RuntimeLightsByRecord[key] = valid;
				}
			}
		}

		LightMetaGeneration++;
	}

	internal static void RegisterRuntimeLightForTest(
		uint recordHash, Light3D node, bool initialActive, uint[]? clusterMembers = null)
	{
		SetMetaCached(node, RuntimeActiveMeta, ref _runtimeActiveSn, initialActive);
		SetMetaCached(node, InitialActiveMeta, ref _initialActiveSn, initialActive);
		if (clusterMembers is { Length: > 1 })
		{
			var state = new ClusterActiveState();
			for (int i = 0; i < clusterMembers.Length; i++)
			{
				uint memberHash = clusterMembers[i];
				state.MemberActive[memberHash] = initialActive;
				AddRuntimeLightTarget(memberHash, new RuntimeLightTarget(node, memberHash, state));
			}
			return;
		}

		AddRuntimeLightTarget(recordHash, new RuntimeLightTarget(node, recordHash, null));
	}

	private static void RegisterRuntimeLightTarget(in ResolvedLightInstance item, Light3D node)
	{
		if (item.MemberEntities is { Length: > 1 } members)
		{
			var state = new ClusterActiveState();
			var seen = new HashSet<uint>();
			for (int i = 0; i < members.Length; i++)
			{
				uint memberHash = members[i];
				state.MemberActive[memberHash] = item.Light.Active;
				if (seen.Add(memberHash))
				{
					AddRuntimeLightTarget(memberHash, new RuntimeLightTarget(node, memberHash, state));
				}
			}
			return;
		}

		if (item.Entity != 0u)
		{
			AddRuntimeLightTarget(item.Entity, new RuntimeLightTarget(node, item.Entity, null));
		}
	}

	private static void AddRuntimeLightTarget(uint recordHash, RuntimeLightTarget target)
	{
		if (recordHash == 0u)
		{
			return;
		}
		if (!RuntimeLightsByRecord.TryGetValue(recordHash, out List<RuntimeLightTarget>? list))
		{
			list = new List<RuntimeLightTarget>(1);
			RuntimeLightsByRecord[recordHash] = list;
		}
		list.Add(target);
	}

	/// <summary>
	/// Bumped only when the set of registered placed lights changes structurally (spawned, removed,
	/// or cleared), separating structural fixture rebuilds from in-place energy/radius updates.
	/// </summary>
	public static int LightRegistryGeneration { get; private set; }

	/// <summary>
	/// Bumped whenever a placed light's stated values change in place — its base energy, its
	/// reach, a scale reload — so a reader caching them per light (the shadow budget) re-reads
	/// once instead of asking every light every pass.
	/// </summary>
	public static int LightMetaGeneration { get; private set; }

	private static readonly object DirtyMetaGate = new();
	private static readonly HashSet<Light3D> DirtyMetaLights = new();

	public static void BumpLightMetaGeneration()
	{
		LightMetaGeneration++;
		lock (DirtyMetaGate)
		{
			DirtyMetaLights.Clear();
		}
	}

	/// <summary>Records a single light whose stated metadata changed so consumers refresh only that light instead of scanning the entire level.</summary>
	public static void MarkLightMetaDirty(Light3D node)
	{
		if (node is null)
		{
			return;
		}
		lock (DirtyMetaGate)
		{
			DirtyMetaLights.Add(node);
		}
	}

	/// <summary>Drains individually dirtied lights into <paramref name="destination"/>.</summary>
	public static void DrainDirtyLightMeta(List<Light3D> destination)
	{
		destination.Clear();
		lock (DirtyMetaGate)
		{
			if (DirtyMetaLights.Count == 0)
			{
				return;
			}
			foreach (Light3D node in DirtyMetaLights)
			{
				destination.Add(node);
			}
			DirtyMetaLights.Clear();
		}
	}

	/// <summary>
	/// Static architecture and rigid props (outdoor Layer 1 + indoor Layer 14), excluding lamp-host
	/// fixtures (<see cref="LampHostLayerMask"/> and <see cref="Engine_LightZones.IndoorLampHostMask"/>)
	/// and dynamic moving character proxies (<see cref="EntityCasterLayerMask"/>).
	/// </summary>
	public const uint StaticCasterMask = 1u | Engine_LightZones.IndoorMask;

	private static bool PlacedShadows
	{
		get
		{
			if (_placedShadows is null)
			{
				try
				{
					_placedShadows = Refii.Core.Engine_RefiiConfig.Bool(
						Refii.Core.Engine_RefiiConfig.Read(out _),
						"placed_light_shadows", true);
				}
				catch (Exception)
				{
					_placedShadows = true;
				}
			}

			return _placedShadows.Value;
		}
	}

	/// <summary>
	/// The shadow filter of every placed light: one source for <see cref="Build"/> and the live
	/// `render` lever. The defaults are Godot 4.7.1's own (light_3d.cpp), so untouched they
	/// change nothing. A NaN bias is the per-type default, omni 0.1 and spot 0.03.
	/// </summary>
	public static float PlacedShadowBlur = 1.0f;

	public static float PlacedShadowBias = float.NaN;

	public static float PlacedShadowNormalBias = 0.8f;

	/// <summary>
	/// Placed lights MUST use <see cref="Light3D.BakeMode.Dynamic"/>, never <see cref="Light3D.BakeMode.Static"/>.
	/// In Godot 4's SDFGI, scrolling a cascade shifts surviving voxels' <c>process_voxels.data[i].light</c>
	/// via <c>PRE_PROCESS_SCROLL</c> and then dispatches <c>DIRECT_LIGHT_MODE_STATIC</c> across ALL solid
	/// voxels in the cascade whenever any static light intersects the newly exposed scroll slab, adding
	/// static light energy into <c>process_voxels.data[i].light</c> repeatedly on every scroll and causing
	/// walls to glow progressively brighter as the player moves back and forth. Dynamic mode keeps
	/// <c>process_voxels</c> read-only and evaluates live light energy (including flicker and zone fades)
	/// directly into <c>light_tex</c> without accumulation.
	/// </summary>
	public const Light3D.BakeMode PlacedLightBakeMode = Light3D.BakeMode.Dynamic;

	private static void ApplyShadowTuning(Light3D node)
	{
		bool softFloating = IsFloatingAmbient(node) && FloatingLightSoftness > 1e-4f;
		node.ShadowBlur = softFloating ? MathF.Max(PlacedShadowBlur, FloatingShadowBlur) : PlacedShadowBlur;
		node.ShadowNormalBias = PlacedShadowNormalBias;
		node.ShadowBias = float.IsNaN(PlacedShadowBias)
			? (node is SpotLight3D ? 0.03f : 0.05f)
			: PlacedShadowBias;
	}

	/// <summary>Writes the tuning to every live placed light. Main thread only.</summary>
	public static void RetuneShadows()
	{
		var lights = new List<Light3D>();
		SnapshotLights(lights);
		foreach (Light3D light in lights)
		{
			ApplyShadowTuning(light);
		}
	}

	private static float ReadFloat(List<GdbView> views, uint record, uint field, float fallback) =>
		Engine_LevelFx.Inherited(views, record, field, GdbFieldType.Float) is { } found &&
		float.IsFinite(found.AsFloat)
			? found.AsFloat
			: fallback;

	private static bool ReadBool(List<GdbView> views, uint record, uint field, bool fallback) =>
		Engine_LevelFx.Inherited(views, record, field, GdbFieldType.Bool) is { } found
			? found.Raw != 0
			: fallback;

	private static string? ReadString(List<GdbView> views, uint record, uint field) =>
		Engine_LevelFx.Inherited(views, record, field, GdbFieldType.String) is { Text.Length: > 0 } found
			? found.Text
			: null;

}
