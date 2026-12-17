#[compute]
#version 450

// Scene-referred RGBA16F volumetric light-shaft raymarch pass (Engine_PostFxEffect).
//
// Evaluates dynamic omni/spot/synthetic-flame volumetric scattering at half resolution with:
//   1. Conservative 2x2 hardware depth stopping (`t_scene`) so solid walls never bleed indoor light.
//   2. 8x8 workgroup tile light culling (instant early-out when 0 lights intersect the tile).
//   3. Unified 16-step IGN-jittered raymarch across the union light chord [t_enter, t_exit].
//   4. Hybrid occlusion: 512x512 octahedral static shadow atlas (`fable_static_shadow_atlas`
//      Texture2DArray) * analytic moving character capsules (`V = V_static * V_dynamic`).
//   5. Exact `Engine_ModernMist` 2-octave procedural gradient noise inside ground mist volumes.
//   6. Half-res RGBA16F temporal reprojection with depth-disocclusion & variance clamping.

layout(local_size_x = 8, local_size_y = 8, local_size_z = 1) in;

layout(set = 0, binding = 0) uniform sampler2D depth_tex;
layout(set = 0, binding = 1) uniform sampler2DArray shadow_atlas_tex;
layout(set = 0, binding = 2) uniform sampler2D prev_shaft_tex;
layout(set = 0, binding = 3) uniform sampler2D prev_half_depth_tex;
layout(rgba16f, set = 0, binding = 4) uniform restrict writeonly image2D curr_shaft_img;
layout(r16f, set = 0, binding = 5) uniform restrict writeonly image2D curr_half_depth_img;

layout(set = 0, binding = 6, std430) restrict readonly buffer ShaftBuffer {
	vec4 entries[];
} buf;
layout(set = 0, binding = 7) uniform sampler2D mist_noise_tex;

layout(push_constant, std430) uniform Push {
	ivec2 half_size;
	ivec2 full_size;
	int light_count;
	int mist_count;
	int capsule_count;
	int frame_index;
	float shaft_scale;
	int ray_steps;
	float temporal_static_alpha;
	float temporal_dyn_alpha;
	float shadow_softness;
	float mist_amb_r;
	float mist_amb_g;
	float mist_amb_b;
} push;

const int BASE_LIGHTS = 10;
const int LIGHT_STRIDE = 5;
const int BASE_MISTS = 330;
const int MIST_STRIDE = 4;
const int BASE_CAPSULES = 394;
const int CAPSULE_STRIDE = 2;

const float MAX_RAY_DIST = 80.0;
const float INV_FOUR_PI = 0.07957747154;

shared uint s_tile_max_dist_mm;
shared uint s_tile_light_mask_lo;
shared uint s_tile_light_mask_hi;
shared uint s_tile_mist_mask;

float linear_depth(float raw_z, vec4 terms) {
	float vz = terms.x * raw_z + terms.y;
	float vw = terms.z * raw_z + terms.w;
	float sw = abs(vw) > 1e-6 ? vw : 1e-6;
	float d = -vz / sw;
	return (d > 0.0 && d < 100000.0) ? d : MAX_RAY_DIST;
}

vec2 octahedral_uv(vec3 dir) {
	vec3 n = dir / max(abs(dir.x) + abs(dir.y) + abs(dir.z), 1e-6);
	vec2 oct = n.z >= 0.0
		? n.xy
		: (1.0 - abs(n.yx)) * vec2(n.x >= 0.0 ? 1.0 : -1.0, n.y >= 0.0 ? 1.0 : -1.0);
	return oct * 0.5 + 0.5;
}

float henyey_greenstein(float cos_theta, float g) {
	float g2 = g * g;
	float denom = max(1.0 + g2 - 2.0 * g * cos_theta, 1e-4);
	float hg = (1.0 - g2) / (denom * sqrt(denom));
	// Dual-lobe blend with isotropic scattering (normalized over 4*PI) so both side-viewed
	// window/pillar shafts and forward-viewed god-rays read clearly in scene-referred HDR.
	return INV_FOUR_PI * mix(1.0, hg, 0.64);
}

