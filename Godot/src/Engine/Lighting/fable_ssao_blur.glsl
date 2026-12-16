#[compute]
#version 450

// Plane-aware cross-bilateral filter & full-resolution depth-guided upsampler for fable_ssao_tex.
// Smooths 4x4 spatial Bayer noise along angled walls/floors without blotching while preserving
// razor-sharp 1-pixel edges on iron fences, timber beams, stairs, characters, and grass blades.

layout(local_size_x = 8, local_size_y = 8, local_size_z = 1) in;

layout(set = 0, binding = 0) uniform sampler2D raw_ao_tex;
layout(set = 0, binding = 1) uniform sampler2D depth_tex;
layout(r8, set = 0, binding = 2) uniform restrict writeonly image2D out_ao_image;

layout(set = 0, binding = 3, std140) uniform BlurParams {
	mat4 inv_projection;
	vec4 sizes;       // (trace_w, trace_h, out_w, out_h)
	vec4 inv_sizes;   // (1/trace_w, 1/trace_h, 1/out_w, 1/out_h)
	vec4 tuning;      // (num_dirs, num_steps, 0, 0)
} params;

// 8x8 workgroup + 2-texel apron on both output depth and trace grid (12x12 shared tiles).
shared float s_depth[12][12];
shared float s_lin_depth[12][12];
shared float s_ao[12][12];
shared float s_z[12][12];

float linearize_depth(float raw_d) {
	// View-space Z/W from column 2 and column 3 of inv_projection (clip x=0, y=0).
	float vz = params.inv_projection[2].z * raw_d + params.inv_projection[3].z;
	float vw = params.inv_projection[2].w * raw_d + params.inv_projection[3].w;
	float safe_w = abs(vw) > 1e-6 ? vw : (vw >= 0.0 ? 1e-6 : -1e-6);
	return -(vz / safe_w);
}

float spatial_weight_1d(int d) {
	int ad = abs(d);
	return ad == 0 ? 1.0 : (ad == 1 ? 0.78 : 0.42);
}

