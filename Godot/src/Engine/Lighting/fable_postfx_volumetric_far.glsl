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

layout(push_constant, std430) uniform Push {
	ivec2 quarter_size;
	ivec2 full_size;
	int light_count;
	int frame_index;
	float shaft_scale;
	float max_ray_dist;
} push;

const int BASE_LIGHTS = 10;
const int LIGHT_STRIDE = 4;
const int RAY_STEPS = 4;
const float INV_FOUR_PI = 0.07957747154;

shared uint s_tile_max_dist_mm;
shared uint s_tile_light_mask_lo;
shared uint s_tile_light_mask_hi;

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

float sample_static_shadow_far(vec3 light_to_world, float d, vec4 atlas_rect, float inv_atlas_size) {
	if (atlas_rect.z <= 0.0 || d <= 1e-4) {
		return 1.0;
	}

	float d_receiver = d - max(0.05, d * 0.025);
	vec2 tile_uv = octahedral_uv(light_to_world);
	float border = 1.5 * inv_atlas_size;
	vec2 uv = atlas_rect.xy + clamp(tile_uv * atlas_rect.z, vec2(border), vec2(max(atlas_rect.z - border, border)));
	float d0 = textureLod(shadow_atlas_tex, vec3(uv, atlas_rect.w), 0.0).r;
	float transition = max(0.10, d * 0.03);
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
		ivec2 scale_xy = max(push.full_size / max(push.quarter_size, ivec2(1)), ivec2(1));
		ivec2 full_max = max(push.full_size - ivec2(1), ivec2(0));
		ivec2 full_base = min(coord * scale_xy, full_max);
		ivec2 step1 = max(scale_xy / 3, ivec2(1));
		float d_max = 0.0;
		for (int dy = 0; dy < 4; dy++) {
			for (int dx = 0; dx < 4; dx++) {
				ivec2 fc = min(full_base + ivec2(dx * step1.x, dy * step1.y), full_max);
				float ld = linear_depth(texelFetch(depth_tex, fc, 0).r, depth_terms);
				d_max = max(d_max, ld);
			}
		}
		t_scene = min(d_max * ray_len, push.max_ray_dist);
		imageStore(curr_far_depth_img, coord, vec4(t_scene, 0.0, 0.0, 0.0));
		atomicMax(s_tile_max_dist_mm, uint(t_scene * 1000.0));
	}
	barrier();

	float tile_max_t = float(s_tile_max_dist_mm) * 0.001;

	vec2 tile_center_uv = (vec2(gl_WorkGroupID.xy * 8u + 4u)) / vec2(max(push.quarter_size, ivec2(1)));
	vec2 tile_half_uv = vec2(4.5) / vec2(max(push.quarter_size, ivec2(1)));
	vec3 tile_unnorm = cam_fwd
		+ ((2.0 * tile_center_uv.x - 1.0) / px) * cam_right
		+ ((1.0 - 2.0 * tile_center_uv.y) / py) * cam_up;
	vec3 tile_dir = normalize(tile_unnorm);
	float tile_tan = length(vec2(2.0 * tile_half_uv.x / px, 2.0 * tile_half_uv.y / py));

	int total_lights = min(push.light_count, 48);
	if (int(local_idx) < total_lights && tile_max_t > 0.05) {
		int l_idx = int(local_idx);
		int base = BASE_LIGHTS + l_idx * LIGHT_STRIDE;
		vec4 pos_range = buf.entries[base];
		vec3 to_light = pos_range.xyz - cam_origin;
		float r = pos_range.w;
		float proj_t = clamp(dot(to_light, tile_dir), 0.0, tile_max_t);
		vec3 closest_pt = tile_dir * proj_t;
		float cone_rad = (proj_t + r) * tile_tan + r;
		if (dot(to_light - closest_pt, to_light - closest_pt) <= cone_rad * cone_rad) {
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
	if ((tile_light_mask.x == 0u && tile_light_mask.y == 0u) || t_scene <= 0.05) {
		imageStore(curr_far_img, coord, vec4(0.0));
		return;
	}

	float t_enter = t_scene;
	float t_exit = 0.0;
	uvec2 ray_light_mask = uvec2(0u);
	int tile_words = tile_light_mask.y != 0u ? 2 : 1;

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

			t_enter = min(t_enter, t0);
			t_exit = max(t_exit, t1);
			if (word == 0) {
				ray_light_mask.x |= (1u << uint(bit));
			} else {
				ray_light_mask.y |= (1u << uint(bit));
			}
		}
	}

	if (t_exit <= t_enter) {
		imageStore(curr_far_img, coord, vec4(0.0));
		return;
	}

	float span = t_exit - t_enter;
	float dt = span / float(RAY_STEPS);

	float ign = fract(52.9829189 * fract(dot(vec2(coord), vec2(0.06711056, 0.00583715))));
	float jitter = fract(ign + float(push.frame_index & 63) * 0.6180339887);

	float fog_start = cam_origin_fog.w;
	vec3 base_scattering = med_scat_aniso.xyz;
	vec3 tint_dir = base_scattering / max(max(base_scattering.r, max(base_scattering.g, base_scattering.b)), 1e-5);
	float anisotropy = med_scat_aniso.w;
	float base_extinction = cam_up_ext.w;
	float inv_atlas_size = buf.entries[8].w;
	vec3 view_dir = -ray_dir;
	int word_count = ray_light_mask.y != 0u ? 2 : 1;

	float enter_fog_dist = max(t_enter - fog_start, 0.0);
	float transmittance = exp(-base_extinction * enter_fog_dist);
	vec3 accum_scatter = vec3(0.0);
	float scatter_weight_sum = 0.0;
	float scatter_t_sum = 0.0;

	for (int s = 0; s < RAY_STEPS; s++) {
		float t = t_enter + (float(s) + jitter) * dt;
		vec3 sample_pos = cam_origin + ray_dir * t;
		float weight = mix(0.65, 1.0, clamp((t - fog_start) * 0.25, 0.0, 1.0));
		vec3 sigma_s = max(base_scattering * weight * 1.65, tint_dir * 0.0020);
		float sigma_t = max(base_extinction * weight, 0.0012);
		float max_sigma_s = max(sigma_s.r, max(sigma_s.g, sigma_s.b));
		vec3 step_in_scatter = vec3(0.0);

		for (int word = 0; word < word_count; word++) {
			uint mask = word == 0 ? ray_light_mask.x : ray_light_mask.y;
			while (mask != 0u) {
				int bit = findLSB(mask);
				mask &= (mask - 1u);
				int li = word * 32 + bit;
				int base = BASE_LIGHTS + li * LIGHT_STRIDE;

				vec4 pos_range = buf.entries[base];
				vec3 light_to_world = sample_pos - pos_range.xyz;
				float d2 = dot(light_to_world, light_to_world);
				vec4 spotdir_invr2 = buf.entries[base + 3];
				float u2 = d2 * spotdir_invr2.w;
				if (u2 >= 1.0) {
					continue;
				}

				float inv_d = inversesqrt(max(d2, 1e-6));
				float d = d2 * inv_d;
				vec3 l_dir = light_to_world * inv_d;

				vec4 flux_spot = buf.entries[base + 1];
				float spot_cos = flux_spot.w;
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
				if ((peak_unshadowed * max_sigma_s * dt * push.shaft_scale * transmittance) <= 2e-4) {
					continue;
				}

				float stat_vis = sample_static_shadow_far(light_to_world, d, buf.entries[base + 2], inv_atlas_size);
				if (stat_vis <= 1e-3) {
					continue;
				}

				step_in_scatter += unshadowed * stat_vis;
			}
		}

		float step_trans = exp(-sigma_t * dt);
		vec3 step_contrib = transmittance * sigma_s * (step_in_scatter * push.shaft_scale) * dt;
		accum_scatter += step_contrib;
		float w_step = max(step_contrib.r, max(step_contrib.g, step_contrib.b));
		scatter_weight_sum += w_step;
		scatter_t_sum += w_step * t;
		transmittance *= step_trans;
	}

	vec3 result = max(accum_scatter, vec3(0.0));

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
					vec3 history = max(textureLod(prev_far_tex, vec2(prev_u, prev_v), 0.0).rgb, vec3(0.0));
					vec3 box_min = result * 0.35;
					vec3 box_max = result * 2.0 + vec3(0.01);
					history = clamp(history, box_min, box_max);
					result = mix(result, history, 0.88);
				}
			}
		}
	}

	imageStore(curr_far_img, coord, vec4(max(result, vec3(0.0)), 0.0));
}
