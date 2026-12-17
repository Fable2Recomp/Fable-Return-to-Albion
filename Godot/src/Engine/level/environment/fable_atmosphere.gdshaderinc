// FOG, WHICH IN THIS GAME IS NOT A FOG.
//
// Fable has no depth-fog ramp and no fog colour in the usual sense. A world surface is attenuated
// by the SAME atmosphere the sky dome draws, and what it is attenuated toward is the sky's own
// in-scatter in that direction. `sky_dome.gdshaderinc` is the other half of this; both sample the
// one in-scatter table and both use the theme's Rayleigh and Mie coefficients as the extinction.
//
// The block below is the guest's, from 0263_pshader_standardmaterial_blt1_glt1_mist0 recompiled
// out of Shaders.sbk (byte-identical in landscapematerial 0007 and ocean_water 0057):
//
//     ps   = -g_AtmosphericParameters(3).x - -r1.y;      // d - FoggingStart
//     p0   = r0.x > 0.0;                                  // GATE, and there is NO else branch
//     if (p0) {
//       r1.x   = saturate(dot(-r6.zxy, g_AtmosphericParameters(2).zxy));   // view . sun
//       r2.xyz = tfetch1D(g_Extinction,   (d - FoggingStart) * c67.w).xyz; // T, RGB
//       r1.xyz = tfetch1D(g_InScattering, r1.x).xyz;                       // the sky, RGB
//       r0.x   = saturate(g_AtmosphericParameters(3).z * r0.x);            // close-fog fade
//       r1.xyz = r0.xxx * (Sky - CloseFogColour) + CloseFogColour;
//       colour = colour + Fx * ((1 - T) * Fy * alpha * C - (1 - T) * colour);
//     }
//
// THREE THINGS THAT LOOK LIKE DETAILS AND ARE NOT:
//
//   - The gate is FoggingStart, not the near distance. Below it there is no fog term at all, and
//     the guest goes further and clears pixel-shader bool b4 for any object whose distance plus
//     radius falls short of it (sub_822109B0, 0x82210ABC).
//   - The distance is RADIAL, `length(worldPos - eyePos)`, recovered in the pixel shader from
//     g_EyePosition. Not a Z depth. Godot's view-space VERTEX gives it for free.
//   - CloseFogColour is a NEAR-FIELD tint only. It fades into the sky's in-scatter over
//     CloseFogMaxDistance, so it governs the first few dozen metres and nothing beyond.
//
// The transmittance is per channel, and that is the whole look: betaRayleigh differs by about
// 3.5x between red and blue, so distance eats blue first. A scalar fog factor cannot produce it.
//
// What is not here, and where it went instead. The guest has a second, independent system on the
// same surfaces — a ground mist slab, height-field integrated with a real Beer-Lambert term, the
// `mist1` half of every shader permutation. It stacks on top of this and is deliberately NOT in
// this file: the authored volumes are emitted as Godot `FogVolume`s and lit by Godot's volumetric
// fog (`Engine_LevelScene`), which is the half of the atmosphere a real participating medium
// models better than a per-surface term can — it takes light from the fixtures standing in it.
// The level-wide `VolumetricFogDensity` goes to ZERO there, because Godot's default 0.05 fills
// every cubic metre once the effect is on.
//
// That conversion is PARTIAL. `MistVolume` parses Falloff, Reciprocal, ScrollU/V, GenScalar1/2
// and PackedX/Y; only the box, Density and Colour reach the `FogMaterial`. Falloff and Reciprocal
// are printed by the `[mist]` line and read nowhere else — Godot's `FogMaterial.HeightFalloff`
// and `EdgeFade` are the obvious homes and nothing has checked whether they mean the same thing.

// The atmosphere is one thing for the whole region, and it reaches thousands of materials, so it
// is published once per frame as global uniforms rather than set per material. Engine_SkyEnvironment
// writes them; project.godot declares them.
global uniform sampler2D atmos_inscatter;