void main() {
	ivec2 px = ivec2(gl_GlobalInvocationID.xy);
	ivec2 out_size = ivec2(params.sizes.zw);
	ivec2 out_max = max(out_size - ivec2(1), ivec2(0));
	ivec2 trace_size = ivec2(params.sizes.xy);
	ivec2 trace_max = max(trace_size - ivec2(1), ivec2(0));
	bool same_res = (trace_size.x == out_size.x && trace_size.y == out_size.y);

	ivec2 wg_origin = ivec2(gl_WorkGroupID.xy) * ivec2(8);
	ivec2 d_base = wg_origin - ivec2(2);
	vec2 uv_wg = (vec2(wg_origin) + 0.5) * params.inv_sizes.zw;
	ivec2 tp_base = clamp(ivec2(uv_wg * params.sizes.xy), ivec2(0), trace_max) - ivec2(2);

	uint lid = gl_LocalInvocationIndex;
	for (uint idx = lid; idx < 144u; idx += 64u) {
		int lx = int(idx % 12u);
		int ly = int(idx / 12u);

		ivec2 gp = clamp(d_base + ivec2(lx, ly), ivec2(0), out_max);
		float d_gp = texelFetch(depth_tex, gp, 0).r;
		float z_gp = d_gp > 1e-6 ? linearize_depth(d_gp) : -1.0;
		s_depth[ly][lx] = d_gp;
		s_lin_depth[ly][lx] = z_gp;

		if (same_res) {
			s_ao[ly][lx] = texelFetch(raw_ao_tex, gp, 0).r;
			s_z[ly][lx] = z_gp;
		} else {
			ivec2 tp_tap = clamp(tp_base + ivec2(lx, ly), ivec2(0), trace_max);
			s_ao[ly][lx] = texelFetch(raw_ao_tex, tp_tap, 0).r;
			vec2 tap_uv = (vec2(tp_tap) + 0.5) * params.inv_sizes.xy;
			ivec2 fp_tap = clamp(ivec2(tap_uv * params.sizes.zw), ivec2(0), out_max);
			float d_tap = texelFetch(depth_tex, fp_tap, 0).r;
			s_z[ly][lx] = d_tap > 1e-6 ? linearize_depth(d_tap) : -1.0;
		}
	}

	barrier();

	if (px.x >= out_size.x || px.y >= out_size.y) {
		return;
	}

	ivec2 lpx = ivec2(gl_LocalInvocationID.xy) + ivec2(2);
	float d_c = s_depth[lpx.y][lpx.x];
	if (d_c <= 1e-6) {
		imageStore(out_ao_image, px, vec4(1.0, 0.0, 0.0, 0.0));
		return;
	}

	float z_c = s_lin_depth[lpx.y][lpx.x];
	if (z_c <= 0.02 || z_c >= 87.0) {
		imageStore(out_ao_image, px, vec4(1.0, 0.0, 0.0, 0.0));
		return;
	}

	// 2nd-order affine-planar slope (dz/dx, dz/dy in linear metres per output pixel) so grazing eaves and chamfers filter smoothly.
	float d_l = s_depth[lpx.y][lpx.x - 1];
	float d_r = s_depth[lpx.y][lpx.x + 1];
	float d_u = s_depth[lpx.y - 1][lpx.x];
	float d_d = s_depth[lpx.y + 1][lpx.x];
	float d_l2 = s_depth[lpx.y][lpx.x - 2];
	float d_r2 = s_depth[lpx.y][lpx.x + 2];
	float d_u2 = s_depth[lpx.y - 2][lpx.x];
	float d_d2 = s_depth[lpx.y + 2][lpx.x];

	float err_l = d_l > 1e-6 ? min(abs(d_c - d_l), d_l2 > 1e-6 ? abs((2.0 * d_l - d_l2) - d_c) : 1e9) : 1e9;
	float err_r = d_r > 1e-6 ? min(abs(d_r - d_c), d_r2 > 1e-6 ? abs((2.0 * d_r - d_r2) - d_c) : 1e9) : 1e9;
	float err_u = d_u > 1e-6 ? min(abs(d_c - d_u), d_u2 > 1e-6 ? abs((2.0 * d_u - d_u2) - d_c) : 1e9) : 1e9;
	float err_d = d_d > 1e-6 ? min(abs(d_d - d_c), d_d2 > 1e-6 ? abs((2.0 * d_d - d_d2) - d_c) : 1e9) : 1e9;

	float z_l_raw = s_lin_depth[lpx.y][lpx.x - 1];
	float z_r_raw = s_lin_depth[lpx.y][lpx.x + 1];
	float z_u_raw = s_lin_depth[lpx.y - 1][lpx.x];
	float z_d_raw = s_lin_depth[lpx.y + 1][lpx.x];
	float z_l = z_l_raw >= 0.0 ? z_l_raw : z_c;
	float z_r = z_r_raw >= 0.0 ? z_r_raw : z_c;
	float z_u = z_u_raw >= 0.0 ? z_u_raw : z_c;
	float z_d = z_d_raw >= 0.0 ? z_d_raw : z_c;

	float dz_r = z_r - z_c;
	float dz_l = z_c - z_l;
	float dz_d = z_d - z_c;
	float dz_u = z_c - z_u;
	float dz_dx = (d_r > 1e-6 && (d_l <= 1e-6 || err_r < err_l)) ? dz_r : (d_l > 1e-6 ? dz_l : 0.0);
	float dz_dy = (d_d > 1e-6 && (d_u <= 1e-6 || err_d < err_u)) ? dz_d : (d_u > 1e-6 ? dz_u : 0.0);

	vec2 uv = (vec2(px) + 0.5) * params.inv_sizes.zw;
	float inv_plane_tol = 1.0 / max(0.025, z_c * 0.015);
	float sum_ao = 0.0;
	float sum_w = 0.0;
	float best_dz = 1e9;
	float nearest_ao = 1.0;

	if (!same_res && params.tuning.x <= 2.5) {
		// Fast 4-tap (2x2) bilinear depth-guided upsample on Low / Balanced half-res SSAO.
		vec2 trace_coord = uv * params.sizes.xy - 0.5;
		ivec2 tp00 = ivec2(floor(trace_coord));
		vec2 frac = clamp(trace_coord - vec2(tp00), 0.0, 1.0);

		for (int dy = 0; dy <= 1; ++dy) {
			int ty = clamp(tp00.y + dy, 0, trace_max.y);
			float wy = (dy == 0) ? (1.0 - frac.y) : frac.y;
			for (int dx = 0; dx <= 1; ++dx) {
				int tx = clamp(tp00.x + dx, 0, trace_max.x);
				ivec2 tp_tap = ivec2(tx, ty);
				vec2 tap_uv = (vec2(tp_tap) + 0.5) * params.inv_sizes.xy;
				ivec2 fp_tap = clamp(ivec2(tap_uv * params.sizes.zw), ivec2(0), out_max);

				ivec2 lt = tp_tap - tp_base;
				bool in_tile = lt.x >= 0 && lt.x < 12 && lt.y >= 0 && lt.y < 12;
				float z_tap;
				float ao_tap;
				if (in_tile) {
					z_tap = s_z[lt.y][lt.x];
					ao_tap = s_ao[lt.y][lt.x];
				} else {
					float d_tap = texelFetch(depth_tex, fp_tap, 0).r;
					z_tap = d_tap > 1e-6 ? linearize_depth(d_tap) : -1.0;
					ao_tap = texelFetch(raw_ao_tex, tp_tap, 0).r;
				}

				if (z_tap < 0.0) {
					continue;
				}

				vec2 delta_px = vec2(fp_tap - px);
				float z_expected = z_c + dz_dx * delta_px.x + dz_dy * delta_px.y;
				float plane_err = abs(z_tap - z_expected) * inv_plane_tol;
				float w_depth = 1.0 / (1.0 + plane_err * plane_err * 6.0);
				float wx = (dx == 0) ? (1.0 - frac.x) : frac.x;
				float w = (wx * wy) * w_depth;

				sum_ao += ao_tap * w;
				sum_w += w;

				float abs_dz = abs(z_tap - z_c);
				if (abs_dz < best_dz) {
					best_dz = abs_dz;
					nearest_ao = ao_tap;
				}
			}
		}
	} else {
		ivec2 tp_center = clamp(ivec2(uv * params.sizes.xy), ivec2(0), trace_max);
		int radius = same_res ? 2 : 1;
		for (int dy = -radius; dy <= radius; ++dy) {
			int ty = clamp(tp_center.y + dy, 0, trace_max.y);
			float wy = spatial_weight_1d(dy);
			for (int dx = -radius; dx <= radius; ++dx) {
				int tx = clamp(tp_center.x + dx, 0, trace_max.x);
				ivec2 tp_tap = ivec2(tx, ty);
				vec2 tap_uv = (vec2(tp_tap) + 0.5) * params.inv_sizes.xy;
				ivec2 fp_tap = clamp(ivec2(tap_uv * params.sizes.zw), ivec2(0), out_max);

				ivec2 lt = tp_tap - tp_base;
				bool in_tile = lt.x >= 0 && lt.x < 12 && lt.y >= 0 && lt.y < 12;
				float z_tap;
				float ao_tap;
				if (in_tile) {
					z_tap = s_z[lt.y][lt.x];
					ao_tap = s_ao[lt.y][lt.x];
				} else {
					float d_tap = texelFetch(depth_tex, fp_tap, 0).r;
					z_tap = d_tap > 1e-6 ? linearize_depth(d_tap) : -1.0;
					ao_tap = texelFetch(raw_ao_tex, tp_tap, 0).r;
				}

				if (z_tap < 0.0) {
					continue;
				}

				vec2 delta_px = vec2(fp_tap - px);
				float z_expected = z_c + dz_dx * delta_px.x + dz_dy * delta_px.y;
				float plane_err = abs(z_tap - z_expected) * inv_plane_tol;
				float w_depth = 1.0 / (1.0 + plane_err * plane_err * 6.0);
				float w = wy * spatial_weight_1d(dx) * w_depth;

				sum_ao += ao_tap * w;
				sum_w += w;

				float abs_dz = abs(z_tap - z_c);
				if (abs_dz < best_dz) {
					best_dz = abs_dz;
					nearest_ao = ao_tap;
				}
			}
		}
	}

	float filtered = sum_w > 1e-4 ? (sum_ao / sum_w) : nearest_ao;
	// Narrow 1..2px chamfers between half-res trace centers fall back to nearest depth-matched tap rather than flashing 1.0 white.
	float confidence = clamp(sum_w * 6.0, 0.0, 1.0);
	float final_ao = mix(nearest_ao, filtered, confidence);
	imageStore(out_ao_image, px, vec4(final_ao, 0.0, 0.0, 0.0));
}