float eval_mist_density_texel(vec3 world_pos, vec4 bmin, vec4 bmax, vec4 scale_off, float flatten) {
	vec2 guest_xz = vec2(-world_pos.x, world_pos.z);
	vec2 p = guest_xz * scale_off.xy + scale_off.zw;
	float n = textureLod(mist_noise_tex, p * (1.0 / 16.0), 0.0).r;
	float texel = flatten + (1.0 - flatten) * clamp(n, 0.0, 1.0);
	vec3 uvw = clamp((world_pos - bmin.xyz) / max(bmax.xyz - bmin.xyz, vec3(1e-3)), vec3(0.0), vec3(1.0));
	vec3 wall_d = min(uvw, vec3(1.0) - uvw);
	float box_feather = smoothstep(0.0, 0.14, min(wall_d.x, wall_d.z))
		* smoothstep(0.0, 0.22, 1.0 - uvw.y)
		* smoothstep(0.0, 0.06, uvw.y);
	return bmin.w * texel * box_feather;
}

void eval_local_medium_mist(
		vec3 world_pos,
		uint mist_mask,
		inout vec3 sigma_s,
		inout float mist_extra_ext) {
	while (mist_mask != 0u) {
		int m = findLSB(mist_mask);
		mist_mask &= (mist_mask - 1u);
		int idx = BASE_MISTS + m * MIST_STRIDE;
		vec4 bmin = buf.entries[idx];
		vec4 bmax = buf.entries[idx + 1];
		if (any(lessThan(world_pos, bmin.xyz)) || any(greaterThan(world_pos, bmax.xyz))) {
			continue;
		}

		vec3 albedo = buf.entries[idx + 2].xyz;
		vec4 scale_off = buf.entries[idx + 3];
		float ext = eval_mist_density_texel(world_pos, bmin, bmax, scale_off, bmax.w);
		sigma_s += albedo * (ext * 0.45);
		mist_extra_ext += ext * 0.35;
	}
}

float segment_segment_dist_sq(vec3 p1, vec3 d1, vec3 p2, vec3 q2) {
	vec3 d2 = q2 - p2;
	vec3 r = p1 - p2;
	float a = dot(d1, d1);
	float e = dot(d2, d2);
	float f = dot(d2, r);
	float s = 0.0;
	float t = 0.0;

	if (a <= 1e-6 && e <= 1e-6) {
		return dot(r, r);
	}
	if (a <= 1e-6) {
		t = clamp(f / e, 0.0, 1.0);
	} else {
		float c = dot(d1, r);
		if (e <= 1e-6) {
			s = clamp(-c / a, 0.0, 1.0);
		} else {
			float b = dot(d1, d2);
			float denom = a * e - b * b;
			if (denom != 0.0) {
				s = clamp((b * f - c * e) / denom, 0.0, 1.0);
			}
			t = (b * s + f) / e;
			if (t < 0.0) {
				t = 0.0;
				s = clamp(-c / a, 0.0, 1.0);
			} else if (t > 1.0) {
				t = 1.0;
				s = clamp((b - c) / a, 0.0, 1.0);
			}
		}
	}
	// Avoid self-occluding right at the light origin (s < 0.05).
	if (s < 0.05) {
		return 1e10;
	}
	vec3 closest_diff = r + d1 * s - d2 * t;
	return dot(closest_diff, closest_diff);
}

float point_segment_dist_sq(vec3 p, vec3 a, vec3 ab, float ab_len2) {
	if (ab_len2 <= 1e-6) {
		vec3 d = p - a;
		return dot(d, d);
	}
	float u = clamp(dot(p - a, ab) / ab_len2, 0.0, 1.0);
	vec3 diff = p - (a + ab * u);
	return dot(diff, diff);
}

