// SHELL FUR, MODERN: the code shared by the colour shells (fur_shell.gdshader) and the kept depth
// a faded coat draws first (fur_shell_depth.gdshader, FUR_SHELL_DEPTH). One vertex stage, so both
// place every shell texel at the same depth. See fur_shell.gdshader for the contract.
#if !defined(FUR_SHELL_DEPTH) && CURRENT_RENDERER == RENDERER_FORWARD_PLUS
render_mode depth_prepass_alpha;
#endif

#include "res://src/Engine/material/fable_lighting.gdshaderinc"
#include "res://src/Engine/level/environment/fable_atmosphere.gdshaderinc"
#if !defined(FUR_SHELL_DEPTH) && !defined(FABLE_LITE)
#include "res://src/Engine/level/environment/dynamic/dynamic_surface_weather.gdshaderinc"
#endif

uniform sampler2D albedo_tex : hint_default_white, filter_linear_mipmap_anisotropic;
uniform sampler2D normal_tex : hint_normal, filter_linear_mipmap_anisotropic;
uniform sampler2D orm_tex : hint_default_white, filter_linear_mipmap_anisotropic;
uniform bool has_normal = false;
uniform bool has_orm = false;
uniform bool is_pbr = false;
uniform sampler2D fur_coat_tex : hint_default_white, filter_linear_mipmap_anisotropic, repeat_enable;
uniform int fur_layer = 1;
uniform float fur_occlusion = 0.0;
uniform float fur_falloff = 0.35;
uniform int fur_quality_tier = 1;
uniform bool fur_card_mode = false;
#ifndef FUR_SHELL_DEPTH
global uniform int fable_light_debug;
#endif

// Per furred instance, per frame: N, L, and spring displacement.
// `entity_tint` is declared first so its instance uniform slot index (6) matches `standard_material_body.gdshaderinc`.
instance uniform vec4 entity_tint = vec4(1.0);
instance uniform float fur_shells = 16.0;
instance uniform float fur_length = 0.0;
// Pinned at slot 10, clear of unhinted slots 0..8 and `instance_baked_ao` at slot 9.
instance uniform vec3 fur_displacement : instance_index(10) = vec3(0.0);

// Vertex -> Fragment varyings (written ONLY in vertex()).
varying vec4 v_fur_geom;   // xy = root+drift fur UV, z = continuous emerge (h + share - 1.0), w = continuous coat share
varying float v_skin_share;
varying vec3 v_world_normal;
varying vec3 v_strand_view;

#ifndef FUR_SHELL_DEPTH
// Fragment -> Light varyings (written ONLY in fragment()).
varying vec4 v_light_params; // x = fur_share, y = fur_spec, z = combined_ao, w = wetness
varying vec3 v_light_uv;     // xy = clumped fur UV, z = mip LOD
varying vec3 v_strand_frag;
varying vec3 v_trt_tint;
varying vec3 v_scatter_tint;
varying vec3 v_tan_frag;
varying vec3 v_bin_frag;
#endif

