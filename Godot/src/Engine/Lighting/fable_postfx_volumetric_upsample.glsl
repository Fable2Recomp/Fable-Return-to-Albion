#[compute]
#version 450

// Full-resolution depth-aware cross-bilateral upsample for 3-tier (Close + optional Half-Res Mid +
// Quarter-Res Far/Mist) volumetric light shafts (Engine_PostFxEffect).

layout(local_size_x = 8, local_size_y = 8, local_size_z = 1) in;

layout(rgba16f, set = 0, binding = 0) uniform restrict image2D colour_img;
layout(set = 0, binding = 1) uniform sampler2D depth_tex;
layout(set = 0, binding = 2) uniform sampler2D shaft_half_tex;
layout(set = 0, binding = 3) uniform sampler2D depth_half_tex;
layout(set = 0, binding = 4) uniform sampler2D shaft_quarter_tex;
layout(set = 0, binding = 5) uniform sampler2D depth_quarter_tex;
layout(set = 0, binding = 6) uniform sampler2D shaft_mid_tex;
layout(set = 0, binding = 7) uniform sampler2D depth_mid_tex;

layout(push_constant, std430) uniform Push {
	ivec2 full_size;
	ivec2 half_size;
	vec4 depth_terms;
	vec4 cam_proj_scales; // x: inv_px, y: inv_py, z: close_max_ray_dist, w: far_max_ray_dist
	ivec2 quarter_size;
	ivec2 mid_size;
	ivec4 enabled_flags;  // x: near_enabled, y: far_enabled, z: mid_enabled, w: reserved
} push;

shared vec3 s_shaft[6][6];
shared float s_t_half[6][6];
shared vec4 s_far[6][6];
shared float s_t_quarter[6][6];
shared vec3 s_mid[6][6];
shared float s_t_mid[6][6];
shared uint s_any_shaft;

float linear_depth(float raw_z) {
	float vz = push.depth_terms.x * raw_z + push.depth_terms.y;
	float vw = push.depth_terms.z * raw_z + push.depth_terms.w;
	float sw = abs(vw) > 1e-6 ? vw : 1e-6;
	float d = -vz / sw;
	return (d > 0.0 && d < 100000.0) ? d : max(push.cam_proj_scales.z, push.cam_proj_scales.w);
}