uint filter_chord_capsule_mask(vec3 light_pos, vec3 chord_mid, float chord_half_len, uint mask) {
	vec3 lc = chord_mid - light_pos;
	float lc_len2 = dot(lc, lc);
	uint kept = 0u;
	while (mask != 0u) {
		int c = findLSB(mask);
		mask &= (mask - 1u);
		int idx = BASE_CAPSULES + c * CAPSULE_STRIDE;
		vec4 cap_a = buf.entries[idx];
		vec4 cap_b = buf.entries[idx + 1];
		vec3 cap_mid = 0.5 * (cap_a.xyz + cap_b.xyz);
		vec3 cap_half = cap_b.xyz - cap_mid;
		float cap_rad = sqrt(dot(cap_half, cap_half)) + cap_a.w + cap_b.w;
		float bound_r = chord_half_len + cap_rad;
		if (point_segment_dist_sq(cap_mid, light_pos, lc, lc_len2) <= bound_r * bound_r) {
			kept |= (1u << uint(c));
		}
	}
	return kept;
}

float eval_dynamic_capsules(vec3 light_pos, vec3 light_to_sample, uint mask) {
	float vis = 1.0;
	while (mask != 0u) {
		int c = findLSB(mask);
		mask &= (mask - 1u);
		int idx = BASE_CAPSULES + c * CAPSULE_STRIDE;
		vec4 cap_a = buf.entries[idx];
		vec4 cap_b = buf.entries[idx + 1];
		if (dot(light_to_sample, cap_a.xyz - light_pos) < 0.0 &&
		    dot(light_to_sample, cap_b.xyz - light_pos) < 0.0) {
			continue;
		}
		float outer_r = cap_a.w + cap_b.w;
		float d2 = segment_segment_dist_sq(light_pos, light_to_sample, cap_a.xyz, cap_b.xyz);
		if (d2 >= outer_r * outer_r) {
			continue;
		}
		float dist = sqrt(max(d2, 0.0));
		vis *= smoothstep(cap_a.w * 0.65, outer_r, dist);
		if (vis <= 1e-3) {
			return 0.0;
		}
	}
	return vis;
}

float sample_static_shadow(
		vec3 light_to_world,
		float d,
		vec4 atlas_rect,
		float node_range,
		float indoor_from_outside,
		float inv_atlas_size,
		float shadow_softness) {
	if (atlas_rect.z <= 0.0 || d <= 1e-4) {
		return indoor_from_outside > 0.5 ? 0.0 : 1.0;
	}

	float d_receiver = indoor_from_outside > 0.5
		? (d + 0.10)
		: (d - max(0.03, d * shadow_softness));

	vec2 tile_uv = octahedral_uv(light_to_world);
	// Clamp slightly inside the octahedral tile border to prevent adjacent-tile bleed.
	float border = 1.5 * inv_atlas_size;
	vec2 uv = atlas_rect.xy + clamp(tile_uv * atlas_rect.z, vec2(border), vec2(max(atlas_rect.z - border, border)));

	float d0 = textureLod(shadow_atlas_tex, vec3(uv, atlas_rect.w), 0.0).r;
	float transition = max(0.04, d * shadow_softness);
	float vis = smoothstep(d_receiver - transition, d_receiver, d0);
	if (indoor_from_outside > 0.5) {
		float wall_cutoff = max(node_range * 0.60, 3.2);
		vis *= smoothstep(wall_cutoff, wall_cutoff + 1.2, d0);
	}
	return vis;
}