/// betaRayleigh + betaMie. The sum is what the guest's LUT baker exponentiates — it loads both
/// registers of the atmospheric block and adds them per channel before the exp (0x821FE260).
global uniform vec3 atmos_beta;

/// The direction to the sun, in the same axes `sky_dome.gdshaderinc` takes its ray in.
global uniform vec3 atmos_sun;

/// Sky dome Rayleigh and Mie extinction coefficients (published by Engine_SkyEnvironment),
/// used in Modern outdoor mode so atmospheric in-scatter matches the sky dome's elevation curve.
global uniform vec3 fable_sky_beta_rayleigh;
global uniform vec3 fable_sky_beta_mie;

/// The theme's CloseFogColour, raw. The guest forces its w to zero and never uses it.
global uniform vec3 atmos_close_fog;

/// x: FoggingStart. y: how far the curve is defined for past it. z: 1 / CloseFogMaxDistance.
/// w: the dome exposure, which the fog shares so that the world meets the horizon without a seam.
global uniform vec4 atmos_range;

/// The solved power law: x = optical depth at the far control point, y = 1 / far range, z = the
/// exponent. See Engine_SkyAtmosphere.SolveFogCurve for where the three come from.
global uniform vec3 atmos_curve;

/// Whether the region's theme states a Fogging record at all.
global uniform bool atmos_fog_on;

// Endpoint values are copied from the same atmosphere update as beta/curve. Readiness is
// cleared before those globals change, and enabled only after all five endpoint writes.
// Unsupported curves and the diagnostic switch retain the original shader calculations.
global uniform bool fable_near_fog_precompute;
global uniform bool atmos_near_ready;
global uniform vec3 atmos_near_t0;
global uniform vec3 atmos_near_t1;
global uniform vec3 atmos_near_t2;
global uniform vec3 atmos_near_t3;
global uniform vec3 atmos_near_t4;

/// The remaster's INTERIOR FOG SCALE (`interior_fog_scale`): 1.0 where the level has a sky,
/// the cvar where it has none. Scales optical depth in the Beer-Lambert exponent so values > 1.0
/// physically thicken the fog without clamping or inverting transmittance.
global uniform float fable_interior_fog = 1.0;

/// View-space Z depth (`VolumetricFogLength`, e.g. 128.0m) up to which Godot's built-in 3D
/// Volumetric Fog integrates near-to-mid-field atmosphere in Modern mode; 0.0 when disabled or
/// in Classic mode.
global uniform float fable_volumetric_fog_end = 0.0;

/// The guest's `g_AtmosphericFactors` — x scales the whole fog blend, y scales the fog colour.
///
/// These are the only two components of that constant any shipped shader reads, and they are the
/// one part of the guest's fog line whose CPU source we have not found: the value reaches pixel
/// register c28 through a numeric binding id, and the id-to-register map lives in the shader bank
/// rather than in the executable. Until that is pinned, x is a HOST SETTING occupying a slot the
/// guest owns — see Engine_SkyAtmosphere.FogBlendFactor. It is not a fudge factor bolted onto the
/// side of the model; it is the guest's own damping term with a value we do not yet know.
global uniform vec2 atmos_factors;

// Explicit globals avoid a dynamically indexed uniform array on Mobile. The near branch
// supplies only indices zero through four, including the endpoint at the far transition.
vec3 fable_atmosphere_near_knot(int index) {
	if (index == 0) { return atmos_near_t0; }
	if (index == 1) { return atmos_near_t1; }
	if (index == 2) { return atmos_near_t2; }
	if (index == 3) { return atmos_near_t3; }
	return atmos_near_t4;
}