void main() {
	ivec2 coord = ivec2(gl_GlobalInvocationID.xy);
	bool near_on = push.enabled_flags.x != 0;
	bool far_on = push.enabled_flags.y != 0;
	bool mid_on = push.enabled_flags.z != 0;
	bool near_is_full = near_on &&
		push.half_size.x == push.full_size.x &&
		push.half_size.y == push.full_size.y;

	ivec2 max_c = max(push.half_size - ivec2(1), ivec2(0));
	ivec2 max_qc = max(push.quarter_size - ivec2(1), ivec2(0));
	ivec2 max_mc = max(push.mid_size - ivec2(1), ivec2(0));
	ivec2 wg_origin = ivec2(gl_WorkGroupID.xy) * ivec2(8);
	vec2 uv0 = (vec2(wg_origin) + 0.5) / vec2(max(push.full_size, ivec2(1)));
	ivec2 base_min = ivec2(floor(uv0 * vec2(push.half_size) - 0.5));
	ivec2 qbase_min = ivec2(floor(uv0 * vec2(push.quarter_size) - 0.5));
	ivec2 mbase_min = ivec2(floor(uv0 * vec2(push.mid_size) - 0.5));

	uint lid = gl_LocalInvocationIndex;
	if (lid == 0u) {
		s_any_shaft = 0u;
	}
	barrier();

	vec3 near_direct = vec3(0.0);
	if (near_is_full) {
		if (coord.x < push.full_size.x && coord.y < push.full_size.y) {
			near_direct = texelFetch(shaft_half_tex, coord, 0).rgb;
			if (max(near_direct.r, max(near_direct.g, near_direct.b)) > 1e-6) {
				atomicOr(s_any_shaft, 1u);
			}
		}
		if (lid < 36u && far_on) {
			int lx = int(lid % 6u);
			int ly = int(lid / 6u);
			ivec2 qc = clamp(qbase_min + ivec2(lx, ly), ivec2(0), max_qc);
			vec4 sf = texelFetch(shaft_quarter_tex, qc, 0);
			s_far[ly][lx] = sf;
			s_t_quarter[ly][lx] = texelFetch(depth_quarter_tex, qc, 0).r;
			if (max(sf.r, max(sf.g, sf.b)) > 1e-6 || sf.a < 0.999) {
				atomicOr(s_any_shaft, 2u);
			}
		} else if (lid < 36u) {
			int lx = int(lid % 6u);
			int ly = int(lid / 6u);
			s_far[ly][lx] = vec4(0.0, 0.0, 0.0, 1.0);
			s_t_quarter[ly][lx] = 0.0;
		}
	} else if (lid < 36u) {
		int lx = int(lid % 6u);
		int ly = int(lid / 6u);
		if (near_on) {
			ivec2 hc = clamp(base_min + ivec2(lx, ly), ivec2(0), max_c);
			vec3 sh = texelFetch(shaft_half_tex, hc, 0).rgb;
			s_shaft[ly][lx] = sh;
			s_t_half[ly][lx] = texelFetch(depth_half_tex, hc, 0).r;
			if (max(sh.r, max(sh.g, sh.b)) > 1e-6) {
				atomicOr(s_any_shaft, 1u);
			}
		} else {
			s_shaft[ly][lx] = vec3(0.0);
			s_t_half[ly][lx] = 0.0;
		}

		if (far_on) {
			ivec2 qc = clamp(qbase_min + ivec2(lx, ly), ivec2(0), max_qc);
			vec4 sf = texelFetch(shaft_quarter_tex, qc, 0);
			s_far[ly][lx] = sf;
			s_t_quarter[ly][lx] = texelFetch(depth_quarter_tex, qc, 0).r;
			if (max(sf.r, max(sf.g, sf.b)) > 1e-6 || sf.a < 0.999) {
				atomicOr(s_any_shaft, 2u);
			}
		} else {
			s_far[ly][lx] = vec4(0.0, 0.0, 0.0, 1.0);
			s_t_quarter[ly][lx] = 0.0;
		}
	}

	if (lid < 36u && mid_on) {
		int lx = int(lid % 6u);
		int ly = int(lid / 6u);
		ivec2 mc = clamp(mbase_min + ivec2(lx, ly), ivec2(0), max_mc);
		vec3 sm = texelFetch(shaft_mid_tex, mc, 0).rgb;
		s_mid[ly][lx] = sm;
		s_t_mid[ly][lx] = texelFetch(depth_mid_tex, mc, 0).r;
		if (max(sm.r, max(sm.g, sm.b)) > 1e-6) {
			atomicOr(s_any_shaft, 4u);
		}
	} else if (lid < 36u) {
		int lx = int(lid % 6u);
		int ly = int(lid / 6u);
		s_mid[ly][lx] = vec3(0.0);
		s_t_mid[ly][lx] = 0.0;
	}

	barrier();

	// Entire 8x8 workgroup exits in uniform control flow when all tiers and mist are empty.
	if (s_any_shaft == 0u || coord.x >= push.full_size.x || coord.y >= push.full_size.y) {
		return;
	}

	vec2 uv = (vec2(coord) + 0.5) / vec2(push.full_size);
	float raw_z = texelFetch(depth_tex, coord, 0).r;
	float ndc_x = (2.0 * uv.x - 1.0) * push.cam_proj_scales.x;
	float ndc_y = (1.0 - 2.0 * uv.y) * push.cam_proj_scales.y;
	float ray_len = sqrt(1.0 + ndc_x * ndc_x + ndc_y * ndc_y);
	float lin_z = linear_depth(raw_z) * ray_len;

	vec3 shaft = vec3(0.0);
	float mist_trans = 1.0;

	if ((s_any_shaft & 1u) != 0u) {
		if (near_is_full) {
			shaft += max(near_direct, vec3(0.0));
		} else {
			vec2 half_coord_f = uv * vec2(push.half_size) - 0.5;
			ivec2 base_c = ivec2(floor(half_coord_f));
			vec2 f = fract(half_coord_f);

			ivec2 hc00 = clamp(base_c, ivec2(0), max_c);
			ivec2 hc10 = clamp(base_c + ivec2(1, 0), ivec2(0), max_c);
			ivec2 hc01 = clamp(base_c + ivec2(0, 1), ivec2(0), max_c);
			ivec2 hc11 = clamp(base_c + ivec2(1, 1), ivec2(0), max_c);

			ivec2 lt00 = hc00 - base_min;
			ivec2 lt10 = hc10 - base_min;
			ivec2 lt01 = hc01 - base_min;
			ivec2 lt11 = hc11 - base_min;

			vec3 s00 = (lt00.x >= 0 && lt00.x < 6 && lt00.y >= 0 && lt00.y < 6) ? s_shaft[lt00.y][lt00.x] : texelFetch(shaft_half_tex, hc00, 0).rgb;
			vec3 s10 = (lt10.x >= 0 && lt10.x < 6 && lt10.y >= 0 && lt10.y < 6) ? s_shaft[lt10.y][lt10.x] : texelFetch(shaft_half_tex, hc10, 0).rgb;
			vec3 s01 = (lt01.x >= 0 && lt01.x < 6 && lt01.y >= 0 && lt01.y < 6) ? s_shaft[lt01.y][lt01.x] : texelFetch(shaft_half_tex, hc01, 0).rgb;
			vec3 s11 = (lt11.x >= 0 && lt11.x < 6 && lt11.y >= 0 && lt11.y < 6) ? s_shaft[lt11.y][lt11.x] : texelFetch(shaft_half_tex, hc11, 0).rgb;

			vec3 peak_s = max(max(s00, s10), max(s01, s11));
			if (max(peak_s.r, max(peak_s.g, peak_s.b)) > 1e-6) {
				float t00 = (lt00.x >= 0 && lt00.x < 6 && lt00.y >= 0 && lt00.y < 6) ? s_t_half[lt00.y][lt00.x] : texelFetch(depth_half_tex, hc00, 0).r;
				float t10 = (lt10.x >= 0 && lt10.x < 6 && lt10.y >= 0 && lt10.y < 6) ? s_t_half[lt10.y][lt10.x] : texelFetch(depth_half_tex, hc10, 0).r;
				float t01 = (lt01.x >= 0 && lt01.x < 6 && lt01.y >= 0 && lt01.y < 6) ? s_t_half[lt01.y][lt01.x] : texelFetch(depth_half_tex, hc01, 0).r;
				float t11 = (lt11.x >= 0 && lt11.x < 6 && lt11.y >= 0 && lt11.y < 6) ? s_t_half[lt11.y][lt11.x] : texelFetch(depth_half_tex, hc11, 0).r;

				float t_full = min(lin_z, push.cam_proj_scales.z);
				float inv_depth_sigma = 1.0 / max(0.08, t_full * 0.025);
				float edge_cut = max(0.20, t_full * 0.04);

				float ws00 = max((1.0 - f.x) * (1.0 - f.y), 1e-4);
				float ws10 = max(f.x * (1.0 - f.y), 1e-4);
				float ws01 = max((1.0 - f.x) * f.y, 1e-4);
				float ws11 = max(f.x * f.y, 1e-4);

				float w00 = abs(t00 - t_full) > edge_cut ? ws00 * 0.01 : ws00 / (1.0 + abs(t00 - t_full) * inv_depth_sigma);
				float w10 = abs(t10 - t_full) > edge_cut ? ws10 * 0.01 : ws10 / (1.0 + abs(t10 - t_full) * inv_depth_sigma);
				float w01 = abs(t01 - t_full) > edge_cut ? ws01 * 0.01 : ws01 / (1.0 + abs(t01 - t_full) * inv_depth_sigma);
				float w11 = abs(t11 - t_full) > edge_cut ? ws11 * 0.01 : ws11 / (1.0 + abs(t11 - t_full) * inv_depth_sigma);

				vec3 sum_scatter = s00 * w00 + s10 * w10 + s01 * w01 + s11 * w11;
				float sum_weight = w00 + w10 + w01 + w11;
				vec3 fallback_scatter = s00 * ws00 + s10 * ws10 + s01 * ws01 + s11 * ws11;
				float fallback_weight = ws00 + ws10 + ws01 + ws11;

				vec3 near_shaft = sum_weight > 1e-4
					? (sum_scatter / sum_weight)
					: (fallback_scatter / max(fallback_weight, 1e-4));
				shaft += max(near_shaft, vec3(0.0));
			}
		}
	}

	if ((s_any_shaft & 4u) != 0u) {
		vec2 mid_coord_f = uv * vec2(push.mid_size) - 0.5;
		ivec2 mbase_c = ivec2(floor(mid_coord_f));
		vec2 mf = fract(mid_coord_f);

		ivec2 mc00 = clamp(mbase_c, ivec2(0), max_mc);
		ivec2 mc10 = clamp(mbase_c + ivec2(1, 0), ivec2(0), max_mc);
		ivec2 mc01 = clamp(mbase_c + ivec2(0, 1), ivec2(0), max_mc);
		ivec2 mc11 = clamp(mbase_c + ivec2(1, 1), ivec2(0), max_mc);

		ivec2 lm00 = mc00 - mbase_min;
		ivec2 lm10 = mc10 - mbase_min;
		ivec2 lm01 = mc01 - mbase_min;
		ivec2 lm11 = mc11 - mbase_min;

		vec3 s00 = (lm00.x >= 0 && lm00.x < 6 && lm00.y >= 0 && lm00.y < 6) ? s_mid[lm00.y][lm00.x] : texelFetch(shaft_mid_tex, mc00, 0).rgb;
		vec3 s10 = (lm10.x >= 0 && lm10.x < 6 && lm10.y >= 0 && lm10.y < 6) ? s_mid[lm10.y][lm10.x] : texelFetch(shaft_mid_tex, mc10, 0).rgb;
		vec3 s01 = (lm01.x >= 0 && lm01.x < 6 && lm01.y >= 0 && lm01.y < 6) ? s_mid[lm01.y][lm01.x] : texelFetch(shaft_mid_tex, mc01, 0).rgb;
		vec3 s11 = (lm11.x >= 0 && lm11.x < 6 && lm11.y >= 0 && lm11.y < 6) ? s_mid[lm11.y][lm11.x] : texelFetch(shaft_mid_tex, mc11, 0).rgb;

		vec3 peak_m = max(max(s00, s10), max(s01, s11));
		if (max(peak_m.r, max(peak_m.g, peak_m.b)) > 1e-6) {
			float t00 = (lm00.x >= 0 && lm00.x < 6 && lm00.y >= 0 && lm00.y < 6) ? s_t_mid[lm00.y][lm00.x] : texelFetch(depth_mid_tex, mc00, 0).r;
			float t10 = (lm10.x >= 0 && lm10.x < 6 && lm10.y >= 0 && lm10.y < 6) ? s_t_mid[lm10.y][lm10.x] : texelFetch(depth_mid_tex, mc10, 0).r;
			float t01 = (lm01.x >= 0 && lm01.x < 6 && lm01.y >= 0 && lm01.y < 6) ? s_t_mid[lm01.y][lm01.x] : texelFetch(depth_mid_tex, mc01, 0).r;
			float t11 = (lm11.x >= 0 && lm11.x < 6 && lm11.y >= 0 && lm11.y < 6) ? s_t_mid[lm11.y][lm11.x] : texelFetch(depth_mid_tex, mc11, 0).r;

			float t_full = min(lin_z, push.cam_proj_scales.w);
			float inv_depth_sigma = 1.0 / max(0.18, t_full * 0.05);

			float ws00 = max((1.0 - mf.x) * (1.0 - mf.y), 1e-4);
			float ws10 = max(mf.x * (1.0 - mf.y), 1e-4);
			float ws01 = max((1.0 - mf.x) * mf.y, 1e-4);
			float ws11 = max(mf.x * mf.y, 1e-4);

			float w00 = abs(t00 - t_full) > max(0.30, t_full * 0.06) ? ws00 * 0.02 : ws00 / (1.0 + abs(t00 - t_full) * inv_depth_sigma);
			float w10 = abs(t10 - t_full) > max(0.30, t_full * 0.06) ? ws10 * 0.02 : ws10 / (1.0 + abs(t10 - t_full) * inv_depth_sigma);
			float w01 = abs(t01 - t_full) > max(0.30, t_full * 0.06) ? ws01 * 0.02 : ws01 / (1.0 + abs(t01 - t_full) * inv_depth_sigma);
			float w11 = abs(t11 - t_full) > max(0.30, t_full * 0.06) ? ws11 * 0.02 : ws11 / (1.0 + abs(t11 - t_full) * inv_depth_sigma);

			vec3 sum_scatter = s00 * w00 + s10 * w10 + s01 * w01 + s11 * w11;
			float sum_weight = w00 + w10 + w01 + w11;
			vec3 fallback_scatter = s00 * ws00 + s10 * ws10 + s01 * ws01 + s11 * ws11;
			float fallback_weight = ws00 + ws10 + ws01 + ws11;

			vec3 mid_shaft = sum_weight > 1e-4
				? (sum_scatter / sum_weight)
				: (fallback_scatter / max(fallback_weight, 1e-4));
			shaft += max(mid_shaft, vec3(0.0));
		}
	}

	if ((s_any_shaft & 2u) != 0u) {
		vec2 q_coord_f = uv * vec2(push.quarter_size) - 0.5;
		ivec2 qbase_c = ivec2(floor(q_coord_f));
		vec2 qf = fract(q_coord_f);

		ivec2 qc00 = clamp(qbase_c, ivec2(0), max_qc);
		ivec2 qc10 = clamp(qbase_c + ivec2(1, 0), ivec2(0), max_qc);
		ivec2 qc01 = clamp(qbase_c + ivec2(0, 1), ivec2(0), max_qc);
		ivec2 qc11 = clamp(qbase_c + ivec2(1, 1), ivec2(0), max_qc);

		ivec2 lq00 = qc00 - qbase_min;
		ivec2 lq10 = qc10 - qbase_min;
		ivec2 lq01 = qc01 - qbase_min;
		ivec2 lq11 = qc11 - qbase_min;

		vec4 s00 = (lq00.x >= 0 && lq00.x < 6 && lq00.y >= 0 && lq00.y < 6) ? s_far[lq00.y][lq00.x] : texelFetch(shaft_quarter_tex, qc00, 0);
		vec4 s10 = (lq10.x >= 0 && lq10.x < 6 && lq10.y >= 0 && lq10.y < 6) ? s_far[lq10.y][lq10.x] : texelFetch(shaft_quarter_tex, qc10, 0);
		vec4 s01 = (lq01.x >= 0 && lq01.x < 6 && lq01.y >= 0 && lq01.y < 6) ? s_far[lq01.y][lq01.x] : texelFetch(shaft_quarter_tex, qc01, 0);
		vec4 s11 = (lq11.x >= 0 && lq11.x < 6 && lq11.y >= 0 && lq11.y < 6) ? s_far[lq11.y][lq11.x] : texelFetch(shaft_quarter_tex, qc11, 0);

		vec3 peak_f = max(max(s00.rgb, s10.rgb), max(s01.rgb, s11.rgb));
		float min_a = min(min(s00.a, s10.a), min(s01.a, s11.a));
		if (max(peak_f.r, max(peak_f.g, peak_f.b)) > 1e-6 || min_a < 0.999) {
			float t00 = (lq00.x >= 0 && lq00.x < 6 && lq00.y >= 0 && lq00.y < 6) ? s_t_quarter[lq00.y][lq00.x] : texelFetch(depth_quarter_tex, qc00, 0).r;
			float t10 = (lq10.x >= 0 && lq10.x < 6 && lq10.y >= 0 && lq10.y < 6) ? s_t_quarter[lq10.y][lq10.x] : texelFetch(depth_quarter_tex, qc10, 0).r;
			float t01 = (lq01.x >= 0 && lq01.x < 6 && lq01.y >= 0 && lq01.y < 6) ? s_t_quarter[lq01.y][lq01.x] : texelFetch(depth_quarter_tex, qc01, 0).r;
			float t11 = (lq11.x >= 0 && lq11.x < 6 && lq11.y >= 0 && lq11.y < 6) ? s_t_quarter[lq11.y][lq11.x] : texelFetch(depth_quarter_tex, qc11, 0).r;

			float t_full = min(lin_z, push.cam_proj_scales.w);
			float inv_depth_sigma = 1.0 / max(0.25, t_full * 0.08);

			float ws00 = max((1.0 - qf.x) * (1.0 - qf.y), 1e-4);
			float ws10 = max(qf.x * (1.0 - qf.y), 1e-4);
			float ws01 = max((1.0 - qf.x) * qf.y, 1e-4);
			float ws11 = max(qf.x * qf.y, 1e-4);

			float w00 = abs(t00 - t_full) > max(0.35, t_full * 0.08) ? ws00 * 0.02 : ws00 / (1.0 + abs(t00 - t_full) * inv_depth_sigma);
			float w10 = abs(t10 - t_full) > max(0.35, t_full * 0.08) ? ws10 * 0.02 : ws10 / (1.0 + abs(t10 - t_full) * inv_depth_sigma);
			float w01 = abs(t01 - t_full) > max(0.35, t_full * 0.08) ? ws01 * 0.02 : ws01 / (1.0 + abs(t01 - t_full) * inv_depth_sigma);
			float w11 = abs(t11 - t_full) > max(0.35, t_full * 0.08) ? ws11 * 0.02 : ws11 / (1.0 + abs(t11 - t_full) * inv_depth_sigma);

			vec4 sum_scatter = s00 * w00 + s10 * w10 + s01 * w01 + s11 * w11;
			float sum_weight = w00 + w10 + w01 + w11;
			vec4 fallback_scatter = s00 * ws00 + s10 * ws10 + s01 * ws01 + s11 * ws11;
			float fallback_weight = ws00 + ws10 + ws01 + ws11;

			vec4 far_shaft = sum_weight > 1e-4
				? (sum_scatter / sum_weight)
				: (fallback_scatter / max(fallback_weight, 1e-4));
			shaft += max(far_shaft.rgb, vec3(0.0));
			mist_trans = clamp(far_shaft.a, 0.0, 1.0);
		}
	}

	if (max(shaft.r, max(shaft.g, shaft.b)) > 1e-6 || mist_trans < 0.999) {
		vec4 scene = imageLoad(colour_img, coord);
		scene.rgb = scene.rgb * mist_trans + shaft;
		imageStore(colour_img, coord, scene);
	}
}