void main() {
	uint local_idx = gl_LocalInvocationIndex;
	ivec2 coord = ivec2(gl_GlobalInvocationID.xy);
	bool in_bounds = coord.x < push.half_size.x && coord.y < push.half_size.y;

	if (local_idx == 0u) {
		s_tile_max_dist_mm = 0u;
		s_tile_light_mask_lo = 0u;
		s_tile_light_mask_hi = 0u;
		s_tile_mist_mask = 0u;
	}
	barrier();

	vec4 cam_origin_fog = buf.entries[0];
	vec4 cam_fwd_px = buf.entries[1];
	vec4 cam_right_py = buf.entries[2];
	vec4 cam_up_ext = buf.entries[3];
	vec4 med_scat_aniso = buf.entries[4];
	vec4 depth_terms = buf.entries[9];

	vec3 cam_origin = cam_origin_fog.xyz;
	vec3 cam_fwd = cam_fwd_px.xyz;
	vec3 cam_right = cam_right_py.xyz;
	vec3 cam_up = cam_up_ext.xyz;
	float px = max(cam_fwd_px.w, 1e-5);
	float py = max(cam_right_py.w, 1e-5);

	vec2 uv = (vec2(min(coord, push.half_size - ivec2(1))) + 0.5) / vec2(push.half_size);
	float ndc_x = (2.0 * uv.x - 1.0) / px;
	float ndc_y = (1.0 - 2.0 * uv.y) / py;
	vec3 ray_unnorm = cam_fwd + ndc_x * cam_right + ndc_y * cam_up;
	float ray_len = length(ray_unnorm);
	vec3 ray_dir = ray_unnorm / max(ray_len, 1e-6);

	// Sample exact depth at 1:1 (Ultra), or take conservative 2x2 maximum distance at reduced resolution
	// so foreground silhouette edges never truncate background shafts.
	float t_scene = MAX_RAY_DIST;
	if (in_bounds) {
		float d_max;
		if (push.half_size.x == push.full_size.x && push.half_size.y == push.full_size.y) {
			d_max = linear_depth(texelFetch(depth_tex, coord, 0).r, depth_terms);
		} else {
			ivec2 scale_xy = max(push.full_size / max(push.half_size, ivec2(1)), ivec2(1));
			ivec2 step_xy = max(scale_xy >> 1, ivec2(1));
			ivec2 full_max = push.full_size - ivec2(1);
			ivec2 full_base = min(coord * scale_xy, full_max);
			float z00 = texelFetch(depth_tex, full_base, 0).r;
			float z10 = texelFetch(depth_tex, min(full_base + ivec2(step_xy.x, 0), full_max), 0).r;
			float z01 = texelFetch(depth_tex, min(full_base + ivec2(0, step_xy.y), full_max), 0).r;
			float z11 = texelFetch(depth_tex, min(full_base + step_xy, full_max), 0).r;

			d_max = max(
				max(linear_depth(z00, depth_terms), linear_depth(z10, depth_terms)),
				max(linear_depth(z01, depth_terms), linear_depth(z11, depth_terms)));
		}
		t_scene = min(d_max * ray_len, MAX_RAY_DIST);
		imageStore(curr_half_depth_img, coord, vec4(t_scene, 0.0, 0.0, 0.0));
		atomicMax(s_tile_max_dist_mm, uint(t_scene * 1000.0));
	}
	barrier();

	float tile_max_t = float(s_tile_max_dist_mm) * 0.001;

	// Exact 4-plane tile frustum bounds for cooperative 8x8 light & mist culling.
	vec2 inv_half = 1.0 / vec2(push.half_size);
	vec2 tile_uv0 = vec2(gl_WorkGroupID.xy * 8u) * inv_half - vec2(0.5) * inv_half;
	vec2 tile_uv1 = vec2(gl_WorkGroupID.xy * 8u + 8u) * inv_half + vec2(0.5) * inv_half;
	float x0 = (2.0 * tile_uv0.x - 1.0) / px;
	float x1 = (2.0 * tile_uv1.x - 1.0) / px;
	float y1 = (1.0 - 2.0 * tile_uv0.y) / py;
	float y0 = (1.0 - 2.0 * tile_uv1.y) / py;
	vec3 n_left = normalize(cam_right - x0 * cam_fwd);
	vec3 n_right = normalize(-cam_right + x1 * cam_fwd);
	vec3 n_bot = normalize(cam_up - y0 * cam_fwd);
	vec3 n_top = normalize(-cam_up + y1 * cam_fwd);
	vec3 tile_dir = normalize(cam_fwd + (0.5 * (x0 + x1)) * cam_right + (0.5 * (y0 + y1)) * cam_up);

	int total_mists = min(push.mist_count, 16);
	if (int(local_idx) < total_mists && tile_max_t > 0.05) {
		int m_idx = BASE_MISTS + int(local_idx) * MIST_STRIDE;
		vec3 bmin = buf.entries[m_idx].xyz;
		vec3 bmax = buf.entries[m_idx + 1].xyz;
		vec3 clamped_cam = clamp(cam_origin, bmin, bmax);
		if (dot(cam_origin - clamped_cam, cam_origin - clamped_cam) <= tile_max_t * tile_max_t) {
			vec3 bcenter = 0.5 * (bmin + bmax) - cam_origin;
			float br = length(0.5 * (bmax - bmin));
			if (dot(n_left, bcenter) >= -br && dot(n_right, bcenter) >= -br &&
			    dot(n_bot, bcenter) >= -br && dot(n_top, bcenter) >= -br &&
			    dot(tile_dir, bcenter) <= tile_max_t + br) {
				atomicOr(s_tile_mist_mask, 1u << local_idx);
			}
		}
	}

	int total_lights = min(push.light_count, 64);
	if (int(local_idx) < total_lights && tile_max_t > 0.05) {
		int l_idx = int(local_idx);
		int base = BASE_LIGHTS + l_idx * LIGHT_STRIDE;
		vec4 pos_range = buf.entries[base];
		vec3 to_light = pos_range.xyz - cam_origin;
		float r = pos_range.w;
		float z_proj = dot(to_light, tile_dir);
		if (z_proj >= -r && z_proj <= tile_max_t + r &&
		    dot(n_left, to_light) >= -r && dot(n_right, to_light) >= -r &&
		    dot(n_bot, to_light) >= -r && dot(n_top, to_light) >= -r) {
			if (l_idx < 32) {
				atomicOr(s_tile_light_mask_lo, 1u << uint(l_idx));
			} else {
				atomicOr(s_tile_light_mask_hi, 1u << uint(l_idx - 32));
			}
		}
	}
	barrier();

	if (!in_bounds) {
		return;
	}

	uvec2 tile_light_mask = uvec2(s_tile_light_mask_lo, s_tile_light_mask_hi);
	uint tile_mist_mask = s_tile_mist_mask;
	if ((tile_light_mask.x == 0u && tile_light_mask.y == 0u) || t_scene <= 0.05) {
		imageStore(curr_shaft_img, coord, vec4(0.0));
		return;
	}

	// Intersect pixel ray with tile's culled light spheres and march each light over its own
	// tight chord [t0, t1] so every step falls inside the light's active sphere (0 wasted air steps).
	float t_enter = t_scene;
	float t_exit = 0.0;

	// Temporally animated interleaved gradient noise.
	float ign = fract(52.9829189 * fract(dot(vec2(coord), vec2(0.06711056, 0.00583715))));
	float jitter = fract(ign + float(push.frame_index & 63) * 0.6180339887);

	float fog_start = cam_origin_fog.w;
	vec3 base_scattering = med_scat_aniso.xyz;
	vec3 tint_dir = base_scattering / max(max(base_scattering.r, max(base_scattering.g, base_scattering.b)), 1e-5);
	float anisotropy = med_scat_aniso.w;
	float base_extinction = cam_up_ext.w;
	float inv_atlas_size = buf.entries[8].w;
	vec3 view_dir = -ray_dir;
	int steps = clamp(push.ray_steps, 4, 24);
	float shadow_softness = max(push.shadow_softness, 0.008);
	int tile_words = tile_light_mask.y != 0u ? 2 : 1;

	vec3 accum_scatter = vec3(0.0);
	float scatter_weight_sum = 0.0;
	float scatter_t_sum = 0.0;
	bool any_dynamic_caster = false;

	for (int word = 0; word < tile_words; word++) {
		uint m = word == 0 ? tile_light_mask.x : tile_light_mask.y;
		while (m != 0u) {
			int bit = findLSB(m);
			m &= (m - 1u);
			int li = word * 32 + bit;
			int base = BASE_LIGHTS + li * LIGHT_STRIDE;

			vec4 pos_range = buf.entries[base];
			vec3 oc = pos_range.xyz - cam_origin;
			float node_r = pos_range.w;
			float b = dot(oc, ray_dir);
			float c = dot(oc, oc) - node_r * node_r;
			float disc = b * b - c;
			if (disc <= 0.0) {
				continue;
			}
			float sq = sqrt(disc);
			float t0 = max(b - sq, 0.0);
			float t1 = min(b + sq, t_scene);
			if (t1 <= t0) {
				continue;
			}

			vec4 flux_spot = buf.entries[base + 1];
			if (max(flux_spot.r, max(flux_spot.g, flux_spot.b)) <= 1e-5) {
				continue;
			}
			float spot_cos = flux_spot.w;
			vec3 spot_dir = buf.entries[base + 3].xyz;
			if (spot_cos >= 0.0) {
				if (dot(ray_dir * t0 - oc, spot_dir) <= 0.0 && dot(ray_dir * t1 - oc, spot_dir) <= 0.0) {
					continue;
				}
			}

			t_enter = min(t_enter, t0);
			t_exit = max(t_exit, t1);

			vec4 atlas_rect = buf.entries[base + 2];
			float soft_r = buf.entries[base + 3].w;
			vec4 flags = buf.entries[base + 4];
			float inv_stated_r2 = flags.w;
			uint caster_mask = uint(flags.y + 0.5) | (uint(flags.z + 0.5) << 16);
			vec3 chord_mid = cam_origin + ray_dir * (0.5 * (t0 + t1));
			if (caster_mask != 0u) {
				caster_mask = filter_chord_capsule_mask(pos_range.xyz, chord_mid, 0.5 * (t1 - t0), caster_mask);
			}

			vec3 chord_mist_sigma_s = vec3(0.0);
			float chord_mist_extra_ext = 0.0;
			if (tile_mist_mask != 0u) {
				eval_local_medium_mist(chord_mid, tile_mist_mask, chord_mist_sigma_s, chord_mist_extra_ext);
			}

			float dt = (t1 - t0) / float(steps);
			float t_first = t0 + jitter * dt;
			float T_base = exp(-base_extinction * max(t_first - fog_start, 0.0));
			float step_T_base = exp(-base_extinction * dt);
			float T_mist = chord_mist_extra_ext > 1e-5
				? exp(-chord_mist_extra_ext * max(t_first - fog_start, 0.0))
				: 1.0;
			float step_T_mist = chord_mist_extra_ext > 1e-5
				? exp(-chord_mist_extra_ext * dt)
				: 1.0;

			for (int s = 0; s < steps; s++) {
				float t = t_first + float(s) * dt;
				float transmittance = T_base * T_mist;
				T_base *= step_T_base;
				T_mist *= step_T_mist;

				vec3 sample_pos = cam_origin + ray_dir * t;
				vec3 light_to_world = sample_pos - pos_range.xyz;
				float d2 = dot(light_to_world, light_to_world);
				float u2 = d2 * inv_stated_r2;
				if (u2 >= 1.0) {
					continue;
				}

				float inv_d = inversesqrt(max(d2, 1e-6));
				float d = d2 * inv_d;
				vec3 l_dir = light_to_world * inv_d;

				float cone_atten = 1.0;
				if (spot_cos > -1.0) {
					float cos_angle = dot(l_dir, spot_dir);
					if (cos_angle <= spot_cos) {
						continue;
					}
					cone_atten = clamp((cos_angle - spot_cos) / max(1.0 - spot_cos, 1e-4), 0.0, 1.0);
				}

				float nd = max(1.0 - u2 * u2, 0.0);
				float dist_atten;
				float phase;
				if (soft_r > 0.0) {
					float inv_soft_d = inversesqrt(d2 + soft_r * soft_r);
					dist_atten = (nd * nd) * inv_soft_d * 1.65;
					float w_dir = d * inv_soft_d;
					phase = henyey_greenstein(dot(l_dir, view_dir), anisotropy * (w_dir * w_dir));
				} else {
					dist_atten = (nd * nd) * inversesqrt(d2 + 0.35);
					phase = henyey_greenstein(dot(l_dir, view_dir), anisotropy);
				}

				vec3 unshadowed = flux_spot.rgb * (dist_atten * cone_atten * phase);
				float peak_unshadowed = max(unshadowed.r, max(unshadowed.g, unshadowed.b));

				float atmos_ramp = clamp((t - fog_start) * 0.25, 0.0, 1.0);
				float weight = mix(0.65, 1.0, atmos_ramp);
				float floor_amp = mix(0.0042, 0.0020, smoothstep(20.0, 40.0, t));
				vec3 sigma_s = max(base_scattering * weight * 1.65, tint_dir * (floor_amp * mix(0.80, 1.0, atmos_ramp))) + chord_mist_sigma_s;
				float max_sigma_s = max(sigma_s.r, max(sigma_s.g, sigma_s.b));
				if ((peak_unshadowed * max_sigma_s * dt * push.shaft_scale * transmittance) <= 2e-4) {
					continue;
				}

				// Shadow-first culling: skip static atlas + dynamic capsule math for negligible samples.
				float stat_vis = sample_static_shadow(
					light_to_world,
					d,
					atlas_rect,
					node_r,
					flags.x,
					inv_atlas_size,
					shadow_softness);
				if (stat_vis <= 1e-3) {
					continue;
				}

				float dyn_vis = 1.0;
				if (caster_mask != 0u) {
					dyn_vis = eval_dynamic_capsules(pos_range.xyz, light_to_world, caster_mask);
					if (dyn_vis < 0.99) {
						any_dynamic_caster = true;
					}
					if (dyn_vis <= 1e-3) {
						continue;
					}
				}

				vec3 step_contrib = transmittance * sigma_s * (unshadowed * (stat_vis * dyn_vis) * push.shaft_scale) * dt;
				accum_scatter += step_contrib;
				float w_step = max(step_contrib.r, max(step_contrib.g, step_contrib.b));
				scatter_weight_sum += w_step;
				scatter_t_sum += w_step * t;
			}
		}
	}

	if (t_exit <= t_enter) {
		imageStore(curr_shaft_img, coord, vec4(0.0));
		return;
	}

	vec3 result = max(accum_scatter, vec3(0.0));

	// Temporal reprojection anchored at the energy-weighted ray distance of the illuminated shaft.
	vec4 prev_origin_valid = buf.entries[5];
	if (prev_origin_valid.w > 0.5) {
		float t_mid = scatter_weight_sum > 1e-5
			? (scatter_t_sum / scatter_weight_sum)
			: (0.5 * (t_enter + t_exit));
		vec3 world_mid = cam_origin + ray_dir * t_mid;
		vec3 prev_offset = world_mid - prev_origin_valid.xyz;

		vec4 prev_fwd_px = buf.entries[6];
		vec4 prev_right_py = buf.entries[7];
		vec4 prev_up = buf.entries[8];
		float prev_facing = dot(prev_offset, prev_fwd_px.xyz);

		if (prev_facing > 0.1) {
			float prev_u = (dot(prev_offset, prev_right_py.xyz) * prev_fwd_px.w / prev_facing + 1.0) * 0.5;
			float prev_v = (1.0 - dot(prev_offset, prev_up.xyz) * prev_right_py.w / prev_facing) * 0.5;

			if (prev_u >= 0.0 && prev_u <= 1.0 && prev_v >= 0.0 && prev_v <= 1.0) {
				float prev_t_scene = textureLod(prev_half_depth_tex, vec2(prev_u, prev_v), 0.0).r;
				float depth_diff = abs(prev_t_scene - t_scene);
				if (depth_diff <= max(0.35, t_scene * 0.12) && prev_t_scene >= t_enter) {
					vec4 prev_sample = textureLod(prev_shaft_tex, vec2(prev_u, prev_v), 0.0);
					vec3 history = max(prev_sample.rgb, vec3(0.0));
					float clamp_mult = any_dynamic_caster ? 1.65 : 2.25;
					vec3 box_min = result * 0.25;
					vec3 box_max = result * clamp_mult + vec3(0.025);
					history = clamp(history, box_min, box_max);
					float alpha = any_dynamic_caster
						? clamp(push.temporal_dyn_alpha, 0.35, 0.85)
						: clamp(push.temporal_static_alpha, 0.50, 0.90);
					result = mix(result, history, alpha);
				}
			}
		}
	}

	imageStore(curr_shaft_img, coord, vec4(max(result, vec3(0.0)), 0.0));
}
