#[compute]
#version 450

// Quarter-resolution (1/4 x 1/4) scene-referred RGBA16F distant static volumetric light-shaft pass.
// Evaluates distant static baked lights using fable_static_shadow_atlas with 0 dynamic capsules and
// 0 trig mist noise, leveraging static temporal accumulation (alpha = 0.88) for smooth archway/window
// shafts across cityscapes at minimal GPU cost.

layout(local_size_x = 8, local_size_y = 8, local_size_z = 1) in;

layout(set = 0, binding = 0) uniform sampler2D depth_tex;
layout(set = 0, binding = 1) uniform sampler2DArray shadow_atlas_tex;
layout(set = 0, binding = 2) uniform sampler2D prev_far_tex;
layout(set = 0, binding = 3) uniform sampler2D prev_far_depth_tex;
layout(rgba16f, set = 0, binding = 4) uniform restrict writeonly image2D curr_far_img;
layout(r16f, set = 0, binding = 5) uniform restrict writeonly image2D curr_far_depth_img;

layout(set = 0, binding = 6, std430) restrict readonly buffer FarBuffer {
	vec4 entries[];
} buf;
layout(set = 0, binding = 7) uniform sampler2D hiz_tex;
layout(set = 0, binding = 8) uniform sampler2D mist_noise_tex;

layout(push_constant, std430) uniform Push {
	ivec2 quarter_size;
	ivec2 full_size;
	int light_count;
	int frame_index;
	float shaft_scale;
	float max_ray_dist;
	int ray_steps;
	float hiz_valid;
	int mid_light_count;
	int mid_ray_steps;
	int mist_count;
	float mist_amb_r;
	float mist_amb_g;
	float mist_amb_b;
} push;

const int BASE_LIGHTS = 10;
const int LIGHT_STRIDE = 4;
const int BASE_MISTS = 266;
const int MIST_STRIDE = 4;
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
	return (d > 0.0 && d < 100000.0) ? d : push.max_ray_dist;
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

void march_mist_volumes(
		vec3 cam_origin,
		vec3 ray_dir,
		float t_scene,
		float jitter,
		uint mist_mask,
		vec3 mist_amb,
		out vec3 mist_inscatter,
		out float mist_trans,
		out float t_m_enter,
		out float t_m_exit) {
	mist_inscatter = vec3(0.0);
	mist_trans = 1.0;
	t_m_enter = t_scene;
	t_m_exit = 0.0;
	vec3 inv_dir = vec3(
		abs(ray_dir.x) > 1e-6 ? 1.0 / ray_dir.x : 1e6,
		abs(ray_dir.y) > 1e-6 ? 1.0 / ray_dir.y : 1e6,
		abs(ray_dir.z) > 1e-6 ? 1.0 / ray_dir.z : 1e6);

	while (mist_mask != 0u) {
		int m = findLSB(mist_mask);
		mist_mask &= (mist_mask - 1u);
		int idx = BASE_MISTS + m * MIST_STRIDE;
		vec4 bmin = buf.entries[idx];
		vec4 bmax = buf.entries[idx + 1];
		vec3 t_a = (bmin.xyz - cam_origin) * inv_dir;
		vec3 t_b = (bmax.xyz - cam_origin) * inv_dir;
		vec3 t_min3 = min(t_a, t_b);
		vec3 t_max3 = max(t_a, t_b);
		float t0 = max(max(t_min3.x, max(t_min3.y, t_min3.z)), 0.0);
		float t1 = min(min(t_max3.x, min(t_max3.y, t_max3.z)), t_scene);
		if (t1 <= t0 + 1e-3) {
			continue;
		}

		t_m_enter = min(t_m_enter, t0);
		t_m_exit = max(t_m_exit, t1);
		vec3 albedo = buf.entries[idx + 2].xyz;
		vec4 scale_off = buf.entries[idx + 3];
		const int MIST_STEPS = 6;
		float dt = (t1 - t0) / float(MIST_STEPS);
		vec3 box_light = albedo * mist_amb;
		for (int s = 0; s < MIST_STEPS; s++) {
			float t = t0 + (float(s) + jitter) * dt;
			vec3 pos = cam_origin + ray_dir * t;
			float ext = eval_mist_density_texel(pos, bmin, bmax, scale_off, bmax.w);
			if (ext > 1e-5) {
				float step_T = exp(-ext * dt);
				mist_inscatter += mist_trans * box_light * (1.0 - step_T);
				mist_trans *= step_T;
			}
		}
	}
}