void vertex() {
	float h = fur_card_mode
		? (float(fur_layer) / max(fur_shells - 1.0, 1.0))
		: (float(fur_layer) / max(fur_shells, 1.0));
	float share = COLOR.a;
	float emerge = fur_card_mode ? 1.0 : (h + share - 1.0);
	float reach = fur_card_mode
		? (h * fur_length * 0.44 * mix(1.0, 0.52, share))
		: (emerge * fur_length);

	// Signed reach: bare (share == 0) and un-emerged (emerge < 0) shell vertices tuck smoothly
	// underneath the opaque base mesh instead of floating flush over eyes, nose, lips, and ankles.
	vec3 pushed = VERTEX + reach * NORMAL;
	vec3 world_normal = normalize(mat3(MODEL_MATRIX) * NORMAL);

	// Subtle gravity droop + world-space spring lag/bounce on Balanced+, smoothly gated off near
	// bare skin boundaries and thin mouth/lip/belly creases so shells never detach or poke out.
	float bend_mask = fur_card_mode
		? (smoothstep(0.10, 0.65, share) * mix(0.35, 1.0, h))
		: (smoothstep(0.02, 0.25, emerge) * smoothstep(0.18, 0.55, share));
	vec3 model_bend = vec3(0.0);
	if (fur_quality_tier >= 1 && bend_mask > 0.001) {
		vec3 world_bend = vec3(0.0, -0.14, 0.0) * fur_length + fur_displacement;
		float into = min(dot(world_bend, world_normal), 0.0);
		world_bend -= world_normal * into;
		float max_bend = max(reach * 0.45, fur_card_mode ? (fur_length * 0.35) : 1e-5);
		float bend_len = length(world_bend);
		if (bend_len > max_bend) {
			world_bend *= max_bend / bend_len;
		}
		model_bend = inverse(mat3(MODEL_MATRIX)) * world_bend;
		pushed += model_bend * (h * h * bend_mask);
	}

	// Build true 3D hair strand direction from extruded normal + authored .mdl comb drift (CUSTOM0.zw) + bend.
	vec3 safe_tan = dot(TANGENT, TANGENT) > 1e-6
		? normalize(TANGENT)
		: normalize(abs(NORMAL.y) < 0.9 ? cross(NORMAL, vec3(0.0, 1.0, 0.0)) : cross(NORMAL, vec3(1.0, 0.0, 0.0)));
	vec3 safe_bitan = cross(NORMAL, safe_tan);
	vec2 comb_raw = -CUSTOM0.zw * 8.0;
	float comb_len = length(comb_raw);
	vec2 comb_tilt = comb_len > 0.65 ? comb_raw * (0.65 / comb_len) : comb_raw;
	vec3 bend_dir = dot(model_bend, model_bend) > 1e-10 ? normalize(model_bend) * 0.25 : vec3(0.0);
	vec3 strand_model = normalize(NORMAL + (safe_tan * comb_tilt.x + safe_bitan * comb_tilt.y) + bend_dir);

	// xy = root+drift fur UV, z = continuous emerge (h + share - 1.0), w = continuous share (COLOR.a)
	v_fur_geom = vec4(CUSTOM0.xy + CUSTOM0.zw * h, emerge, share);
	float inner = 1.0 - h;
	v_skin_share = fur_card_mode ? 0.0 : (share >= 0.01 ? clamp(inner / share, 0.0, 1.0) : 1.0);
	v_world_normal = world_normal;
	v_strand_view = normalize((MODELVIEW_MATRIX * vec4(strand_model, 0.0)).xyz);
	fable_world = (MODEL_MATRIX * vec4(pushed, 1.0)).xyz;
	VERTEX = pushed;
}