#ifdef FABLE_LITE_FOG_TABLE
/// The transmittance against the distance past FoggingStart, per channel, before the volumetric
/// cancel's clamp: texel j holds the curve at dl = j * FABLE_FOG_TABLE_STEP, with near knots,
/// fog scale and volumetric cancel folded in.
global uniform sampler2D atmos_extinction;
/// Texels per knot (7.8125) and the table's width, 256 knots and the end texel.
const float FABLE_FOG_TABLE_PER_KNOT = 4.0;
const float FABLE_FOG_TABLE_TEXELS = 1025.0;
#endif

/// The two terms of the guest's line for this fragment. False when it takes no fog at all.
///
/// `view_vertex` is the fragment's VIEW-space position, so its length is already the guest's
/// radial distance and no world transform is needed to recover it.
///
/// `close_fog` false is the TREE line: the tree vertex shader (blob 0536 1379-1411) takes the
/// in-scatter table times the additive factor and never reads the close-fog colour.
///
/// Lean maths (always on): one inverse square root gives both radial distance and unit view
/// direction; `atmos_sun` is published unit length (`Engine_SkyFrame.Normalise`) and rotated into
/// view space via `vec3(atmos_sun.x, atmos_sun.z, atmos_sun.y) * mat3(inv_view)`; `atmos_inscatter`
/// is 64 texels wide (`half_texel = 0.5 / 64.0`); `atmos_factors` are constant 1.0.
bool fable_atmosphere_terms_ex(
		vec3 view_vertex,
		mat4 inv_view,
		bool close_fog_blend,
		bool cancel_volumetric_froxels,
		out vec3 transmittance,
		out vec3 fog_colour) {
	transmittance = vec3(1.0);
	fog_colour = vec3(0.0);

	if (!atmos_fog_on) {
		return false;
	}

	float radial_sq = dot(view_vertex, view_vertex);
	float inv_radial = inversesqrt(max(radial_sq, 1e-12));
	float radial_dist = radial_sq * inv_radial;
	float d = radial_dist - atmos_range.x;
	if (d <= 0.0) {
		return false;
	}

#if defined(FABLE_LITE) && defined(FABLE_LITE_FOG_UNIT_SCALE)
	const float fog_scale = 1.0;
#else
	float fog_scale = fable_interior_fog;
	if (fog_scale <= 0.0) {
		return false;
	}
#endif

	const float knot = 7.8125;

	// Rotate atmos_sun into view space via vec * mat3(inv_view). atmos_sun is already
	// published in Godot-mirrored dome axes (g.x, g.z, g.y) by Engine_SkyFrame.ToDome,
	// matching sky.gdshader and water.gdshader with NO second X flip.
	vec3 sun_view = vec3(atmos_sun.x, atmos_sun.z, atmos_sun.y) * mat3(inv_view);
	float sun_dot = dot(sun_view, view_vertex) * inv_radial;
	// Clamped to the edge texel centres (LutWidth = 64): a global sampler takes no hint and Godot's
	// default REPEATS. Explicit textureLod avoids implicit derivatives under non-uniform quad flow.
	const float half_texel = 0.5 / 64.0;
	vec3 sky = textureLod(atmos_inscatter,
		vec2(clamp(sun_dot, half_texel, 1.0 - half_texel), 0.5), 0.0).rgb;

	// Modern outdoor sky-matched extinction (atmos_range.w > 0.0; 0.0 in Classic/Fable and sky-less caves).
	float aerial_strength = atmos_range.w;
	float world_y = 0.0;
	if (aerial_strength > 0.0) {
		world_y = (mat3(inv_view) * view_vertex).y * inv_radial;
		float up = max(abs(world_y), 0.0001);
		float h_sky = exp2(log2(up) * 0.2);
		float k_sky = 1900.0 * (1.05 - h_sky);
		vec3 sky_tau = (fable_sky_beta_rayleigh * mix(k_sky, 150.0, h_sky))
			+ (fable_sky_beta_mie * mix(k_sky, 100.0, h_sky));
		sky *= (vec3(1.0) - exp2(-sky_tau * 1.442695));
		float zenith_t = smoothstep(0.05, 0.75, clamp(world_y, 0.0, 1.0));
		float sky_lum = dot(sky, vec3(0.2125, 0.7154, 0.0721));
		sky = max(vec3(sky_lum) + ((sky - vec3(sky_lum)) * mix(1.0, 1.22, zenith_t)), vec3(0.0));
	}

	vec3 raw;
#if defined(FABLE_LITE_FOG_TABLE)
	// Texel j's centre is dl = j * step with dl = d - knot / 2, so the coordinate is linear in d.
	float texel = (d * (FABLE_FOG_TABLE_PER_KNOT / knot)) + (0.5 - (0.5 * FABLE_FOG_TABLE_PER_KNOT));
	float u = clamp(texel, 0.5, FABLE_FOG_TABLE_TEXELS - 0.5) * (1.0 / FABLE_FOG_TABLE_TEXELS);
	raw = min(textureLod(atmos_extinction, vec2(u, 0.5), 0.0).rgb, vec3(1.0));
#else
	float dl = max(d - (0.5 * knot), 0.0);

	// CLAMPED IN DISTANCE, NOT IN THE RATIO, AND HALF A KNOT LATE, as the guest reads its table.
#ifdef FABLE_LITE
	if (dl < knot * 4.0 && atmos_near_ready) {
#else
	if (dl < knot * 4.0 && fable_near_fog_precompute && atmos_near_ready) {
#endif
		float below = floor(dl / knot) * knot;
		int index = int(floor(dl / knot));
		raw = mix(fable_atmosphere_near_knot(index), fable_atmosphere_near_knot(index + 1), (dl - below) / knot);
		if (abs(fog_scale - 1.0) > 1e-4) {
			raw = pow(max(raw, vec3(1e-6)), vec3(fog_scale));
		}
	} else {
		float t = min(dl, atmos_range.y) * atmos_curve.y;
		float optical_depth = atmos_curve.x * pow(max(t, 0.0), atmos_curve.z) * fog_scale;
		raw = exp(-atmos_beta * optical_depth);
#ifndef FABLE_LITE
		if (dl < knot * 4.0) {
			// Interpolated as the LUT is: in transmittance, between the knots either side.
			float below = floor(dl / knot) * knot;
			float depth_below = atmos_curve.x * pow(min(below, atmos_range.y) * atmos_curve.y, atmos_curve.z) * fog_scale;
			float depth_above = atmos_curve.x * pow(min(below + knot, atmos_range.y) * atmos_curve.y, atmos_curve.z) * fog_scale;
			raw = mix(exp(-atmos_beta * depth_below), exp(-atmos_beta * depth_above), (dl - below) / knot);
		}
#endif
	}

	// Subtract uniform 3D volumetric froxel optical depth on surfaces that receive froxel fog.
#if !defined(FABLE_LITE) || !defined(FABLE_LITE_FOG_NO_VOLUMETRIC_CANCEL)
	if (cancel_volumetric_froxels && fable_volumetric_fog_end > 0.0) {
		float vol_dist = clamp(radial_dist, 0.0, 128.0);
		raw = min(raw * exp(fable_volumetric_fog_end * vol_dist), vec3(1.0));
	}
#else
	bool unused_cancel = cancel_volumetric_froxels;
	if (unused_cancel) {}
#endif
#endif

	vec3 base_fog_c = close_fog_blend ? mix(atmos_close_fog, sky, clamp(d * atmos_range.z, 0.0, 1.0)) : sky;
	if (aerial_strength > 0.0 && cancel_volumetric_froxels && radial_dist > 150.0) {
		float far_t = smoothstep(150.0, 700.0, radial_dist) * aerial_strength;
		float sun_elev = clamp(atmos_sun.z, -1.0, 1.0);
		float day_factor = smoothstep(-0.10, 0.22, sun_elev);
		float low_sun = (1.0 - smoothstep(0.05, 0.42, sun_elev)) * smoothstep(-0.22, -0.02, sun_elev);
		float backlit = smoothstep(0.15, 0.88, sun_dot);

		float base_veil = mix(0.45, 0.68, day_factor);
		float backlit_drop = mix(0.22, 0.48, low_sun) * backlit;
		float horizon_soft = mix(1.0, 1.18, 1.0 - smoothstep(0.0, 0.14, abs(world_y)));
		float target_veil = clamp(base_veil * (1.0 - backlit_drop) * horizon_soft, 0.26, 0.82);
		float veil_scale = mix(1.0, target_veil, far_t);

		float target_surf = mix(0.32, 0.55, day_factor) * (1.0 - (0.30 * low_sun));
		float surface_atten = mix(1.0, target_surf, far_t);

		vec3 t_eff = raw * surface_atten;
		vec3 in_scatter = (vec3(1.0) - raw) * (base_fog_c * veil_scale);
		transmittance = t_eff;
		fog_colour = in_scatter / max(vec3(1.0) - t_eff, vec3(1e-4));
	} else {
		transmittance = raw;
		fog_colour = base_fog_c;
	}
	return true;
}

bool fable_atmosphere_terms_for(
		vec3 view_vertex,
		mat4 inv_view,
		bool close_fog_blend,
		out vec3 transmittance,
		out vec3 fog_colour) {
	return fable_atmosphere_terms_ex(view_vertex, inv_view, close_fog_blend, true, transmittance, fog_colour);
}

bool fable_atmosphere_terms(
		vec3 view_vertex,
		mat4 inv_view,
		out vec3 transmittance,
		out vec3 fog_colour) {
	return fable_atmosphere_terms_for(view_vertex, inv_view, true, transmittance, fog_colour);
}

bool fable_atmosphere_terms_uncompensated(
		vec3 view_vertex,
		mat4 inv_view,
		out vec3 transmittance,
		out vec3 fog_colour) {
	return fable_atmosphere_terms_ex(view_vertex, inv_view, true, false, transmittance, fog_colour);
}

/// Applies those terms as the guest's `colour*T + (1-T)*C*alpha`.
///
/// SPLIT ACROSS ALBEDO AND EMISSION, because Godot gives a spatial shader no hook after lighting.
/// Every lit term is proportional to ALBEDO — Godot multiplies DIFFUSE_LIGHT by it after `light()`
/// returns — so scaling ALBEDO scales the lit result, and EMISSION carries both the scaled bake
/// and the in-scatter that replaces what the extinction removed.
///
/// A SPECULAR LOBE IS NOT PROPORTIONAL TO ALBEDO and so is not covered by this; each caller that
/// has one attenuates its own specular tint by the same transmittance. Doing it here instead
/// would mean this function knowing which of three different specular arrangements the caller
/// uses.
///
/// `alpha` is the diffuse map's alpha, which the guest folds into the in-scatter
/// (`r1.w = g_AtmosphericFactors.y * r3.x`) and which is 1 on every opaque surface.
void fable_atmosphere_apply(
		vec3 transmittance,
		vec3 fog_colour,
		float alpha,
		inout vec3 albedo,
		inout vec3 emission) {
	if (atmos_range.w > 0.0) {
		float atm_depth = clamp(1.0 - dot(transmittance, vec3(0.2125, 0.7154, 0.0721)), 0.0, 1.0);
		float desat = smoothstep(0.32, 0.78, atm_depth) * 0.72 * atmos_range.w;
		float alb_lum = dot(albedo, vec3(0.2125, 0.7154, 0.0721));
		float em_lum = dot(emission, vec3(0.2125, 0.7154, 0.0721));
		albedo = mix(albedo, vec3(alb_lum), desat);
		emission = mix(emission, vec3(em_lum), desat);
	}
	albedo *= transmittance;
	emission = (emission * transmittance) + ((vec3(1.0) - transmittance) * fog_colour * alpha);
}
