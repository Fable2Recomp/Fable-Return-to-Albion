#[compute]
#version 450

// Full-resolution depth-aware cross-bilateral upsample for volumetric light shafts (Engine_PostFxEffect).
//
// Filters the half-resolution RGBA16F shaft buffer against full-resolution hardware depth so
// wall edges, window mullions, cave pillars, and character silhouettes remain razor-sharp,
// then injects unbounded linear physical radiance directly into `colour` before bloom and tonemapping.

layout(local_size_x = 8, local_size_y = 8, local_size_z = 1) in;

layout(rgba16f, set = 0, binding = 0) uniform restrict image2D colour_img;
layout(set = 0, binding = 1) uniform sampler2D depth_tex;
layout(set = 0, binding = 2) uniform sampler2D shaft_half_tex;
layout(set = 0, binding = 3) uniform sampler2D depth_half_tex;

layout(push_constant, std430) uniform Push {
	ivec2 full_size;
	ivec2 half_size;
	vec4 depth_terms;
	vec4 cam_proj_scales; // x: inv_px, y: inv_py, z: max_ray_dist, w: unused
} push;

shared vec3 s_shaft[6][6];
shared float s_t_half[6][6];
shared uint s_any_shaft;

float linear_depth(float raw_z) {
	float vz = push.depth_terms.x * raw_z + push.depth_terms.y;
	float vw = push.depth_terms.z * raw_z + push.depth_terms.w;
	float sw = abs(vw) > 1e-6 ? vw : 1e-6;
	float d = -vz / sw;
	return (d > 0.0 && d < 100000.0) ? d : push.cam_proj_scales.z;
}

void main() {
	ivec2 coord = ivec2(gl_GlobalInvocationID.xy);
	ivec2 max_c = max(push.half_size - ivec2(1), ivec2(0));
	ivec2 wg_origin = ivec2(gl_WorkGroupID.xy) * ivec2(8);
	vec2 uv0 = (vec2(wg_origin) + 0.5) / vec2(max(push.full_size, ivec2(1)));
	ivec2 base_min = ivec2(floor(uv0 * vec2(push.half_size) - 0.5));

	uint lid = gl_LocalInvocationIndex;
	if (lid == 0u) {
		s_any_shaft = 0u;
	}
	barrier();

	if (lid < 36u) {
		int lx = int(lid % 6u);
		int ly = int(lid / 6u);
		ivec2 hc = clamp(base_min + ivec2(lx, ly), ivec2(0), max_c);
		vec3 sh = texelFetch(shaft_half_tex, hc, 0).rgb;
		s_shaft[ly][lx] = sh;
		if (max(sh.r, max(sh.g, sh.b)) > 1e-6) {
			atomicOr(s_any_shaft, 1u);
		}
	}

	barrier();

	// Entire 8x8 workgroup exits in uniform control flow when all 6x6 half-res neighbors are unlit.
	if (s_any_shaft == 0u) {
		return;
	}

	if (lid < 36u) {
		int lx = int(lid % 6u);
		int ly = int(lid / 6u);
		ivec2 hc = clamp(base_min + ivec2(lx, ly), ivec2(0), max_c);
		s_t_half[ly][lx] = texelFetch(depth_half_tex, hc, 0).r;
	}

	barrier();

	if (coord.x >= push.full_size.x || coord.y >= push.full_size.y) {
		return;
	}

	vec2 uv = (vec2(coord) + 0.5) / vec2(push.full_size);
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

	// Early-out before full-res depth read, linear_depth, sqrt(), 4x exp(), and imageLoad/Store
	// when every contributing half-res neighbor has zero volumetric scatter.
	vec3 peak_s = max(max(s00, s10), max(s01, s11));
	if (max(peak_s.r, max(peak_s.g, peak_s.b)) <= 1e-6) {
		return;
	}

	float t00 = (lt00.x >= 0 && lt00.x < 6 && lt00.y >= 0 && lt00.y < 6) ? s_t_half[lt00.y][lt00.x] : texelFetch(depth_half_tex, hc00, 0).r;
	float t10 = (lt10.x >= 0 && lt10.x < 6 && lt10.y >= 0 && lt10.y < 6) ? s_t_half[lt10.y][lt10.x] : texelFetch(depth_half_tex, hc10, 0).r;
	float t01 = (lt01.x >= 0 && lt01.x < 6 && lt01.y >= 0 && lt01.y < 6) ? s_t_half[lt01.y][lt01.x] : texelFetch(depth_half_tex, hc01, 0).r;
	float t11 = (lt11.x >= 0 && lt11.x < 6 && lt11.y >= 0 && lt11.y < 6) ? s_t_half[lt11.y][lt11.x] : texelFetch(depth_half_tex, hc11, 0).r;

	float raw_z = texelFetch(depth_tex, coord, 0).r;
	float ndc_x = (2.0 * uv.x - 1.0) * push.cam_proj_scales.x;
	float ndc_y = (1.0 - 2.0 * uv.y) * push.cam_proj_scales.y;
	float ray_len = sqrt(1.0 + ndc_x * ndc_x + ndc_y * ndc_y);
	float t_full = min(linear_depth(raw_z) * ray_len, push.cam_proj_scales.z);

	float inv_depth_sigma = 1.0 / max(0.20, t_full * 0.06);

	float ws00 = max((1.0 - f.x) * (1.0 - f.y), 1e-4);
	float ws10 = max(f.x * (1.0 - f.y), 1e-4);
	float ws01 = max((1.0 - f.x) * f.y, 1e-4);
	float ws11 = max(f.x * f.y, 1e-4);

	float w00 = ws00 * exp(-abs(t00 - t_full) * inv_depth_sigma);
	float w10 = ws10 * exp(-abs(t10 - t_full) * inv_depth_sigma);
	float w01 = ws01 * exp(-abs(t01 - t_full) * inv_depth_sigma);
	float w11 = ws11 * exp(-abs(t11 - t_full) * inv_depth_sigma);

	vec3 sum_scatter = s00 * w00 + s10 * w10 + s01 * w01 + s11 * w11;
	float sum_weight = w00 + w10 + w01 + w11;
	vec3 fallback_scatter = s00 * ws00 + s10 * ws10 + s01 * ws01 + s11 * ws11;
	float fallback_weight = ws00 + ws10 + ws01 + ws11;

	vec3 shaft = sum_weight > 1e-4
		? (sum_scatter / sum_weight)
		: (fallback_scatter / max(fallback_weight, 1e-4));
	shaft = max(shaft, vec3(0.0));

	if (max(shaft.r, max(shaft.g, shaft.b)) > 1e-6) {
		vec4 scene = imageLoad(colour_img, coord);
		scene.rgb += shaft;
		imageStore(colour_img, coord, scene);
	}
}