float sample_static_shadow_far(vec3 light_to_world, float d, vec4 atlas_rect, float inv_atlas_size) {
	if (atlas_rect.z <= 0.0 || d <= 1e-4) {
		return 1.0;
	}

	float d_receiver = d - max(0.03, d * 0.015);
	vec2 tile_uv = octahedral_uv(light_to_world);
	float border = 1.5 * inv_atlas_size;
	vec2 uv = atlas_rect.xy + clamp(tile_uv * atlas_rect.z, vec2(border), vec2(max(atlas_rect.z - border, border)));
	float d0 = textureLod(shadow_atlas_tex, vec3(uv, atlas_rect.w), 0.0).r;
	float transition = max(0.04, d * 0.018);
	return smoothstep(d_receiver - transition, d_receiver, d0);
}

void main() {
	uint local_idx = gl_LocalInvocationIndex;
	ivec2 coord = ivec2(gl_GlobalInvocationID.xy);
	bool in_bounds = coord.x < push.quarter_size.x && coord.y < push.quarter_size.y;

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

	vec2 uv = (vec2(min(coord, max(push.quarter_size - ivec2(1), ivec2(0)))) + 0.5) / vec2(max(push.quarter_size, ivec2(1)));
	float ndc_x = (2.0 * uv.x - 1.0) / px;
	float ndc_y = (1.0 - 2.0 * uv.y) / py;
	vec3 ray_unnorm = cam_fwd + ndc_x * cam_right + ndc_y * cam_up;
	float ray_len = length(ray_unnorm);
	vec3 ray_dir = ray_unnorm / max(ray_len, 1e-6);

	float t_scene = push.max_ray_dist;
	if (in_bounds) {
		float d_max;
		if (push.hiz_valid > 0.5) {
			d_max = linear_depth(textureLod(hiz_tex, uv, 0.0).r, depth_terms);
		} else {
			ivec2 scale_xy = max(push.full_size / max(push.quarter_size, ivec2(1)), ivec2(1));
			ivec2 full_max = max(push.full_size - ivec2(1), ivec2(0));
			ivec2 full_base = min(coord * scale_xy, full_max);
			ivec2 step_end = max(scale_xy - ivec2(1), ivec2(1));
			float z00 = texelFetch(depth_tex, full_base, 0).r;
			float z10 = texelFetch(depth_tex, min(full_base + ivec2(step_end.x, 0), full_max), 0).r;
			float z01 = texelFetch(depth_tex, min(full_base + ivec2(0, step_end.y), full_max), 0).r;
			float z11 = texelFetch(depth_tex, min(full_base + step_end, full_max), 0).r;
			d_max = max(
				max(linear_depth(z00, depth_terms), linear_depth(z10, depth_terms)),
				max(linear_depth(z01, depth_terms), linear_depth(z11, depth_terms)));
		}
		t_scene = min(d_max * ray_len, push.max_ray_dist);
		imageStore(curr_far_depth_img, coord, vec4(t_scene, 0.0, 0.0, 0.0));
		atomicMax(s_tile_max_dist_mm, uint(t_scene * 1000.0));
	}
	barrier();

	float tile_max_t = float(s_tile_max_dist_mm) * 0.001;

	vec2 inv_quarter = 1.0 / vec2(max(push.quarter_size, ivec2(1)));
	vec2 tile_uv0 = vec2(gl_WorkGroupID.xy * 8u) * inv_quarter - vec2(0.5) * inv_quarter;
	vec2 tile_uv1 = vec2(gl_WorkGroupID.xy * 8u + 8u) * inv_quarter + vec2(0.5) * inv_quarter;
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
	if ((tile_light_mask.x == 0u && tile_light_mask.y == 0u && tile_mist_mask == 0u) || t_scene <= 0.05) {
		imageStore(curr_far_img, coord, vec4(0.0, 0.0, 0.0, 1.0));
		return;
	}

	// Per-light tight-chord marching: every step is inside the active Mid/Far light's sphere.
	float t_enter = t_scene;
	float t_exit = 0.0;

	float ign = fract(52.9829189 * fract(dot(vec2(coord), vec2(0.06711056, 0.00583715))));
	float jitter = fract(ign + float(push.frame_index & 63) * 0.6180339887);

	float fog_start = cam_origin_fog.w;
	vec3 base_scattering = med_scat_aniso.xyz;
	vec3 tint_dir = base_scattering / max(max(base_scattering.r, max(base_scattering.g, base_scattering.b)), 1e-5);
	float anisotropy = med_scat_aniso.w;
	float base_extinction = cam_up_ext.w;
	float inv_atlas_size = buf.entries[8].w;
	float mist_amb_r_check = push.mist_amb_r + push.mist_amb_g + push.mist_amb_b;
	vec3 view_dir = -ray_dir;
	int far_steps = clamp(push.ray_steps, 4, 16);
	int mid_steps = clamp(push.mid_ray_steps, 4, 16);
	int tile_words = tile_light_mask.y != 0u ? 2 : 1;

	vec3 accum_scatter = vec3(0.0);
	float scatter_weight_sum = 0.0;
	float scatter_t_sum = 0.0;
	vec3 mist_inscatter = vec3(0.0);
	float mist_trans = 1.0;

	if (tile_mist_mask != 0u) {
		float tm_enter;
		float tm_exit;
		vec3 mist_amb = max(vec3(push.mist_amb_r, push.mist_amb_g, push.mist_amb_b), vec3(0.0));
		if (mist_amb_r_check <= 1e-4) {
			mist_amb = vec3(0.25);
		}
		march_mist_volumes(
			cam_origin, ray_dir, t_scene, jitter, tile_mist_mask, mist_amb,
			mist_inscatter, mist_trans, tm_enter, tm_exit);
		if (tm_exit > tm_enter) {
			t_enter = min(t_enter, tm_enter);
			t_exit = max(t_exit, tm_exit);
		}
	}

	for (int word = 0; word < tile_words; word++) {
		uint m = word == 0 ? tile_light_mask.x : tile_light_mask.y;
		while (m != 0u) {
			int bit = findLSB(m);
			m &= (m - 1u);
			int li = word * 32 + bit;
			int base = BASE_LIGHTS + li * LIGHT_STRIDE;

			vec4 pos_range = buf.entries[base];
			vec3 oc = pos_range.xyz - cam_origin;
			float r = pos_range.w;
			float b = dot(oc, ray_dir);
			float c = dot(oc, oc) - r * r;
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
			vec4 spotdir_invr2 = buf.entries[base + 3];
			if (spot_cos >= 0.0) {
				if (dot(ray_dir * t0 - oc, spotdir_invr2.xyz) <= 0.0 && dot(ray_dir * t1 - oc, spotdir_invr2.xyz) <= 0.0) {
					continue;
				}
			}

			t_enter = min(t_enter, t0);
			t_exit = max(t_exit, t1);
			vec4 atlas_rect = buf.entries[base + 2];

			int steps = li < push.mid_light_count ? mid_steps : far_steps;
			float dt = (t1 - t0) / float(steps);
			float t_first = t0 + jitter * dt;
			float T_base = exp(-base_extinction * max(t_first - fog_start, 0.0));
			float step_T_base = exp(-base_extinction * dt);
			float taper_start = min(100.0, push.max_ray_dist * 0.78);
			float taper_end = max(push.max_ray_dist, taper_start + 1.0);

			for (int s = 0; s < steps; s++) {
				float t = t_first + float(s) * dt;
				float transmittance = T_base;
				T_base *= step_T_base;

				vec3 sample_pos = cam_origin + ray_dir * t;
				vec3 light_to_world = sample_pos - pos_range.xyz;
				float d2 = dot(light_to_world, light_to_world);
				float u2 = d2 * spotdir_invr2.w;
				if (u2 >= 1.0) {
					continue;
				}

				float inv_d = inversesqrt(max(d2, 1e-6));
				float d = d2 * inv_d;
				vec3 l_dir = light_to_world * inv_d;

				float cone_atten = 1.0;
				if (spot_cos > -1.0) {
					float cos_angle = dot(l_dir, spotdir_invr2.xyz);
					if (cos_angle <= spot_cos) {
						continue;
					}
					cone_atten = clamp((cos_angle - spot_cos) / max(1.0 - spot_cos, 1e-4), 0.0, 1.0);
				}

				float nd = max(1.0 - u2 * u2, 0.0);
				float dist_atten = (nd * nd) * inversesqrt(d2 + 0.35);
				float phase = henyey_greenstein(dot(l_dir, view_dir), anisotropy);
				vec3 unshadowed = flux_spot.rgb * (dist_atten * cone_atten * phase);
				float peak_unshadowed = max(unshadowed.r, max(unshadowed.g, unshadowed.b));

				float weight = mix(0.65, 1.0, clamp((t - fog_start) * 0.25, 0.0, 1.0));
				float far_taper = 1.0 - smoothstep(taper_start, taper_end, t);
				vec3 sigma_s = max(base_scattering * weight * 1.65, tint_dir * (0.0020 * far_taper));
				float max_sigma_s = max(sigma_s.r, max(sigma_s.g, sigma_s.b));
				if ((peak_unshadowed * max_sigma_s * dt * push.shaft_scale * transmittance) <= 2e-4) {
					continue;
				}

				float stat_vis = sample_static_shadow_far(light_to_world, d, atlas_rect, inv_atlas_size);
				if (stat_vis <= 1e-3) {
					continue;
				}

				vec3 step_contrib = transmittance * sigma_s * (unshadowed * stat_vis * push.shaft_scale) * dt;
				accum_scatter += step_contrib;
				float w_step = max(step_contrib.r, max(step_contrib.g, step_contrib.b));
				scatter_weight_sum += w_step;
				scatter_t_sum += w_step * t;
			}
		}
	}

	if (t_exit <= t_enter) {
		imageStore(curr_far_img, coord, vec4(0.0, 0.0, 0.0, 1.0));
		return;
	}

	vec3 result = max(accum_scatter + mist_inscatter, vec3(0.0));
	float result_trans = clamp(mist_trans, 0.0, 1.0);

	// High-stability static temporal reprojection (alpha = 0.88): static lights & static occluders never move.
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
				float prev_t_scene = textureLod(prev_far_depth_tex, vec2(prev_u, prev_v), 0.0).r;
				if (abs(prev_t_scene - t_scene) <= max(0.5, t_scene * 0.10) && prev_t_scene >= t_enter) {
					vec4 prev_sample = textureLod(prev_far_tex, vec2(prev_u, prev_v), 0.0);
					vec3 history = max(prev_sample.rgb, vec3(0.0));
					vec3 box_min = result * 0.25;
					vec3 box_max = result * 2.5 + vec3(0.03);
					history = clamp(history, box_min, box_max);
					result = mix(result, history, 0.80);
					if (tile_mist_mask != 0u) {
						float hist_trans = clamp(prev_sample.a, clamp(result_trans * 0.5, 0.0, 1.0), min(result_trans * 1.5 + 0.05, 1.0));
						result_trans = mix(result_trans, hist_trans, 0.80);
					}
				}
			}
		}
	}

	imageStore(curr_far_img, coord, vec4(max(result, vec3(0.0)), clamp(result_trans, 0.0, 1.0)));
}