void fragment() {
	// D3D12 / Intel Arc DXIL safety: NEVER wrap `dFdx`/`dFdy` in `IN_SHADOW_PASS` (runtime UBO bit)
	// and NEVER emit `discard;` in Forward+ PASS_MODE_COLOR (`depth_prepass_alpha` tests alpha in
	// MODE_RENDER_DEPTH, while PASS_MODE_COLOR outputs `ALPHA = 0.0`).
	vec2 uv_dx = dFdx(UV);
	vec2 uv_dy = dFdy(UV);
	vec2 fur_uv_dx = dFdx(v_fur_geom.xy);
	vec2 fur_uv_dy = dFdy(v_fur_geom.xy);
#ifndef FUR_SHELL_DEPTH
#if CURRENT_RENDERER == RENDERER_FORWARD_PLUS
	float fable_instance_fade = ALPHA;
	ALPHA = 0.0;
#endif
#endif

	float h = fur_card_mode
		? (float(fur_layer) / max(fur_shells - 1.0, 1.0))
		: (float(fur_layer) / max(fur_shells, 1.0));
	vec2 fur_uv = v_fur_geom.xy;
	float emerge = v_fur_geom.z;
	float share = clamp(v_fur_geom.w, 0.0, 1.0);
	float fur_mip = clamp(0.5 * log2(max(max(dot(fur_uv_dx, fur_uv_dx), dot(fur_uv_dy, fur_uv_dy)) * 65536.0, 1.0)), 0.0, 6.0);

	// Stage 1: Multi-scale tuft clumping + tapered guard-hair cutout evaluated against global shell height `h`.
	// Using global `h` matches how Fable II authored COLOR.a: short-fur edges (eyes/nose/lips/ankles)
	// emerge only on outer shells and sample delicate wispy tips instead of opaque undercoat caps.
	vec4 skin_sample = textureGrad(albedo_tex, UV, uv_dx, uv_dy);
	vec4 coat_macro = textureGrad(fur_coat_tex, fur_uv, fur_uv_dx, fur_uv_dy);
	vec2 clump_dir = coat_macro.gb * 2.0 - 1.0;
	vec2 clumped_uv = fur_uv;
	vec4 coat = coat_macro;
#ifndef FABLE_LITE
	if (fur_quality_tier >= 1) {
		float clump_strength = fur_card_mode
			? (pow(h, 1.25) * 0.024)
			: (pow(h, 1.35) * smoothstep(0.10, 0.45, share) * 0.028);
		clumped_uv = fur_uv + clump_dir * clump_strength;
		coat = textureGrad(fur_coat_tex, clumped_uv, fur_uv_dx, fur_uv_dy);
	}
#endif
	float grazing = 1.0 - abs(dot(NORMAL, VIEW));
	float silhouette_fluff = (grazing * grazing) * 0.09 * (fur_card_mode ? 1.0 : smoothstep(0.16, 0.55, share)) * (1.0 - 0.30 * h);
	float taper = mix(1.0, 1.0 - 0.22 * clamp(fur_falloff, 0.0, 1.0) * h * h, h);
	float emerge_feather = smoothstep(0.0, 0.06, emerge);
	float effective_h = (coat.r * taper + silhouette_fluff) * mix(0.78, 1.0, emerge_feather);
	bool body_discard = (emerge <= 0.001) || (share < 0.01) || (effective_h < h);
	float card_alpha = skin_sample.a;
	float card_strand = mix(0.42, 1.0, coat.r * taper) + silhouette_fluff * 0.85;
	float card_thresh = mix(0.14, 0.84, h);
	bool card_discard = (card_alpha < 0.08) || ((card_alpha * card_strand) < card_thresh);
	bool should_discard = fur_card_mode ? card_discard : body_discard;

	ALBEDO = vec3(0.0);
#ifdef FUR_SHELL_DEPTH
	ALPHA = 0.0;
#else
	EMISSION = vec3(0.0);
	v_light_params = vec4(0.0, 0.0, 1.0, 0.0);
	v_light_uv = vec3(clumped_uv, fur_mip);
	v_strand_frag = normalize(v_strand_view);
	v_trt_tint = vec3(1.0);
	v_scatter_tint = vec3(1.0);
	v_tan_frag = TANGENT;
	v_bin_frag = BINORMAL;

	if (!should_discard) {
		vec3 skin = skin_sample.rgb;
		if (is_pbr) {
			skin = mix(skin / 12.92, pow((skin + vec3(0.055)) / 1.055, vec3(2.4)), step(vec3(0.04045), skin));
		} else {
			skin *= skin;
		}
		vec3 coat_pigment = max(skin * entity_tint.rgb, vec3(0.0));

		// Global-height undercoat AO smoothly attenuated by coat share so short-fur edges around eyes,
		// nose, and ankles match bare skin (1.0) with zero dark mask ring, while deep thick roots retain
		// warm pigment-saturated volumetric depth (strictly unbounded linear HDR).
		float inner = 1.0 - h;
		float occ_strength = fur_card_mode
			? (clamp(fur_occlusion, 0.25, 1.0) * 0.38)
			: (clamp(fur_occlusion, 0.25, 1.0) * 0.54 * smoothstep(0.05, 0.40, share));
		float depth_ao = 1.0 - occ_strength * (inner * inner);
		float coat_ao = depth_ao * mix(0.90, 1.0, coat.a);
		float strand_tone = mix(0.92, 1.08, coat.a) * mix(0.93, 1.06, h);
		vec3 scatter_tint = pow(max(coat_pigment, vec3(1e-4)), vec3(0.75));
		vec3 root_pigment = mix(
			coat_pigment,
			coat_pigment * mix(vec3(1.0), scatter_tint, 0.30),
			inner * (fur_card_mode ? 0.65 : smoothstep(0.15, 0.60, share)));
		vec3 albedo = max(root_pigment * coat_ao * strand_tone, vec3(0.0));

		float fur_share = 1.0 - v_skin_share;
		float fur_spec = coat_ao * fur_share * (fur_card_mode ? mix(0.45, 1.0, smoothstep(0.0, 0.65, h)) : smoothstep(0.12, 0.60, h));

		// Perturb shell normals from the underlying skin normal map (full depth at roots, softened toward tips)
		// so snout, ear, rib, and muscle relief read cleanly through the coat.
		float ndotn = 1.0;
		vec3 mapped_view = NORMAL;
		float normal_depth = mix(1.0, 0.42, fur_share);
		if (has_normal) {
			vec3 nm = textureGrad(normal_tex, UV, uv_dx, uv_dy).rgb;
			NORMAL_MAP = nm;
			NORMAL_MAP_DEPTH = normal_depth;
			vec2 nxy = (nm.xy * 2.0) - 1.0;
			ndotn = sqrt(max(1.0 - dot(nxy, nxy), 0.0));
			vec2 scaled_nxy = nxy * normal_depth;
			float scaled_z = sqrt(max(1.0 - dot(scaled_nxy, scaled_nxy), 0.0));
			mapped_view = normalize(TANGENT * scaled_nxy.x + BINORMAL * scaled_nxy.y + NORMAL * scaled_z);
		}

		vec3 world_normal = normalize(v_world_normal);
		vec3 mapped_world = normalize((INV_VIEW_MATRIX * vec4(mapped_view, 0.0)).xyz);

		// Sculpt per-tuft 3D micro-splay onto the strand direction on High/Ultra, blended gently with anatomical relief.
		vec3 strand_frag = mix(normalize(v_strand_view), mapped_view, 0.30);
#ifndef FABLE_LITE
		if (fur_quality_tier >= 2) {
			vec3 tuft_splay = (TANGENT * clump_dir.x + BINORMAL * clump_dir.y) * ((fur_card_mode ? mix(0.18, 0.32, h) : 0.26 * h) * fur_share);
			strand_frag = normalize(strand_frag + tuft_splay);
		}
#endif
		v_strand_frag = strand_frag;

		float wetness = 0.0;
#ifndef FABLE_LITE
		if (fur_quality_tier >= 2) {
			vec3 w_weights = surface_weights(fable_world, mapped_world);
			wetness = w_weights.x * (1.0 - w_weights.y);
			albedo *= mix(1.0, 0.68, wetness);
			if (w_weights.y > 0.001) {
				float snow_tips = smoothstep(0.45, 0.92, h) * w_weights.y * 0.72;
				albedo = mix(albedo, vec3(0.62, 0.68, 0.76), snow_tips);
			}
		}
#endif

		float micro_ao = 1.0;
		if (has_orm) {
			micro_ao = textureGrad(orm_tex, UV, uv_dx, uv_dy).r;
		} else if (has_normal) {
			micro_ao = mix(1.0, ndotn * ndotn, 0.35 * fable_unified);
		}
#ifdef FABLE_LITE
		float ground_ao = fable_evaluate_prop_baked_ao(1.0, fable_world);
		float combined_ao = fable_apply_ao_strength(micro_ao * ground_ao);
#else
		float ground_ao = fable_evaluate_prop_baked_ao_normal(1.0, fable_world, mapped_world);
		float screen_ao = mix(1.0, fable_sample_screen_ao(SCREEN_UV, CAMERA_VISIBLE_LAYERS), 0.75);
		float combined_ao = fable_combine_ao(micro_ao, ground_ao, screen_ao);
#endif
		v_light_params = vec4(fur_share, fur_spec, combined_ao, wetness);

		// Unbounded pigment-absorption tints for Marschner TRT & deep multiple scattering.
		v_trt_tint = pow(max(coat_pigment, vec3(1e-4)), vec3(0.65));
		v_scatter_tint = scatter_tint;

		// Suppress Godot's default 0.5 dielectric Fresnel sheen across stacked shells so our custom hair light() owns specular.
		SPECULAR = 0.0;
		METALLIC = 0.0;
		ROUGHNESS = 1.0;
		AO = mix(1.0, combined_ao, fable_unified);
		AO_LIGHT_AFFECT = fable_unified * fable_ao_light_affect;

		vec3 amb_ref = normalize(vec3(fable_ambient_ref.x, fable_ambient_ref.z, fable_ambient_ref.y));
		float bend = 0.5 * (dot(world_normal, amb_ref) + 1.0);
		vec3 bent = normalize(mix(world_normal, amb_ref, bend));
		float nb = clamp(dot(bent, mapped_world), 0.0, 1.0);
		vec3 darken = mix(fable_darkening, vec3(1.0), nb * nb);

		vec3 ambient_half = vec3(0.0);
		if (fable_unified <= 0.999) {
			vec3 bake = fable_bake(mapped_world, vec4(1.0), vec2(0.0)) * fable_lightmap_rgb() * darken * micro_ao;
			if (lightmap_colour.w < 3.5) {
				bake = fable_sky_tether(bake);
			}
			ambient_half = bake;
		}
		ALBEDO = max(albedo, vec3(0.0));
		vec3 baked_gi = fable_sample_baked_gi_ao(mapped_world, world_normal, combined_ao);
		vec3 baked_direct_diff = vec3(0.0);
		vec3 baked_direct_spec = vec3(0.0);
		if (fable_unified > 0.5) {
			vec3 fur_view_w = normalize((INV_VIEW_MATRIX * vec4(VIEW, 0.0)).xyz);
			float fur_indoor = fable_ambient_scale < 0.99 ? 1.0 : 0.0;
			fable_sample_baked_direct_lights(
				fable_world, mapped_world, fur_view_w,
				vec3(fur_spec * 0.25), 12.0, combined_ao, fur_indoor,
				baked_direct_diff, baked_direct_spec);
		}
		EMISSION = max(albedo * (fable_ambient_occluded(ambient_half, combined_ao, darken) + baked_gi + baked_direct_diff) + baked_direct_spec, vec3(0.0));

		vec3 fog_t;
		vec3 fog_c;
		if (fable_atmosphere_terms_for(VERTEX, INV_VIEW_MATRIX, true, fog_t, fog_c)) {
			fable_atmosphere_apply(fog_t, fog_c, 1.0, ALBEDO, EMISSION);
		}

		if (fable_light_debug == 1) {
			ALBEDO = vec3(0.0);
		} else if (fable_light_debug == 2) {
			EMISSION = vec3(0.0);
		} else if (fable_light_debug == 3) {
			EMISSION = albedo;
			ALBEDO = vec3(0.0);
		} else if (fable_light_debug == 4) {
			EMISSION = darken;
			ALBEDO = vec3(0.0);
		} else if (fable_light_debug == 5) {
			float m = lightmap_colour.w;
			EMISSION = m > 3.5 ? vec3(0.1, 0.3, 1.0)
				: m > 2.5 ? vec3(0.1, 1.0, 0.1)
				: m > 1.5 ? vec3(1.0, 0.1, 1.0)
				: m > 0.5 ? vec3(1.0, 1.0, 0.1)
				: vec3(1.0, 0.1, 0.1);
			ALBEDO = vec3(0.0);
		} else if (fable_light_debug == 6 || fable_light_debug == 7 || fable_light_debug == 9) {
			EMISSION = vec3(0.0);
			ALBEDO = vec3(1.0);
		} else if (fable_light_debug == 8) {
			EMISSION = (mapped_view * 0.5) + 0.5;
			ALBEDO = vec3(0.0);
		} else if (fable_light_debug == 10) {
			EMISSION = FRONT_FACING ? vec3(0.1, 1.0, 0.1) : vec3(1.0, 0.1, 0.1);
			ALBEDO = vec3(0.0);
		} else if (fable_light_debug == 11) {
			EMISSION = vec3(combined_ao * coat_ao);
			ALBEDO = vec3(0.0);
		}
	}
#endif
#if CURRENT_RENDERER == RENDERER_FORWARD_PLUS
#ifdef FUR_SHELL_DEPTH
	DEPTH = should_discard ? 0.0 : FRAGCOORD.z;
#else
	ALPHA = should_discard ? 0.0 : fable_instance_fade;
#endif
#else
	if (should_discard) {
		discard;
	}
#endif
}

#ifndef FUR_SHELL_DEPTH
void light() {
#if CURRENT_RENDERER == RENDERER_FORWARD_PLUS
	bool has_surface_response = (ALPHA > 0.0) && any(greaterThan(ALBEDO, vec3(0.0)));
#else
	bool has_surface_response = any(greaterThan(ALBEDO, vec3(0.0)));
#endif
	if (has_surface_response) {
		float n_dot_l = dot(NORMAL, LIGHT);
		if (fable_light_debug == 6) {
			if (LIGHT_IS_DIRECTIONAL) {
				DIFFUSE_LIGHT = vec3(clamp(ATTENUATION, 0.0, 1.0));
			}
		} else if (fable_light_debug == 7) {
			if (LIGHT_IS_DIRECTIONAL) {
				DIFFUSE_LIGHT = vec3((n_dot_l * 0.5) + 0.5);
			}
		} else {
			float fur_share = v_light_params.x;
			float fur_spec = v_light_params.y;
			float combined_ao = v_light_params.z;
			float wetness = v_light_params.w;
			float h = fur_card_mode
				? (float(fur_layer) / max(fur_shells - 1.0, 1.0))
				: (float(fur_layer) / max(fur_shells, 1.0));
			float eff_ndotl = fur_card_mode
				? mix(n_dot_l, max(n_dot_l, -n_dot_l * 0.55), 0.65)
				: n_dot_l;

			float gate = clamp(2.0 * eff_ndotl + 0.35, 0.0, 1.0);
			float atten = FABLE_LIGHT_LIVE(gate > 0.0)
				? fable_attenuation_weighted(ATTENUATION, LIGHT_IS_DIRECTIONAL, SPECULAR_AMOUNT, fable_world, max(gate, 0.1))
				  * fable_direct_ao_for_light(combined_ao, LIGHT_IS_DIRECTIONAL)
				: 0.0;
			if (atten > 0.0) {
				// Scene-referred linear HDR physical radiance: NEVER clamped to [0, 1].
				vec3 colour = atten * (LIGHT_COLOR / PI);
#ifdef FABLE_LITE
				float wrapped_nl = clamp((eff_ndotl + 0.30) * (1.0 / 1.30), 0.0, 1.0);
				float fur_diffuse = gate * wrapped_nl * 0.92;
				DIFFUSE_LIGHT += max(colour * mix(clamp(eff_ndotl, 0.0, 1.0), fur_diffuse, fur_share), vec3(0.0));
#else
				vec3 t = normalize(v_strand_frag);
				float t_dot_l = dot(t, LIGHT);
				float sin_tl = sqrt(max(1.0 - t_dot_l * t_dot_l, 0.0));

				// Ultra 1-tap directional tuft self-shadowing (derivative-free textureLod).
				float shadow_tuft = 1.0;
				if (fur_quality_tier >= 3) {
					vec2 light_uv_dir = vec2(dot(LIGHT, v_tan_frag), dot(LIGHT, v_bin_frag));
					vec2 shadow_uv = v_light_uv.xy + light_uv_dir * 0.014;
					float blocker_h = textureLod(fur_coat_tex, shadow_uv, v_light_uv.z).r;
					shadow_tuft = mix(1.0, 0.58, smoothstep(h + 0.02, h + 0.24, blocker_h) * (1.0 - 0.5 * h));
				}

				// Wrapped hair fiber diffuse + pigment-tinted deep multiple scattering + grazing backlit TT rim velvet.
				float wrapped_nl = clamp((eff_ndotl + 0.34) * (1.0 / 1.34), 0.0, 1.0);
				float fiber_diff = wrapped_nl * mix(0.80, 1.08, sin_tl);
				vec3 deep_scatter = v_scatter_tint * clamp((eff_ndotl + 0.55) * 0.64, 0.0, 1.0) * (0.24 * h);

				float n_dot_v = abs(dot(NORMAL, VIEW));
				float back_align = clamp(dot(-LIGHT, VIEW) * 0.5 + 0.5, 0.0, 1.0);
				float rim_velvet = pow(1.0 - n_dot_v, 3.0) * (back_align * back_align)
					* smoothstep(0.18, 0.95, h) * clamp(eff_ndotl + 0.45, 0.0, 1.0) * 0.42;

				DIFFUSE_LIGHT += max(colour * shadow_tuft * (
					mix(clamp(eff_ndotl, 0.0, 1.0), fiber_diff, fur_share)
					+ (deep_scatter + v_scatter_tint * rim_velvet) * fur_share), vec3(0.0));

				if (fable_light_debug != 9) {
					// Marschner Dual-Lobe Anisotropic Hair Specular:
					// Primary R (subtle dielectric cuticle reflection, shifted toward root)
					// Secondary TRT (wider internal pigment-absorbed warm glint, shifted toward tip)
					vec3 h_vec = normalize(LIGHT + VIEW);
					float exp_r = mix(56.0, 96.0, wetness);
					float amp_r = mix(0.042, 0.095, wetness);
					vec3 t_r = normalize(t - NORMAL * 0.14);
					float th_r = dot(t_r, h_vec);
					float sin_th_r = sqrt(max(1.0 - th_r * th_r, 0.0));
					vec3 lobes = vec3(amp_r * pow(sin_th_r, exp_r));

					if (fur_quality_tier >= 1) {
						vec3 t_trt = normalize(t + NORMAL * 0.22);
						float th_trt = dot(t_trt, h_vec);
						float sin_th_trt = sqrt(max(1.0 - th_trt * th_trt, 0.0));
						lobes += v_trt_tint * (0.12 * pow(sin_th_trt, 22.0));
					}

					SPECULAR_LIGHT += max(colour * shadow_tuft * clamp(eff_ndotl + 0.15, 0.0, 1.0)
						* fur_spec * fable_specular_ao(combined_ao) * lobes, vec3(0.0));
				}
#endif
			}
		}
	}
}
#endif